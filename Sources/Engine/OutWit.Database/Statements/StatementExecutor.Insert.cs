 using OutWit.Database.Definitions;
using OutWit.Database.Expressions;
using OutWit.Database.Parser.Expressions;
using OutWit.Database.Parser.Schema.Clauses;
using OutWit.Database.Parser.Schema.Types;
using OutWit.Database.Parser.Statements;
using OutWit.Database.Sql;
using OutWit.Database.Types;
using OutWit.Database.Values;

namespace OutWit.Database.Statements;

/// <summary>
/// INSERT statement execution including conflict resolution (UPSERT).
/// </summary>
public sealed partial class StatementExecutor
{
    #region INSERT

    private WitSqlResult ExecuteInsert(WitSqlStatementInsert insert)
    {
        var table = m_context.Database.GetTable(insert.TableName)
            ?? throw new InvalidOperationException($"Table '{insert.TableName}' not found");

        CheckInsertColumns(table, insert.ColumnNames);
        CheckAssignments(table, insert.OnConflict?.UpdateClauses);

        foreach (var conflictColumn in insert.OnConflict?.ConflictColumns ?? [])
            RequireColumn(table, conflictColumn);

        foreach (var valueRow in insert.Values ?? [])
            CheckInsertCount(table, insert.ColumnNames, valueRow.Count);

        int rowsAffected = 0;
        long lastRowId = 0;
        List<WitSqlRow>? returningRows = null;

        if (insert.ReturningClause != null)
        {
            returningRows = [];
        }

        // Determine if we need conflict checking at all
        var needsConflictCheck = insert.ConflictResolution != ConflictResolutionType.None 
                                 || insert.OnConflict != null;

        if (insert.Values != null)
        {
            foreach (var valueRow in insert.Values)
            {
                // One for each row, so that a subquery sees the rows before it
                var evaluator = new ExpressionEvaluator(m_context);
                var noRow = new WitSqlRow([], []);
                var given = valueRow.Select(value => evaluator.Evaluate(value, noRow)).ToArray();

                var (row, rowId, generatedKeys) = BuildNewRow(table, insert.ColumnNames, given, evaluator);

                // Handle conflict resolution only if needed
                if (needsConflictCheck)
                {
                    var conflictResult = HandleConflictResolution(insert, table, ref row, ref rowId);
                    if (conflictResult == ConflictResult.Skip)
                        continue;
                    if (conflictResult == ConflictResult.Updated)
                    {
                        rowsAffected++;
                        if (returningRows != null)
                        {
                            var returningRow = BuildReturningRow(row, insert.ReturningClause!, table);
                            returningRows.Add(returningRow);
                        }
                        continue;
                    }
                }

                // Fire BEFORE INSERT triggers
                WitSqlRow? newRow = row;
                if (!FireTriggers(insert.TableName, TriggerEvent.Insert, TriggerTime.Before, null, ref newRow, null))
                    continue;

                row = newRow!.Value;

                // Check for INSTEAD OF triggers
                WitSqlRow? insteadOfRow = row;
                if (FireInsteadOfTrigger(insert.TableName, TriggerEvent.Insert, null, ref insteadOfRow, null))
                {
                    rowsAffected++;
                    continue;
                }

                // Pass auto-generated columns to skip their UNIQUE validation
                row = CoerceDeclaredScale(table, row);
                ValidateConstraintsWithAutoGen(table, row, insert.TableName, generatedKeys);
                m_context.Database.InsertRow(insert.TableName, row);
                lastRowId = rowId;
                rowsAffected++;

                if (returningRows != null)
                {
                    var returningRow = BuildReturningRow(row, insert.ReturningClause!, table);
                    returningRows.Add(returningRow);
                }

                // Fire AFTER INSERT triggers
                WitSqlRow? afterRow = row;
                FireTriggers(insert.TableName, TriggerEvent.Insert, TriggerTime.After, null, ref afterRow, null);
            }
        }
        else if (insert.SelectSource != null)
        {
            (rowsAffected, lastRowId) = ExecuteInsertFromSelect(insert, table, returningRows);
        }

        m_context.LastInsertRowId = lastRowId;
        m_context.LastChangesCount = rowsAffected;

        if (returningRows != null)
        {
            var schema = BuildReturningSchema(insert.ReturningClause!, table);
            return new WitSqlResult(rowsAffected, returningRows, schema);
        }

        return new WitSqlResult(rowsAffected);
    }

