using OutWit.Database.Definitions;
using OutWit.Database.Expressions;
using OutWit.Database.Parser.Statements;
using OutWit.Database.Sql;
using OutWit.Database.Types;
using OutWit.Database.Values;

namespace OutWit.Database.Statements;

/// <summary>
/// What the foreign keys ask of the rows that refer to a row, when that row is deleted or gets
/// another key.
/// </summary>
public sealed partial class StatementExecutor
{
    #region Fields

    /// <summary>
    /// Rows whose cascade is currently in flight, so a reference cycle stops instead of recursing
    /// until the stack ends. Keyed by table and row id.
    /// </summary>
    private readonly HashSet<(string Table, long RowId)> m_cascadingRows = new();

    /// <summary>
    /// Rows the DELETE that is running will take as well: one of them that refers to another does
    /// not hold it back, and is not rewritten for it.
    /// </summary>
    private HashSet<(string Table, long RowId)> m_leavingRows = new();

    #endregion

    #region Delete

    /// <summary>
    /// Does what the foreign keys ask for when a row is deleted.
    /// </summary>
    /// <param name="tableName">The table the row is deleted from.</param>
    /// <param name="rowId">The row's number.</param>
    /// <param name="row">The row, as it is before the delete.</param>
    /// <param name="replacement">
    /// The row that takes its place, for INSERT OR REPLACE. A foreign key whose values it carries on
    /// is not touched by the delete.
    /// </param>
    /// <remarks>
    /// Cascading is recursive: a cascaded child is itself cascaded from. Once self-references are
    /// allowed, a cycle - A parents B, B parents A, reachable whenever the key is nullable - would
    /// recurse until the stack ends, and a StackOverflowException cannot be caught: it takes the host
    /// process down. Tracking the rows already in flight bounds it exactly, without an arbitrary depth
    /// limit that would silently truncate a deep but legitimate tree.
    /// </remarks>
    private void HandleReferentialDelete(string tableName, long rowId, WitSqlRow row, WitSqlRow? replacement = null)
    {
        var parentTable = m_context.Database.GetTable(tableName);
        if (parentTable == null || !m_cascadingRows.Add((parentTable.Name, rowId)))
            return;

        try
        {
            foreach (var (childTable, foreignKey) in FindReferencingForeignKeys(tableName)
                         .OrderBy(reference => GetTurn(reference.ForeignKey.OnDelete)))
            {
                var referencedColumns = GetReferencedColumns(foreignKey, parentTable);
                if (referencedColumns == null)
                    continue;

                var oldValues = referencedColumns.Select(column => row[column]).ToArray();

                if (replacement.HasValue &&
                    !ReferencedValuesChanged(oldValues, referencedColumns.Select(column => replacement.Value[column]).ToArray()))
                    continue;

                ApplyDeleteAction(childTable, foreignKey, oldValues);
            }
        }
        finally
        {
            m_cascadingRows.Remove((parentTable.Name, rowId));
        }
    }

    private void ApplyDeleteAction(DefinitionTable childTable, DefinitionForeignKey foreignKey, WitSqlValue[] oldValues)
    {
        if (foreignKey.OnDelete is ReferenceAction.NoAction or ReferenceAction.Restrict)
        {
            if (HasReferencingRows(childTable, foreignKey, oldValues))
            {
                throw new InvalidOperationException(
                    $"Cannot delete row from '{foreignKey.ForeignTable}': " +
                    $"foreign key constraint on '{childTable.Name}' references it");
            }

            return;
        }

        foreach (var (rowId, childRow) in FindReferencingRows(childTable, foreignKey, oldValues))
        {
            if (foreignKey.OnDelete == ReferenceAction.Cascade)
            {
                DeleteCascadedChildRow(childTable, rowId);
                continue;
            }

            // It goes in its own turn, so there is nothing to write into it.
            if (m_leavingRows.Contains((childTable.Name, rowId)))
                continue;

            var values = foreignKey.OnDelete == ReferenceAction.SetDefault
                ? GetForeignKeyDefaults(childTable, foreignKey, childRow, oldValues, newValues: null)
                : foreignKey.Columns.Select(_ => WitSqlValue.Null).ToArray();

            WriteCascadedChildRow(childTable, rowId, childRow, SetColumns(childRow, foreignKey.Columns, values),
                foreignKey.Columns);
        }
    }

