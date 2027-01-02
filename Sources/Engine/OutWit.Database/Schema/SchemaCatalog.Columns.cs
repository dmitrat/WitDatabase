using OutWit.Common.Utils;
using OutWit.Database.Definitions;
using OutWit.Database.Types;
using OutWit.Database.Parser.Analysis;
using OutWit.Database.Parser.Expressions;

namespace OutWit.Database.Schema;

/// <summary>
/// Columns management part of SchemaCatalog.
/// </summary>
public sealed partial class SchemaCatalog
{
    #region Columns

    /// <summary>
    /// Adds a column to an existing table.
    /// </summary>
    public void AddColumn(string tableName, DefinitionColumn column)
    {
        m_lock.EnterWriteLock();
        try
        {
            if (!m_tables.TryGetValue(tableName, out var table))
                throw new InvalidOperationException($"Table '{tableName}' not found");

            // Migrations are replayed routinely - a partially applied migration, a script run twice.
            // Without this the same column is appended again and every row is widened a second time,
            // leaving a catalog that holds one name twice and a table nothing can address.
            if (table.Columns.Any(c => string.Equals(c.Name, column.Name, StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException(
                    $"Column '{column.Name}' already exists on table '{tableName}'");
            }

            List<DefinitionColumn> newColumns = table.Columns.ToList();
            var newColumn = column.With(x => x.Ordinal, newColumns.Count);
            newColumns.Add(newColumn);

            m_tables[tableName] = table.With(x => x.Columns, newColumns);
            SaveSchema();
        }
        finally
        {
            m_lock.ExitWriteLock();
        }
    }

    /// <summary>
    /// Drops a column from an existing table.
    /// </summary>
    public void DropColumn(string tableName, string columnName)
    {
        m_lock.EnterWriteLock();
        try
        {
            if (!m_tables.TryGetValue(tableName, out var table))
                throw new InvalidOperationException($"Table '{tableName}' not found");

            if (ReasonColumnStays(table, columnName) is { } reason)
            {
                throw new InvalidOperationException(
                    $"Cannot drop column '{columnName}' from table '{tableName}': {reason}");
            }

            var newColumns = new List<DefinitionColumn>();
            int ordinal = 0;
            foreach (var column in table.Columns)
            {
                if (column.Name.Equals(columnName, StringComparison.OrdinalIgnoreCase))
                    continue;

                var kept = column.With(x => x.Ordinal, ordinal++);

                // A condition of another column that reads the dropped one is a condition of the table
                if (Mentions(column.ResolveCheck(), columnName))
                    kept = kept.With(x => x.Check, null).With(x => x.CheckExpression, null);

                newColumns.Add(kept);
            }

            // Foreign keys built on the dropped column go with it. Leaving them behind is what made
            // the table un-insertable: validation walked a key whose column had gone.
            var newForeignKeys = table.ForeignKeys?
                .Where(fk => !fk.Columns.Any(c => c.Equals(columnName, StringComparison.OrdinalIgnoreCase)))
                .ToList();

            var newNamedConstraints = table.NamedConstraints?
                .Where(constraint => !ReferencesColumn(constraint, columnName))
                .ToList();

            // So do the unique constraints and the conditions of the table. In 15.1.0 and before they
            // stayed, and the table took no more rows.
            var newUniqueConstraints = table.UniqueConstraints?
                .Where(unique => !unique.Any(c => c.Equals(columnName, StringComparison.OrdinalIgnoreCase)))
                .ToList();

            var newTable = table
                .With(x => x.Columns, newColumns)
                .With(x => x.ForeignKeys, newForeignKeys)
                .With(x => x.NamedConstraints, newNamedConstraints)
                .With(x => x.UniqueConstraints, newUniqueConstraints);

            if (table.ResolveChecks().Any(check => Mentions(check, columnName)))
            {
                var newChecks = table.ResolveChecks().Where(check => !Mentions(check, columnName)).ToList();

                newTable = newTable
                    .With(x => x.Checks, newChecks)
                    .With(x => x.CheckExpressions, null);
            }

            m_tables[tableName] = newTable;

            SaveSchema();
        }
        finally
        {
            m_lock.ExitWriteLock();
        }
    }

    /// <summary>
    /// Why a column cannot be dropped, or null when it can.
    /// </summary>
    /// <remarks>
    /// Dropping a column the primary key is built from was accepted once, leaving the key naming a
    /// column that no longer existed, and the next INSERT died with "Column 'Id' not found" - a table
    /// nothing could write to. Refusing is what SQLite does and is the only outcome that cannot corrupt
    /// the schema: silently rewriting a table's identity is not something a DROP COLUMN should decide.
    /// Nor should it take a column away from a computed one, or from another table's foreign key.
    /// </remarks>
    private string? ReasonColumnStays(DefinitionTable table, string columnName)
    {
        if (table.PrimaryKey?.Any(c => c.Equals(columnName, StringComparison.OrdinalIgnoreCase)) == true)
            return "it is part of the primary key";

        foreach (var column in table.Columns)
        {
            if (!column.Name.Equals(columnName, StringComparison.OrdinalIgnoreCase)
                && Mentions(column.ResolveComputed(), columnName))
            {
                return $"the computed column '{column.Name}' is made of it";
            }
        }

        foreach (var child in m_tables.Values)
        {
            var keys = (child.ForeignKeys ?? [])
                .Concat(child.Columns.Where(column => column.ForeignKey is not null).Select(column => column.ForeignKey!))
                .Concat((child.NamedConstraints ?? [])
                    .Where(constraint => constraint.ForeignKey is not null)
                    .Select(constraint => constraint.ForeignKey!));

            foreach (var key in keys)
            {
                if (!key.ForeignTable.Equals(table.Name, StringComparison.OrdinalIgnoreCase)
                    || key.ForeignColumns?.Any(c => c.Equals(columnName, StringComparison.OrdinalIgnoreCase)) != true)
                {
                    continue;
                }

                // A key of this table that goes with the column holds nothing back
                if (ReferenceEquals(child, table)
                    && key.Columns.Any(c => c.Equals(columnName, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                return $"a foreign key of table '{child.Name}' refers to it";
            }
        }

        return null;
    }

    /// <summary>
    /// Refuses to drop a column that something else is built on, before anything is changed for it.
    /// </summary>
    /// <param name="tableName">The table of the column.</param>
    /// <param name="columnName">The column.</param>
    /// <exception cref="InvalidOperationException">Thrown when the column has to stay.</exception>
    public void CheckColumnCanBeDropped(string tableName, string columnName)
    {
        m_lock.EnterReadLock();
        try
        {
            if (m_tables.TryGetValue(tableName, out var table) && ReasonColumnStays(table, columnName) is { } reason)
            {
                throw new InvalidOperationException(
                    $"Cannot drop column '{columnName}' from table '{table.Name}': {reason}");
            }
        }
        finally
        {
            m_lock.ExitReadLock();
        }
    }

    private static bool Mentions(WitSqlExpression? expression, string columnName)
    {
        return WitSqlColumnReferences.Collect(expression).Contains(columnName);
    }

    /// <summary>
    /// Whether a named constraint is built on the given column, and so cannot outlive it.
    /// </summary>
    private static bool ReferencesColumn(DefinitionNamedConstraint constraint, string columnName)
    {
        if (constraint.Columns?.Any(c => c.Equals(columnName, StringComparison.OrdinalIgnoreCase)) == true)
            return true;

        if (Mentions(constraint.ResolveCheck(), columnName))
            return true;

        return constraint.ForeignKey?.Columns
            .Any(c => c.Equals(columnName, StringComparison.OrdinalIgnoreCase)) == true;
    }

    /// <summary>
    /// Changes a column's data type.
    /// </summary>
    public void AlterColumnType(string tableName, string columnName, WitDataType newType, int? maxLength = null, int? precision = null, int? scale = null)
    {
        m_lock.EnterWriteLock();
        try
        {
            if (!m_tables.TryGetValue(tableName, out var table))
                throw new InvalidOperationException($"Table '{tableName}' not found");

            var newColumns = table.Columns
                .Select(column => column.Name.Equals(columnName, StringComparison.OrdinalIgnoreCase)
                    ? column.With(x => x.Type, newType)
                        .With(x => x.MaxLength, maxLength ?? column.MaxLength)
                        .With(x => x.Precision, precision ?? column.Precision)
                        .With(x => x.Scale, scale ?? column.Scale)
                    : column)
                .ToList();

            m_tables[tableName] = table.With(x => x.Columns, newColumns);
            SaveSchema();
        }
        finally
        {
            m_lock.ExitWriteLock();
        }
    }

    /// <summary>
    /// Sets or clears a column's default value.
    /// </summary>
    /// <remarks>
    /// Sets both halves. From 9.0.0 the tree in <c>DefinitionColumn.Default</c> is what the engine
    /// evaluates and <c>DefaultValue</c> only describes it, so writing the text alone leaves the
    /// old tree in force: measured 2026-07-31, <c>SET DEFAULT 5</c> and <c>DROP DEFAULT</c> both
    /// reported success, changed the catalog, and <b>changed nothing about what was inserted</b>.
    /// </remarks>
    public void SetColumnDefault(string tableName, string columnName, WitSqlExpression? defaultExpression)
    {
        m_lock.EnterWriteLock();
        try
        {
            if (!m_tables.TryGetValue(tableName, out var table))
                throw new InvalidOperationException($"Table '{tableName}' not found");

            var newColumns = table.Columns
                .Select(column => column.Name.Equals(columnName, StringComparison.OrdinalIgnoreCase)
                    ? column.With(x => x.Default, defaultExpression)
                        // The legacy text is cleared too: a column written before 9.0.0 carries one,
                        // and leaving it would let the fallback resurrect a default that was dropped.
                        .With(x => x.DefaultValue, (string?)null)
                    : column)
                .ToList();

            m_tables[tableName] = table.With(x => x.Columns, newColumns);
            SaveSchema();
        }
        finally
        {
            m_lock.ExitWriteLock();
        }
    }

    /// <summary>
    /// Sets or clears a column's NOT NULL constraint.
    /// </summary>
    public void SetColumnNotNull(string tableName, string columnName, bool notNull)
    {
        m_lock.EnterWriteLock();
        try
        {
            if (!m_tables.TryGetValue(tableName, out var table))
                throw new InvalidOperationException($"Table '{tableName}' not found");

            var newColumns = table.Columns
                .Select(column => column.Name.Equals(columnName, StringComparison.OrdinalIgnoreCase)
                    ? column.With(x => x.Nullable, !notNull)
                    : column)
                .ToList();

            m_tables[tableName] = table.With(x => x.Columns, newColumns);
            SaveSchema();
        }
        finally
        {
            m_lock.ExitWriteLock();
        }
    }

    /// <summary>
    /// Sets or clears a column's collation.
    /// </summary>
    public void SetColumnCollation(string tableName, string columnName, string? collation)
    {
        m_lock.EnterWriteLock();
        try
        {
            if (!m_tables.TryGetValue(tableName, out var table))
                throw new InvalidOperationException($"Table '{tableName}' not found");

            var newColumns = table.Columns
                .Select(column => column.Name.Equals(columnName, StringComparison.OrdinalIgnoreCase)
                    ? column.With(x => x.Collation, collation)
                    : column)
                .ToList();

            m_tables[tableName] = table.With(x => x.Columns, newColumns);
            SaveSchema();
        }
        finally
        {
            m_lock.ExitWriteLock();
        }
    }

    /// <summary>
    /// Adds a named constraint to an existing table.
    /// </summary>
    public void AddConstraint(string tableName, DefinitionNamedConstraint constraint)
    {
        m_lock.EnterWriteLock();
        try
        {
            if (!m_tables.TryGetValue(tableName, out var table))
                throw new InvalidOperationException($"Table '{tableName}' not found");

            var constraints = table.NamedConstraints?.ToList() ?? [];
            constraints.Add(constraint);

            m_tables[tableName] = table.With(x => x.NamedConstraints, constraints);
            SaveSchema();
        }
        finally
        {
            m_lock.ExitWriteLock();
        }
    }

    /// <summary>
    /// Takes the dropped constraint's enforcement out of the table as well as its name.
    /// </summary>
    /// <remarks>
    /// A constraint declared inline in <c>CREATE TABLE</c> is recorded twice: once by name, and once in
    /// the structure that enforces it - <c>CheckExpressions</c>, <c>UniqueConstraints</c> or
    /// <c>ForeignKeys</c>. Those structures are what <c>INFORMATION_SCHEMA</c>, cascade handling and
    /// validation all read, so a named constraint cannot simply be kept out of them. Dropping therefore
    /// has to remove both halves, or the constraint keeps being enforced under no name at all - which is
    /// what it did until 2026-07-31: <c>DROP CONSTRAINT</c> was accepted and changed nothing.
    ///
    /// <b>Exactly one match is removed.</b> An identical constraint declared anonymously alongside a
    /// named one is a different constraint, and dropping the named one must not take it with it.
    /// </remarks>
    /// <summary>Index of the first match, or -1. Exactly one match is ever removed.</summary>
    private static int IndexOfFirst<T>(IReadOnlyList<T> items, Func<T, bool> predicate)
    {
        for (var i = 0; i < items.Count; i++)
        {
            if (predicate(items[i]))
                return i;
        }

        return -1;
    }

    private static DefinitionTable RemoveEnforcementFor(DefinitionNamedConstraint dropped, DefinitionTable table)
    {
        switch (dropped.Type)
        {
            // Matched on the condition itself, not on its rendered text. From 9.0.0 the tree is
            // what enforces the constraint and the text is only a description, so matching text
            // would drop the description and leave the enforcement - a DROP CONSTRAINT that
            // reports success and changes nothing, which is exactly what this method was written
            // to stop. A rendering is also allowed to be absent now, and two different conditions
            // can render to the same absence.
            case ConstraintType.Check when dropped.ResolveCheck() is { } condition && table.Checks != null:
            {
                var index = IndexOfFirst(table.Checks, existing => existing.Is(condition));

                if (index < 0)
                    return table;

                var trees = table.Checks.Where((_, i) => i != index).ToList();
                var texts = table.CheckExpressions?.Where((_, i) => i != index).ToList();

                return table
                    .With(x => x.Checks, trees.Count > 0 ? trees : null)
                    .With(x => x.CheckExpressions, texts is { Count: > 0 } ? texts : null);
            }

            // A table written before 9.0.0 has no trees, only text. Same rule, older data.
            case ConstraintType.Check when dropped.CheckExpression != null && table.CheckExpressions != null:
            {
                var remaining = RemoveFirst(table.CheckExpressions,
                    e => string.Equals(e, dropped.CheckExpression, StringComparison.Ordinal));

                return table.With(x => x.CheckExpressions, remaining.Count > 0 ? remaining : null);
            }

            case ConstraintType.Unique when dropped.Columns != null:
            {
                var remaining = RemoveFirst(table.UniqueConstraints ?? [], u => SameColumns(u, dropped.Columns));

                var updated = table.With(x => x.UniqueConstraints, remaining.Count > 0 ? remaining : null);

                // A single-column UNIQUE also marks the column itself, and validation reads that mark, so
                // leaving it behind would keep refusing duplicates after the constraint was dropped.
                // Cleared only when no other UNIQUE of the CREATE TABLE covers the column, named or not,
                // written at the column or after them. One that ADD CONSTRAINT brought has an index and
                // a check of its own and needs no mark: counting it kept the mark when it went as well.
                if (dropped.Columns.Count == 1 && !remaining.Any(u => SameColumns(u, dropped.Columns)))
                {
                    foreach (var col in updated.Columns.Where(c =>
                                 c.Name.Equals(dropped.Columns[0], StringComparison.OrdinalIgnoreCase)))
                    {
                        col.IsUnique = false;
                    }
                }

                return updated;
            }

            case ConstraintType.ForeignKey when dropped.ForeignKey is { } foreignKey && table.ForeignKeys != null:
            {
                // The one that was dropped and not another of the same columns: a column may refer to
                // two tables.
                var remaining = RemoveFirst(table.ForeignKeys, fk =>
                    SameColumns(fk.Columns, foreignKey.Columns)
                    && string.Equals(fk.ForeignTable, foreignKey.ForeignTable, StringComparison.OrdinalIgnoreCase)
                    && SameColumns(fk.ForeignColumns ?? [], foreignKey.ForeignColumns ?? [])
                    && fk.OnDelete == foreignKey.OnDelete && fk.OnUpdate == foreignKey.OnUpdate);

                return table.With(x => x.ForeignKeys, remaining.Count > 0 ? remaining : null);
            }

            default:
                return table;
        }
    }

    private static List<T> RemoveFirst<T>(IReadOnlyList<T> source, Func<T, bool> match)
    {
        var remaining = source.ToList();
        var index = remaining.FindIndex(x => match(x));

        if (index >= 0)
            remaining.RemoveAt(index);

        return remaining;
    }

    private static bool SameColumns(IReadOnlyList<string>? left, IReadOnlyList<string>? right) =>
        left != null && right != null
        && left.Count == right.Count
        && left.Zip(right, (a, b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase)).All(x => x);

    /// <summary>
    /// Drops a named constraint from an existing table.
    /// </summary>
    /// <param name="tableName">The table.</param>
    /// <param name="constraintName">The constraint's name.</param>
    /// <param name="isOwnIndexOnly">
    /// True for a UNIQUE that ADD CONSTRAINT brought. It is nowhere but under its name and in its own
    /// index, so what the table says of the same columns belongs to another constraint and stays.
    /// </param>
    public void DropConstraint(string tableName, string constraintName, bool isOwnIndexOnly = false)
    {
        m_lock.EnterWriteLock();
        try
        {
            if (!m_tables.TryGetValue(tableName, out var table))
                throw new InvalidOperationException($"Table '{tableName}' not found");

            if (table.NamedConstraints == null)
                throw new InvalidOperationException($"Constraint '{constraintName}' not found on table '{tableName}'");

            var constraints = table.NamedConstraints
                .Where(c => !c.Name.Equals(constraintName, StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (constraints.Count == table.NamedConstraints.Count)
                throw new InvalidOperationException($"Constraint '{constraintName}' not found on table '{tableName}'");

            var dropped = table.NamedConstraints
                .First(c => c.Name.Equals(constraintName, StringComparison.OrdinalIgnoreCase));

            var updated = table.With(x => x.NamedConstraints, constraints.Count > 0 ? constraints : null);

            m_tables[tableName] = isOwnIndexOnly ? updated : RemoveEnforcementFor(dropped, updated);
            SaveSchema();
        }
        finally
        {
            m_lock.ExitWriteLock();
        }
    }

    #endregion
}