    private (int RowsAffected, long LastRowId) ExecuteInsertFromSelect(
        WitSqlStatementInsert insert,
        DefinitionTable table,
        List<WitSqlRow>? returningRows)
    {
        var iterator = m_planner.Plan(insert.SelectSource!);
        iterator.Open();

        int rowsAffected = 0;
        long lastRowId = 0;
        var evaluator = new ExpressionEvaluator(m_context);

        try
        {
            CheckInsertCount(table, insert.ColumnNames, iterator.Schema.Count);

            while (iterator.MoveNext())
            {
                var (row, rowId, generatedKeys) = BuildNewRow(
                    table, insert.ColumnNames, iterator.Current.Values, evaluator);

                // Fire BEFORE INSERT triggers
                WitSqlRow? newRow = row;
                if (!FireTriggers(insert.TableName, TriggerEvent.Insert, TriggerTime.Before, null, ref newRow, null))
                    continue;

                row = newRow!.Value;

                // Check for INSTEAD OF triggers
                WitSqlRow? insteadOfRow = row;
                if (FireInsteadOfTrigger(insert.TableName, TriggerEvent.Insert, null, ref insteadOfRow, null))
                {
                    rowsAffected++;
                    continue;
                }

                row = CoerceDeclaredScale(table, row);
                ValidateConstraintsWithAutoGen(table, row, insert.TableName, generatedKeys);
                m_context.Database.InsertRow(insert.TableName, row);
                lastRowId = rowId;
                rowsAffected++;

                // Collect RETURNING row
                if (returningRows != null && insert.ReturningClause != null)
                {
                    var returningRow = BuildReturningRow(row, insert.ReturningClause, table);
                    returningRows.Add(returningRow);
                }

                // Fire AFTER INSERT triggers
                WitSqlRow? afterRow = row;
                FireTriggers(insert.TableName, TriggerEvent.Insert, TriggerTime.After, null, ref afterRow, null);
            }
        }
        finally
        {
            iterator.Dispose();
        }

        return (rowsAffected, lastRowId);
    }

    #endregion

    #region Conflict Resolution (UPSERT)

    /// <summary>
    /// Result of conflict resolution check.
    /// </summary>
    private enum ConflictResult
    {
        /// <summary>No conflict, proceed with insert.</summary>
        NoConflict,

        /// <summary>Conflict detected, skip this row.</summary>
        Skip,

        /// <summary>Conflict detected, row was updated.</summary>
        Updated
    }

    /// <summary>
    /// Handles INSERT OR REPLACE, INSERT OR IGNORE, and ON CONFLICT clauses.
    /// </summary>
    private ConflictResult HandleConflictResolution(WitSqlStatementInsert insert, DefinitionTable table, ref WitSqlRow row, ref long rowId)
    {
        // Find conflicting row based on primary key or unique constraints
        var (existingRowId, existingRow) = FindConflictingRow(table, row, insert.OnConflict?.ConflictColumns);

        if (existingRowId == null)
            return ConflictResult.NoConflict;

        // Handle INSERT OR REPLACE
        if (insert.ConflictResolution == ConflictResolutionType.Replace)
        {
            // The new row takes the place of every row it conflicts with: of one by the key, and of
            // another by a UNIQUE column. In 15.1.0 and before only the first went.
            while (existingRowId != null)
            {
                HandleReferentialDelete(table.Name, existingRowId.Value, existingRow!.Value, replacement: row);
                m_context.Database.DeleteRow(table.Name, existingRowId.Value);

                (existingRowId, existingRow) = FindConflictingRow(table, row, conflictColumns: null);
            }

            return ConflictResult.NoConflict;
        }

        // Handle INSERT OR IGNORE
        if (insert.ConflictResolution == ConflictResolutionType.Ignore)
        {
            return ConflictResult.Skip;
        }

        // Handle ON CONFLICT clause
        if (insert.OnConflict != null)
        {
            if (insert.OnConflict.ActionType == ConflictActionType.Nothing)
            {
                return ConflictResult.Skip;
            }

            if (insert.OnConflict.ActionType == ConflictActionType.Update)
            {
                // Set EXCLUDED pseudo-table before evaluating WHERE clause
                // (it may reference EXCLUDED.column)
                m_context.ExcludedRow = row;

                try
                {
                    // Check WHERE clause if present
                    if (insert.OnConflict.WhereClause != null)
                    {
                        var evaluator = new ExpressionEvaluator(m_context);
                        var whereResult = evaluator.Evaluate(insert.OnConflict.WhereClause, existingRow!.Value);
                        if (!whereResult.IsTrue)
                        {
                            return ConflictResult.Skip;
                        }
                    }

                    // Execute UPDATE with SET clauses
                    row = ExecuteUpsertUpdate(table, existingRowId.Value, existingRow!.Value, row, insert.OnConflict.UpdateClauses!);
                    rowId = existingRowId.Value;
                    return ConflictResult.Updated;
                }
                finally
                {
                    m_context.ExcludedRow = null;
                }
            }
        }

        return ConflictResult.NoConflict;
    }