    /// <summary>
    /// Deletes one row a foreign key is cascading to, with the rows that hang on it in their turn,
    /// firing the child table's DELETE triggers around it. In 15.1.0 and before the row went silently.
    /// </summary>
    /// <remarks>
    /// The rules are those of <see cref="WriteCascadedChildRow"/>: a trigger that cancels the row, or
    /// that stands in for the delete, would leave it pointing at a parent that is gone, so the
    /// statement is refused.
    /// </remarks>
    private void DeleteCascadedChildRow(DefinitionTable childTable, long rowId)
    {
        // The cascade or a trigger of a row before this one may have taken it already.
        var found = m_context.Database.GetRowById(childTable.Name, rowId);
        if (!found.HasValue)
            return;

        var row = found.Value;

        var insteadOf = m_context.Database
            .GetTriggersForTable(childTable.Name, TriggerEvent.Delete, TriggerTime.InsteadOf)
            .FirstOrDefault();

        if (insteadOf != null)
        {
            throw new InvalidOperationException(
                $"The trigger '{insteadOf.Name}' is INSTEAD OF DELETE on '{childTable.Name}', and a "
                + "foreign key is cascading to a row of that table. Standing in for that delete would "
                + "leave the row pointing at a key that no longer exists, so the statement is refused "
                + "rather than the constraint broken.");
        }

        WitSqlRow? noRow = null;

        if (!FireTriggers(childTable.Name, TriggerEvent.Delete, TriggerTime.Before, row, ref noRow, null))
        {
            throw new InvalidOperationException(
                $"A BEFORE DELETE trigger on '{childTable.Name}' cancelled a row a foreign key was "
                + "cascading to. Keeping it would leave the row pointing at a key that no longer "
                + "exists, so the statement is refused rather than the constraint broken.");
        }

        HandleReferentialDelete(childTable.Name, rowId, row);

        // A trigger that deleted the row itself has told the table's triggers so.
        if (!m_context.Database.GetRowById(childTable.Name, rowId).HasValue)
            return;

        m_context.Database.DeleteRow(childTable.Name, rowId);

        WitSqlRow? afterRow = null;
        FireTriggers(childTable.Name, TriggerEvent.Delete, TriggerTime.After, row, ref afterRow, null);
    }

    /// <summary>
    /// Notes which rows a DELETE is about to take, so that NO ACTION between two of them does not
    /// refuse the statement: <c>DELETE FROM Tree</c> leaves no row that refers to a missing one.
    /// </summary>
    /// <remarks>
    /// Not with a trigger that may keep a row: then only its own turn shows whether the row goes.
    /// </remarks>
    private void NoteLeavingRows(DefinitionTable table, IEnumerable<long> rowIds)
    {
        if (!FindReferencingForeignKeys(table.Name).Any(reference => IsSameTable(reference.ChildTable, table)))
            return;

        if (m_context.Database.GetTriggersForTable(table.Name, TriggerEvent.Delete, TriggerTime.Before).Any() ||
            m_context.Database.GetTriggersForTable(table.Name, TriggerEvent.Delete, TriggerTime.InsteadOf).Any())
            return;

        m_leavingRows = rowIds.Select(rowId => (table.Name, rowId)).ToHashSet();
    }

    #endregion

    #region Update

