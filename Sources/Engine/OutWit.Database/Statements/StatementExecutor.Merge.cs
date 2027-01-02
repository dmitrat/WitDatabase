using OutWit.Database.Definitions;
using OutWit.Database.Expressions;
using OutWit.Database.Interfaces;
using OutWit.Database.Parser.Expressions;
using OutWit.Database.Parser.Schema.Clauses;
using OutWit.Database.Parser.Schema.MergeClauses;
using OutWit.Database.Parser.Schema.Types;
using OutWit.Database.Parser.Statements;
using OutWit.Database.Sql;
using OutWit.Database.Types;
using OutWit.Database.Values;

namespace OutWit.Database.Statements;

/// <summary>
/// MERGE and TRUNCATE statement execution.
/// </summary>
public sealed partial class StatementExecutor
{
    #region TRUNCATE

    private WitSqlResult ExecuteTruncate(WitSqlStatementTruncate truncate)
    {
        // Verify table exists
        var table = m_context.Database.GetTable(truncate.TableName)
            ?? throw new InvalidOperationException($"Table '{truncate.TableName}' not found");

        // TRUNCATE does NOT fire triggers (that's intentional per SQL standard)
        m_context.Database.TruncateTable(truncate.TableName);

        // Update context
        m_context.LastChangesCount = 0;

        return new WitSqlResult(0);
    }

    #endregion

    #region MERGE

    private WitSqlResult ExecuteMerge(WitSqlStatementMerge merge)
    {
        var targetTable = m_context.Database.GetTable(merge.TargetTable)
            ?? throw new InvalidOperationException($"Target table '{merge.TargetTable}' not found");

        foreach (var whenClause in merge.WhenClauses)
        {
            CheckAssignments(targetTable, whenClause.SetClauses);

            if (whenClause.ActionType != MergeActionType.Insert)
                continue;

            CheckInsertColumns(targetTable, whenClause.InsertColumns);
            CheckInsertCount(targetTable, whenClause.InsertColumns, whenClause.InsertValues?.Count ?? 0);
        }

        // Build source iterator
        IResultIterator sourceIterator;
        if (merge.SourceSelect != null)
        {
            // Source is a subquery
            sourceIterator = m_planner.Plan(merge.SourceSelect);
        }
        else if (merge.SourceTable != null)
        {
            // Source is a table
            sourceIterator = m_context.Database.CreateTableScan(merge.SourceTable);
        }
        else
        {
            throw new InvalidOperationException("MERGE statement must have a source table or subquery");
        }

        sourceIterator.Open();
        var evaluator = new ExpressionEvaluator(m_context);

        // Build alias mapping for column references
        var targetAlias = merge.TargetAlias ?? merge.TargetTable;
        var sourceAlias = merge.SourceAlias ?? merge.SourceTable ?? "_source";

        int rowsAffected = 0;

        try
        {
            // Process each source row
            foreach (var sourceRow in ReadMergeSource(merge, sourceIterator))
            {

                // Find matching row in target table
                var (matchedRowId, matchedTargetRow) = FindMatchingTargetRow(
                    targetTable, merge.OnCondition, sourceRow, evaluator, targetAlias, sourceAlias);

                // Process WHEN clauses in order - first matching clause wins
                foreach (var whenClause in merge.WhenClauses)
                {
                    bool shouldProcess = whenClause.IsMatched
                        ? matchedRowId != null
                        : matchedRowId == null;

                    if (!shouldProcess)
                        continue;

                    // Check additional condition if present (supports complex expressions)
                    if (whenClause.Condition != null)
                    {
                        var combinedRow = BuildMergeRow(matchedTargetRow, sourceRow, targetAlias, sourceAlias);
                        var conditionResult = evaluator.Evaluate(whenClause.Condition, combinedRow);
                        if (!conditionResult.IsTrue)
                            continue;
                    }

                    // Execute the action
                    var executed = ExecuteMergeAction(
                        targetTable, whenClause,
                        matchedRowId, matchedTargetRow, sourceRow,
                        evaluator, targetAlias, sourceAlias);

                    if (executed)
                        rowsAffected++;

                    // Only execute the first matching WHEN clause
                    break;
                }
            }
        }
        finally
        {
            sourceIterator.Dispose();
        }

        m_context.LastChangesCount = rowsAffected;
        return new WitSqlResult(rowsAffected);
    }