    /// <summary>
    /// Finds a row that conflicts with the given row based on primary key or unique constraints.
    /// Also checks unique indexes for conflict detection.
    /// </summary>
    private (long? RowId, WitSqlRow? Row) FindConflictingRow(DefinitionTable table, WitSqlRow newRow, IReadOnlyList<string>? conflictColumns)
    {
        // If specific conflict columns are specified (ON CONFLICT (columns)), use only those
        if (conflictColumns != null && conflictColumns.Count > 0)
        {
            return FindConflictingRowByColumns(table, newRow, conflictColumns);
        }

        // Check primary key columns first
        if (table.PrimaryKey != null && table.PrimaryKey.Count > 0)
        {
            // Only check if all PK columns have non-null values in newRow
            bool allPkColumnsHaveValues = table.PrimaryKey.All(pkCol =>
            {
                if (!newRow.TryGetValue(pkCol, out var value))
                    return false;
                return !value.IsNull;
            });

            if (allPkColumnsHaveValues)
            {
                var result = FindConflictingRowByColumns(table, newRow, table.PrimaryKey);
                if (result.RowId != null)
                    return result;
            }
        }

        // Check unique columns on the table
        var uniqueColumns = table.Columns.Where(c => c.IsUnique).Select(c => c.Name).ToList();
        foreach (var uniqueCol in uniqueColumns)
        {
            if (newRow.TryGetValue(uniqueCol, out var value) && !value.IsNull)
            {
                var result = FindConflictingRowByColumns(table, newRow, [uniqueCol]);
                if (result.RowId != null)
                    return result;
            }
        }

        // Check unique indexes
        var uniqueIndexes = m_context.Database.GetTableIndexes(table.Name).Where(i => i.IsUnique && !i.IsPrimaryKey);
        foreach (var index in uniqueIndexes)
        {
            // Only check if all index columns have non-null values in newRow
            bool allIndexColumnsHaveValues = index.Columns.All(col =>
            {
                if (!newRow.TryGetValue(col, out var value))
                    return false;
                return !value.IsNull;
            });

            if (allIndexColumnsHaveValues)
            {
                var result = FindConflictingRowByColumns(table, newRow, index.Columns);
                if (result.RowId != null)
                    return result;
            }
        }

        return (null, null);
    }