    /// <summary>
    /// Does what the foreign keys ask for when the columns they refer to change.
    /// </summary>
    /// <returns>
    /// The new row, which is another one when it refers to itself: its own foreign key follows then.
    /// </returns>
    /// <remarks>
    /// CASCADE means something different here than it does for a delete: the child's key is rewritten
    /// to the new value rather than the child being removed. The child's own children follow it in
    /// their turn; in 15.1.0 and before they stayed behind, pointing at a key that was gone.
    /// </remarks>
    private WitSqlRow HandleReferentialUpdate(string tableName, long rowId, WitSqlRow oldRow, WitSqlRow newRow)
    {
        var parentTable = m_context.Database.GetTable(tableName);
        if (parentTable == null || !m_cascadingRows.Add((parentTable.Name, rowId)))
            return newRow;

        try
        {
            foreach (var (childTable, foreignKey) in FindReferencingForeignKeys(tableName)
                         .OrderBy(reference => GetTurn(reference.ForeignKey.OnUpdate)))
            {
                var referencedColumns = GetReferencedColumns(foreignKey, parentTable);
                if (referencedColumns == null)
                    continue;

                var oldValues = referencedColumns.Select(column => oldRow[column]).ToArray();
                var newValues = referencedColumns.Select(column => newRow[column]).ToArray();

                // Only a change to the referenced columns concerns a foreign key. An UPDATE that
                // leaves them alone must not disturb children.
                if (!ReferencedValuesChanged(oldValues, newValues))
                    continue;

                ApplyUpdateAction(childTable, foreignKey, oldValues, newValues);

                // The row itself may be one of those that refer to it.
                if (IsSameTable(childTable, parentTable) && RowReferencesParent(newRow, foreignKey.Columns, oldValues))
                {
                    newRow = PrepareCascadedRow(childTable,
                        FollowUpdatedKey(childTable, foreignKey, newRow, oldValues, newValues));

                    ValidateCascadedRow(childTable, rowId, newRow,
                        foreignKey.Columns.ToHashSet(StringComparer.OrdinalIgnoreCase));
                }
            }
        }
        finally
        {
            m_cascadingRows.Remove((parentTable.Name, rowId));
        }

        return newRow;
    }

    private void ApplyUpdateAction(DefinitionTable childTable, DefinitionForeignKey foreignKey,
        WitSqlValue[] oldValues, WitSqlValue[] newValues)
    {
        foreach (var (rowId, childRow) in FindReferencingRows(childTable, foreignKey, oldValues))
        {
            WriteCascadedChildRow(childTable, rowId, childRow,
                FollowUpdatedKey(childTable, foreignKey, childRow, oldValues, newValues), foreignKey.Columns);
        }
    }

    /// <summary>
    /// A row that refers to a key as the foreign key wants it once that key has changed.
    /// </summary>
    private WitSqlRow FollowUpdatedKey(DefinitionTable childTable, DefinitionForeignKey foreignKey, WitSqlRow row,
        WitSqlValue[] oldValues, WitSqlValue[] newValues)
    {
        var values = foreignKey.OnUpdate switch
        {
            ReferenceAction.Cascade => newValues,
            ReferenceAction.SetNull => foreignKey.Columns.Select(_ => WitSqlValue.Null).ToArray(),
            ReferenceAction.SetDefault => GetForeignKeyDefaults(childTable, foreignKey, row, oldValues, newValues),
            _ => throw new InvalidOperationException(
                $"Cannot update the referenced key of '{foreignKey.ForeignTable}': " +
                $"foreign key constraint on '{childTable.Name}' references it")
        };

        return SetColumns(row, foreignKey.Columns, values);
    }