    /// <summary>
    /// Reads the source rows of a MERGE. They are taken one after another, and a row may match what the one
    /// before it has written; the source itself is read as it was before the statement, so a query, which
    /// may read the target, is read to the end first.
    /// </summary>
    private static IEnumerable<WitSqlRow> ReadMergeSource(WitSqlStatementMerge merge, IResultIterator source)
    {
        var rows = Rows();

        return merge.SourceSelect != null || merge.TargetTable.Equals(merge.SourceTable, StringComparison.OrdinalIgnoreCase)
            ? rows.ToList()
            : rows;

        IEnumerable<WitSqlRow> Rows()
        {
            while (source.MoveNext())
                yield return source.Current;
        }
    }

    /// <summary>
    /// Executes a MERGE action (UPDATE, DELETE, or INSERT).
    /// </summary>
    /// <returns>True if an action was executed.</returns>
    private bool ExecuteMergeAction(
        DefinitionTable targetTable,
        ClauseMergeWhen whenClause,
        long? matchedRowId,
        WitSqlRow? matchedTargetRow,
        WitSqlRow sourceRow,
        ExpressionEvaluator evaluator,
        string targetAlias,
        string sourceAlias)
    {
        switch (whenClause.ActionType)
        {
            case MergeActionType.Update:
                if (matchedRowId != null && whenClause.SetClauses != null)
                {
                    ExecuteMergeUpdate(targetTable, matchedRowId.Value, matchedTargetRow!.Value,
                        sourceRow, whenClause.SetClauses, evaluator, targetAlias, sourceAlias);
                    return true;
                }
                break;

            case MergeActionType.Delete:
                if (matchedRowId != null)
                {
                    ExecuteMergeDelete(targetTable, matchedRowId.Value, matchedTargetRow!.Value);
                    return true;
                }
                break;

            case MergeActionType.Insert:
                if (matchedRowId == null)
                {
                    ExecuteMergeInsert(targetTable, sourceRow, whenClause, evaluator, sourceAlias);
                    return true;
                }
                break;
        }

        return false;
    }