    /// <summary>
    /// Finds a row that conflicts by checking specific columns.
    /// </summary>
    private (long? RowId, WitSqlRow? Row) FindConflictingRowByColumns(DefinitionTable table, WitSqlRow newRow, IReadOnlyList<string> columnsToCheck)
    {
        if (columnsToCheck.Count == 0)
            return (null, null);

        var iterator = m_context.Database.CreateTableScan(table.Name);
        iterator.Open();

        try
        {
            while (iterator.MoveNext())
            {
                var existingRow = iterator.Current;
                bool allMatch = true;

                foreach (var colName in columnsToCheck)
                {
                    if (!newRow.TryGetValue(colName, out var newValue))
                    {
                        allMatch = false;
                        break;
                    }

                    if (!existingRow.TryGetValue(colName, out var existingValue))
                    {
                        allMatch = false;
                        break;
                    }

                    // Skip NULL values - NULL does not equal NULL for conflict detection
                    if (newValue.IsNull || existingValue.IsNull)
                    {
                        allMatch = false;
                        break;
                    }

                    if (!newValue.Equals(existingValue))
                    {
                        allMatch = false;
                        break;
                    }
                }

                if (allMatch)
                {
                    var rowId = existingRow["_rowid"].AsInt64();
                    return (rowId, existingRow);
                }
            }
        }
        finally
        {
            iterator.Dispose();
        }

        return (null, null);
    }

    /// <summary>
    /// Executes the UPDATE part of an upsert operation.
    /// Note: ExcludedRow must be set in context before calling this method.
    /// </summary>
    private WitSqlRow ExecuteUpsertUpdate(DefinitionTable table, long rowId, WitSqlRow existingRow, WitSqlRow newRow, IReadOnlyList<ClauseSet> updateClauses)
    {
        var evaluator = new ExpressionEvaluator(m_context);
        var newValues = existingRow.Values.ToArray();
        var columnNames = existingRow.ColumnNames.ToArray();

        // EXCLUDED pseudo-table is already set in context by HandleConflictResolution
        foreach (var setClause in updateClauses)
        {
            for (int i = 0; i < columnNames.Length; i++)
            {
                if (columnNames[i].Equals(setClause.ColumnName, StringComparison.OrdinalIgnoreCase))
                {
                    newValues[i] = evaluator.Evaluate(setClause.Value, existingRow);
                    break;
                }
            }
        }

        // Recalculate STORED computed columns
        var storedComputedColumns = table.Columns.Where(c => c.IsComputed && c.IsStored).ToList();
        var intermediateRow = new WitSqlRow(newValues, columnNames);

        foreach (var computedCol in storedComputedColumns)
        {
            for (int i = 0; i < columnNames.Length; i++)
            {
                if (columnNames[i].Equals(computedCol.Name, StringComparison.OrdinalIgnoreCase))
                {
                    if (computedCol.ResolveComputed() is not null)
                    {
                        var expr = computedCol.ResolveComputed()!;
                        newValues[i] = evaluator.Evaluate(expr, intermediateRow);
                    }
                    break;
                }
            }
        }

        RenewRowVersions(table, newValues, columnNames);

        var updatedRow = new WitSqlRow(newValues, columnNames);

        // DO UPDATE is an update, and its triggers are an UPDATE's triggers - known issue 13, fixed
        // 2026-08-09. Until then none of the three fired and an audit trigger missed every upserted
        // row. The columns are the ones the DO UPDATE clause names, for UPDATE OF.
        var assignedColumns = updateClauses
            .Select(clause => clause.ColumnName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        WitSqlRow? beforeRow = updatedRow;

        if (!FireTriggers(table.Name, TriggerEvent.Update, TriggerTime.Before, existingRow,
                ref beforeRow, assignedColumns))
            return existingRow; // Cancelled: the row stays as it was

        updatedRow = beforeRow!.Value;

        WitSqlRow? insteadOfRow = updatedRow;

        if (FireInsteadOfTrigger(table.Name, TriggerEvent.Update, existingRow, ref insteadOfRow,
                assignedColumns))
            return existingRow;

        // Validate constraints
        ValidateNotNullConstraints(table, updatedRow);
        updatedRow = CoerceDeclaredScale(table, updatedRow);
        ValidateConstraints(table, updatedRow, table.Name, rowId);

        // Perform update
        updatedRow = HandleReferentialUpdate(table.Name, rowId, existingRow, updatedRow);
        m_context.Database.UpdateRow(table.Name, rowId, updatedRow);

        WitSqlRow? afterRow = updatedRow;
        FireTriggers(table.Name, TriggerEvent.Update, TriggerTime.After, existingRow, ref afterRow,
            assignedColumns);

        return updatedRow;
    }

    #endregion
}