    /// <summary>
    /// Writes one row a foreign key is cascading to, firing the child table's UPDATE triggers around
    /// it - which is what a cascade never did until known issue 13 was fixed on 2026-08-09.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The columns a cascade "names"</b>, for <c>UPDATE OF</c>, are the foreign key's own: they are
    /// exactly the ones it rewrites. So a trigger declared on the FK column fires and one declared on
    /// another column does not, which is the same rule an ordinary UPDATE follows.
    /// </para>
    /// <para>
    /// <b>A cancellation is an error, not a skip.</b> A BEFORE trigger that cancels a cascaded row -
    /// or an INSTEAD OF trigger standing in for the write - would leave the child pointing at a parent
    /// key that no longer exists, so the trigger would be given the power to break referential
    /// integrity silently. The statement fails instead and says which trigger did it. Decided with
    /// Dmitry, 2026-08-09; PostgreSQL allows the skip and lets the constraint break, and this engine
    /// does not.
    /// </para>
    /// </remarks>
    private void WriteCascadedChildRow(DefinitionTable childTable, long rowId, WitSqlRow oldRow, WitSqlRow newRow,
        IReadOnlyList<string> foreignKeyColumns)
    {
        var assignedColumns = foreignKeyColumns.ToHashSet(StringComparer.OrdinalIgnoreCase);

        var insteadOf = m_context.Database
            .GetTriggersForTable(childTable.Name, TriggerEvent.Update, TriggerTime.InsteadOf)
            .FirstOrDefault(trigger => trigger.WatchesAnyOf(assignedColumns));

        if (insteadOf != null)
        {
            throw new InvalidOperationException(
                $"The trigger '{insteadOf.Name}' is INSTEAD OF UPDATE on '{childTable.Name}', and a "
                + "foreign key is cascading to a row of that table. Standing in for that write would "
                + "leave the row pointing at a key that no longer exists, so the statement is refused "
                + "rather than the constraint broken.");
        }

        WitSqlRow? beforeRow = PrepareCascadedRow(childTable, newRow);

        if (!FireTriggers(childTable.Name, TriggerEvent.Update, TriggerTime.Before, oldRow, ref beforeRow,
                assignedColumns))
        {
            throw new InvalidOperationException(
                $"A BEFORE UPDATE trigger on '{childTable.Name}' cancelled a row a foreign key was "
                + "cascading to. Skipping it would leave the row pointing at a key that no longer "
                + "exists, so the statement is refused rather than the constraint broken.");
        }

        var written = beforeRow!.Value;

        ValidateCascadedRow(childTable, rowId, written, assignedColumns);

        written = HandleReferentialUpdate(childTable.Name, rowId, oldRow, written);

        m_context.Database.UpdateRow(childTable.Name, rowId, written);

        WitSqlRow? afterRow = written;
        FireTriggers(childTable.Name, TriggerEvent.Update, TriggerTime.After, oldRow, ref afterRow,
            assignedColumns);
    }

    /// <summary>
    /// Brings along what follows from a row's other columns: the stored computed ones and ROWVERSION.
    /// </summary>
    private WitSqlRow PrepareCascadedRow(DefinitionTable table, WitSqlRow row)
    {
        var values = row.Values.ToArray();
        var names = row.ColumnNames.ToArray();

        RecalculateStoredComputedColumns(table, values, names, new ExpressionEvaluator(m_context));
        RenewRowVersions(table, values, names);

        return new WitSqlRow(values, names);
    }

    /// <summary>
    /// Holds a row a foreign key has rewritten to the child table's own rules: NOT NULL of the columns
    /// it wrote, CHECK, and UNIQUE where one of those columns is part of it.
    /// </summary>
    /// <remarks>
    /// Not to the table's other foreign keys. Of two that share a column each is followed in its own
    /// turn, and until the second has been, the row may point at a key that is still to come.
    /// </remarks>
    private void ValidateCascadedRow(DefinitionTable childTable, long rowId, WitSqlRow row,
        HashSet<string> assignedColumns)
    {
        foreach (var column in childTable.Columns)
        {
            if (!column.Nullable && assignedColumns.Contains(column.Name) && row[column.Name].IsNull)
                throw new InvalidOperationException($"NOT NULL constraint failed: {childTable.Name}.{column.Name}");
        }

        ValidateCheckConstraints(childTable, row, childTable.Name);
        ValidateUniqueConstraintsFastPath(childTable, row, childTable.Name, rowId, assignedColumns);

        foreach (var constraint in childTable.NamedConstraints ?? [])
        {
            if (constraint.Type == ConstraintType.Check)
                ValidateNamedCheckConstraint(constraint, row, childTable.Name, new ExpressionEvaluator(m_context));
        }
    }

    #endregion

    #region Tools