    /// <summary>
    /// Finds a matching row in the target table based on the ON condition.
    /// </summary>
    private (long? RowId, WitSqlRow? Row) FindMatchingTargetRow(
        DefinitionTable targetTable,
        WitSqlExpression onCondition,
        WitSqlRow sourceRow,
        ExpressionEvaluator evaluator,
        string targetAlias,
        string sourceAlias)
    {
        var iterator = m_context.Database.CreateTableScan(targetTable.Name);
        iterator.Open();

        try
        {
            while (iterator.MoveNext())
            {
                var targetRow = iterator.Current;
                var combinedRow = BuildMergeRow(targetRow, sourceRow, targetAlias, sourceAlias);

                var matchResult = evaluator.Evaluate(onCondition, combinedRow);
                if (matchResult.IsTrue)
                {
                    var rowId = targetRow["_rowid"].AsInt64();
                    return (rowId, targetRow);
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
    /// Builds a combined row from target and source rows with proper aliasing.
    /// Supports complex expressions by providing both aliased and unaliased column access.
    /// </summary>
    private static WitSqlRow BuildMergeRow(
        WitSqlRow? targetRow,
        WitSqlRow sourceRow,
        string targetAlias,
        string sourceAlias)
    {
        var values = new List<WitSqlValue>();
        var names = new List<string>();

        // Add target columns with alias prefix
        if (targetRow != null)
        {
            for (int i = 0; i < targetRow.Value.ColumnCount; i++)
            {
                var colName = targetRow.Value.ColumnNames[i];
                var value = targetRow.Value[i];

                // Add with alias prefix (t.Column)
                values.Add(value);
                names.Add($"{targetAlias}.{colName}");

                // Also add without prefix for simple references (skip _rowid)
                if (!colName.Equals("_rowid", StringComparison.OrdinalIgnoreCase))
                {
                    values.Add(value);
                    names.Add(colName);
                }
            }
        }

        // Add source columns with alias prefix
        for (int i = 0; i < sourceRow.ColumnCount; i++)
        {
            var colName = sourceRow.ColumnNames[i];
            var value = sourceRow[i];

            // Add with alias prefix (s.Column)
            values.Add(value);
            names.Add($"{sourceAlias}.{colName}");

            // Also add without prefix for unqualified references
            // (only if not conflicting with target columns)
            if (targetRow == null || !targetRow.Value.ColumnNames.Contains(colName, StringComparer.OrdinalIgnoreCase))
            {
                values.Add(value);
                names.Add(colName);
            }
        }

        return new WitSqlRow([.. values], [.. names]);
    }

    /// <summary>
    /// Executes the UPDATE action for a MERGE statement.
    /// </summary>
    private void ExecuteMergeUpdate(
        DefinitionTable targetTable,
        long rowId,
        WitSqlRow targetRow,
        WitSqlRow sourceRow,
        IReadOnlyList<ClauseSet> setClauses,
        ExpressionEvaluator evaluator,
        string targetAlias,
        string sourceAlias)
    {
        var combinedRow = BuildMergeRow(targetRow, sourceRow, targetAlias, sourceAlias);
        var newValues = targetRow.Values.ToArray();
        var columnNames = targetRow.ColumnNames.ToArray();

        foreach (var setClause in setClauses)
        {
            for (int i = 0; i < columnNames.Length; i++)
            {
                if (columnNames[i].Equals(setClause.ColumnName, StringComparison.OrdinalIgnoreCase))
                {
                    newValues[i] = evaluator.Evaluate(setClause.Value, combinedRow);
                    break;
                }
            }
        }

        // Recalculate STORED computed columns
        RecalculateStoredComputedColumns(targetTable, newValues, columnNames, evaluator);

        RenewRowVersions(targetTable, newValues, columnNames);

        var updatedRow = new WitSqlRow(newValues, columnNames);

        // The columns this MERGE names, for UPDATE OF. The matched half of a MERGE is an update and
        // is treated as one throughout - known issue 13, fixed 2026-08-09: until then none of the
        // three triggers below fired at all and an audit trigger missed every merged row.
        var assignedColumns = setClauses
            .Select(clause => clause.ColumnName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        WitSqlRow? beforeRow = updatedRow;

        if (!FireTriggers(targetTable.Name, TriggerEvent.Update, TriggerTime.Before, targetRow,
                ref beforeRow, assignedColumns))
            return; // Cancelled by a BEFORE trigger, exactly as it cancels an ordinary UPDATE

        updatedRow = beforeRow!.Value;

        // An INSTEAD OF trigger stands in for the write here as it does for an UPDATE: the matched
        // half of a MERGE is an update, and one rule beats two exceptions.
        WitSqlRow? insteadOfRow = updatedRow;

        if (FireInsteadOfTrigger(targetTable.Name, TriggerEvent.Update, targetRow, ref insteadOfRow,
                assignedColumns))
            return;

        // Validate constraints
        ValidateNotNullConstraints(targetTable, updatedRow);
        updatedRow = CoerceDeclaredScale(targetTable, updatedRow);
        ValidateConstraints(targetTable, updatedRow, targetTable.Name, rowId);

        // Perform update
        updatedRow = HandleReferentialUpdate(targetTable.Name, rowId, targetRow, updatedRow);
        m_context.Database.UpdateRow(targetTable.Name, rowId, updatedRow);

        WitSqlRow? afterRow = updatedRow;
        FireTriggers(targetTable.Name, TriggerEvent.Update, TriggerTime.After, targetRow, ref afterRow,
            assignedColumns);
    }

    /// <summary>
    /// Gives a row that is being changed a new value in each of its ROWVERSION columns.
    /// </summary>
    private void RenewRowVersions(DefinitionTable table, WitSqlValue[] values, string[] columnNames)
    {
        foreach (var column in table.Columns.Where(column => column.Type == WitDataType.RowVersion))
        {
            var index = Array.FindIndex(columnNames, name => name.Equals(column.Name, StringComparison.OrdinalIgnoreCase));
            if (index >= 0)
                values[index] = WitSqlValue.FromRowVersion(m_context.Database.GetNextRowVersion(table.Name));
        }
    }

    /// <summary>
    /// Executes the DELETE action for a MERGE statement: a delete like any other, with its triggers and
    /// with what the foreign keys that refer to the row ask for.
    /// </summary>
    private void ExecuteMergeDelete(DefinitionTable targetTable, long rowId, WitSqlRow targetRow)
    {
        WitSqlRow? noRow = null;

        if (!FireTriggers(targetTable.Name, TriggerEvent.Delete, TriggerTime.Before, targetRow, ref noRow, null))
            return;

        if (FireInsteadOfTrigger(targetTable.Name, TriggerEvent.Delete, targetRow, ref noRow, null))
            return;

        HandleReferentialDelete(targetTable.Name, rowId, targetRow);
        m_context.Database.DeleteRow(targetTable.Name, rowId);

        FireTriggers(targetTable.Name, TriggerEvent.Delete, TriggerTime.After, targetRow, ref noRow, null);
    }

    /// <summary>
    /// Executes the INSERT action for a MERGE statement, as an insert like any other.
    /// </summary>
    private void ExecuteMergeInsert(
        DefinitionTable targetTable,
        WitSqlRow sourceRow,
        ClauseMergeWhen whenClause,
        ExpressionEvaluator evaluator,
        string sourceAlias)
    {
        // The source row under its alias, for the expressions of the value list
        var sourceRowForEval = BuildSourceRowForEval(sourceRow, sourceAlias);

        var given = whenClause.InsertValues?
            .Select(value => evaluator.Evaluate(value, sourceRowForEval))
            .ToArray() ?? [];

        var (row, _, generatedKeys) = BuildNewRow(targetTable, whenClause.InsertColumns, given, evaluator);

        WitSqlRow? beforeRow = row;
        if (!FireTriggers(targetTable.Name, TriggerEvent.Insert, TriggerTime.Before, null, ref beforeRow, null))
            return;

        row = beforeRow!.Value;

        WitSqlRow? insteadOfRow = row;
        if (FireInsteadOfTrigger(targetTable.Name, TriggerEvent.Insert, null, ref insteadOfRow, null))
            return;

        row = CoerceDeclaredScale(targetTable, row);
        ValidateConstraintsWithAutoGen(targetTable, row, targetTable.Name, generatedKeys);
        m_context.Database.InsertRow(targetTable.Name, row);

        WitSqlRow? afterRow = row;
        FireTriggers(targetTable.Name, TriggerEvent.Insert, TriggerTime.After, null, ref afterRow, null);
    }

    /// <summary>
    /// Builds a row from source with alias prefix for expression evaluation.
    /// </summary>
    private static WitSqlRow BuildSourceRowForEval(WitSqlRow sourceRow, string sourceAlias)
    {
        var values = new List<WitSqlValue>();
        var names = new List<string>();

        for (int i = 0; i < sourceRow.ColumnCount; i++)
        {
            var value = sourceRow[i];
            var colName = sourceRow.ColumnNames[i];

            // Add with alias prefix
            values.Add(value);
            names.Add($"{sourceAlias}.{colName}");

            // Also add without prefix
            values.Add(value);
            names.Add(colName);
        }

        return new WitSqlRow([.. values], [.. names]);
    }

    /// <summary>
    /// Recalculates STORED computed columns for a row.
    /// </summary>
    private static void RecalculateStoredComputedColumns(
        DefinitionTable table,
        WitSqlValue[] values,
        string[] columnNames,
        ExpressionEvaluator evaluator)
    {
        var storedComputedColumns = table.Columns.Where(c => c.IsComputed && c.IsStored).ToList();
        if (storedComputedColumns.Count == 0)
            return;

        var intermediateRow = new WitSqlRow(values, columnNames);

        foreach (var computedCol in storedComputedColumns)
        {
            for (int i = 0; i < columnNames.Length; i++)
            {
                if (columnNames[i].Equals(computedCol.Name, StringComparison.OrdinalIgnoreCase))
                {
                    if (computedCol.ResolveComputed() is not null)
                    {
                        var expr = computedCol.ResolveComputed()!;
                        values[i] = evaluator.Evaluate(expr, intermediateRow);
                    }
                    break;
                }
            }
        }
    }

    #endregion
}