    /// <summary>
    /// Enumerates every foreign key pointing at <paramref name="tableName"/>, from any of the three
    /// places one can be declared: on a column, on the table, or as a named constraint.
    /// </summary>
    /// <remarks>
    /// Self-references are included. They used to be skipped outright, which made ON DELETE CASCADE
    /// leave the child behind and - the damaging half - made ON DELETE RESTRICT raise nothing, so
    /// the safe-looking declaration was the one that orphaned rows.
    /// </remarks>
    private List<(DefinitionTable ChildTable, DefinitionForeignKey ForeignKey)> FindReferencingForeignKeys(
        string tableName)
    {
        var result = new List<(DefinitionTable ChildTable, DefinitionForeignKey ForeignKey)>();

        if (m_context.Database is not Engine.WitSqlEngine engine)
            return result;

        foreach (var childTableName in engine.GetAllTableNames())
        {
            var childTable = m_context.Database.GetTable(childTableName);
            if (childTable == null)
                continue;

            var foreignKeys = childTable.Columns.Select(column => column.ForeignKey)
                .Concat(childTable.ForeignKeys ?? [])
                .Concat((childTable.NamedConstraints ?? [])
                    .Where(constraint => constraint.Type == ConstraintType.ForeignKey)
                    .Select(constraint => constraint.ForeignKey));

            foreach (var foreignKey in foreignKeys)
            {
                if (foreignKey != null && PointsAt(foreignKey, tableName))
                    result.Add((childTable, foreignKey));
            }
        }

        return result;
    }

    /// <summary>
    /// When a foreign key has its turn among those that refer to the same row. NO ACTION asks what is
    /// left once the others are done: a row that another key of its own takes along holds nothing back.
    /// </summary>
    private static int GetTurn(ReferenceAction action) => action switch
    {
        ReferenceAction.Restrict => 0,
        ReferenceAction.Cascade => 1,
        ReferenceAction.NoAction => 3,
        _ => 2
    };

    private static bool PointsAt(DefinitionForeignKey foreignKey, string tableName) =>
        foreignKey.ForeignTable.Equals(tableName, StringComparison.OrdinalIgnoreCase);

    private static bool IsSameTable(DefinitionTable one, DefinitionTable other) =>
        one.Name.Equals(other.Name, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The columns of the parent a foreign key refers to, or null when they cannot be told.
    /// </summary>
    /// <remarks>
    /// They are <b>not</b> the parent's primary key unless the foreign key says so.
    /// <see cref="DefinitionForeignKey.ForeignColumns"/> names them; only when it is absent does the
    /// reference fall back to the primary key. Comparing against the primary key regardless - which is
    /// what this code did - goes wrong in both directions at once as soon as a key points anywhere
    /// else, and a foreign key to a UNIQUE column is ordinary schema: a child whose referenced row
    /// still exists gets deleted, and a child whose referenced row is gone survives as an orphan.
    /// </remarks>
    private static IReadOnlyList<string>? GetReferencedColumns(DefinitionForeignKey foreignKey, DefinitionTable parentTable)
    {
        IReadOnlyList<string>? columns = foreignKey.ForeignColumns is { Count: > 0 } named
            ? named.ToList()
            : GetPrimaryKeyColumns(parentTable);

        // A key whose local column count does not line up with what it references cannot be matched
        // safely. Skipping is the honest answer; guessing positionally is the defect being fixed.
        return columns?.Count == foreignKey.Columns.Count ? columns : null;
    }

    private static List<string>? GetPrimaryKeyColumns(DefinitionTable table)
    {
        var pkColumns = table.PrimaryKey?.ToList();
        if (pkColumns is { Count: > 0 })
            return pkColumns;

        var pkCol = table.Columns.FirstOrDefault(c => c.IsPrimaryKey);
        return pkCol != null ? [pkCol.Name] : null;
    }

    private static bool ReferencedValuesChanged(WitSqlValue[] oldValues, WitSqlValue[] newValues)
    {
        for (int i = 0; i < oldValues.Length; i++)
        {
            if (oldValues[i].IsNull != newValues[i].IsNull)
                return true;

            if (!oldValues[i].IsNull && oldValues[i].CompareTo(newValues[i]) != 0)
                return true;
        }

        return false;
    }

    /// <summary>
    /// Checks if there are any rows in the child table that refer to the key and stay there.
    /// </summary>
    private bool HasReferencingRows(DefinitionTable childTable, DefinitionForeignKey foreignKey, WitSqlValue[] keys) =>
        FindReferencingRows(childTable, foreignKey, keys)
            .Any(child => !m_leavingRows.Contains((childTable.Name, child.RowId)));

    /// <summary>
    /// Finds all rows in the child table that refer to the key, but for those whose own turn has come
    /// already: the row the cascade started from, and the ones between it and here.
    /// </summary>
    private List<(long RowId, WitSqlRow Row)> FindReferencingRows(DefinitionTable childTable,
        DefinitionForeignKey foreignKey, WitSqlValue[] keys)
    {
        var result = new List<(long RowId, WitSqlRow Row)>();

        // NULL refers to nothing and nothing refers to it.
        if (keys.Any(key => key.IsNull))
            return result;

        using var iterator = m_context.Database.CreateTableScan(childTable.Name);
        iterator.Open();

        while (iterator.MoveNext())
        {
            if (!RowReferencesParent(iterator.Current, foreignKey.Columns, keys))
                continue;

            var rowId = iterator.Current["_rowid"].AsInt64();
            if (!m_cascadingRows.Contains((childTable.Name, rowId)))
                result.Add((rowId, iterator.Current));
        }

        return result;
    }

    /// <summary>
    /// Checks if a child row references the parent row through the foreign key.
    /// </summary>
    private static bool RowReferencesParent(WitSqlRow childRow, IReadOnlyList<string> foreignKeyColumns,
        WitSqlValue[] keys)
    {
        for (int i = 0; i < foreignKeyColumns.Count; i++)
        {
            var childValue = childRow[foreignKeyColumns[i]];

            // NULL values don't match
            if (childValue.IsNull || keys[i].IsNull || !childValue.Equals(keys[i]))
                return false;
        }

        return true;
    }

    /// <summary>
    /// The values SET DEFAULT writes into a foreign key. They have to refer to a row that is there
    /// when the statement is done; in 15.1.0 and before nobody asked.
    /// </summary>
    /// <param name="childTable">The table of the row that is rewritten.</param>
    /// <param name="foreignKey">The foreign key that is followed.</param>
    /// <param name="row">The row that is rewritten.</param>
    /// <param name="oldValues">The key that goes, which is still there to be found.</param>
    /// <param name="newValues">The key that comes in its place and cannot be found yet, or null.</param>
    private WitSqlValue[] GetForeignKeyDefaults(DefinitionTable childTable, DefinitionForeignKey foreignKey,
        WitSqlRow row, WitSqlValue[] oldValues, WitSqlValue[]? newValues)
    {
        var evaluator = new ExpressionEvaluator(m_context);

        var values = foreignKey.Columns
            .Select(name => childTable.GetColumn(name)?.ResolveDefault() is { } expression
                ? evaluator.Evaluate(expression, row)
                : WitSqlValue.Null)
            .ToArray();

        if (values.Any(value => value.IsNull) || newValues != null && !ReferencedValuesChanged(values, newValues))
            return values;

        if (!ReferencedValuesChanged(values, oldValues))
        {
            throw new InvalidOperationException(
                $"FOREIGN KEY constraint failed: {childTable.Name} -> {foreignKey.ForeignTable} (the default, "
                + $"{string.Join(", ", values.Select(value => value.AsString()))}, is the key that goes)");
        }

        ValidateForeignKeyReference(foreignKey, SetColumns(row, foreignKey.Columns, values), childTable.Name);

        return values;
    }

    /// <summary>
    /// Copies a row with the named columns replaced by the given values, positionally.
    /// </summary>
    private static WitSqlRow SetColumns(WitSqlRow row, IReadOnlyList<string> columns, WitSqlValue[] values)
    {
        var names = row.ColumnNames.ToArray();
        var updated = row.Values.ToArray();

        for (int i = 0; i < columns.Count; i++)
        {
            var index = Array.FindIndex(names, name => name.Equals(columns[i], StringComparison.OrdinalIgnoreCase));
            if (index >= 0)
                updated[index] = values[i];
        }

        return new WitSqlRow(updated, names);
    }

    #endregion
}
