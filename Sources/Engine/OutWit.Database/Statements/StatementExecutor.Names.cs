using OutWit.Database.Definitions;
using OutWit.Database.Parser.Schema.Clauses;
using OutWit.Database.Types;

namespace OutWit.Database.Statements;

/// <summary>
/// Refusing a statement that names a column the table does not have, or gives more or fewer values
/// than it names columns.
/// </summary>
/// <remarks>
/// In 15.1.0 and before such a name was passed over: <c>UPDATE T SET Nmae = 'x'</c> changed nothing and
/// reported the rows it had changed, and a value without a column was dropped. Asked before the first
/// row, so that a mistake is told whether or not there is one.
/// </remarks>
public sealed partial class StatementExecutor
{
    #region Names

    private static DefinitionColumn RequireColumn(DefinitionTable table, string columnName)
    {
        return table.GetColumn(columnName)
            ?? throw new InvalidOperationException($"Column '{columnName}' not found in table '{table.Name}'");
    }

    /// <summary>
    /// Checks the column list of an INSERT, of a statement or of a MERGE.
    /// </summary>
    /// <param name="table">The table that is written.</param>
    /// <param name="columnNames">The columns the statement names, or null when it names none.</param>
    /// <exception cref="InvalidOperationException">
    /// Thrown when a column is not there, is named twice, or makes its value itself.
    /// </exception>
    private static void CheckInsertColumns(DefinitionTable table, IReadOnlyList<string>? columnNames)
    {
        var named = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var columnName in columnNames ?? [])
        {
            var column = RequireColumn(table, columnName);

            if (column.IsComputed)
                throw new InvalidOperationException($"Cannot INSERT into computed column '{column.Name}'");

            if (column.Type == WitDataType.RowVersion)
                throw new InvalidOperationException($"Cannot INSERT into ROWVERSION column '{column.Name}'");

            if (!named.Add(columnName))
                throw new InvalidOperationException($"Column '{column.Name}' is named twice in an INSERT into '{table.Name}'");
        }
    }

    /// <summary>
    /// Checks how many values an INSERT gives.
    /// </summary>
    /// <param name="table">The table that is written.</param>
    /// <param name="columnNames">The columns the statement names, or null when it names none.</param>
    /// <param name="count">The number of values.</param>
    /// <remarks>
    /// Without a column list the values may end early, and the columns after them get their defaults, as
    /// in PostgreSQL. That is also what <c>DEFAULT VALUES</c> is: a row that gives none.
    /// </remarks>
    /// <exception cref="InvalidOperationException">Thrown when a value has no column, or a named column no value.</exception>
    private static void CheckInsertCount(DefinitionTable table, IReadOnlyList<string>? columnNames, int count)
    {
        if (columnNames is { Count: > 0 })
        {
            if (count != columnNames.Count)
            {
                throw new InvalidOperationException(
                    $"INSERT into '{table.Name}' names {columnNames.Count} column(s) and gives {count} value(s)");
            }

            return;
        }

        var columns = table.Columns.Count(column => !column.IsComputed && column.Type != WitDataType.RowVersion);

        if (count > columns)
        {
            throw new InvalidOperationException(
                $"INSERT into '{table.Name}' gives {count} value(s), and the table takes {columns}");
        }
    }

    /// <summary>
    /// Checks the SET list of an UPDATE, of a DO UPDATE or of a MERGE.
    /// </summary>
    /// <param name="table">The table that is written.</param>
    /// <param name="setClauses">The assignments, or null when the statement has none.</param>
    /// <exception cref="InvalidOperationException">
    /// Thrown when a column is not there or makes its value itself.
    /// </exception>
    private static void CheckAssignments(DefinitionTable table, IReadOnlyList<ClauseSet>? setClauses)
    {
        foreach (var setClause in setClauses ?? [])
        {
            var column = RequireColumn(table, setClause.ColumnName);

            if (column.IsComputed)
                throw new InvalidOperationException($"Cannot UPDATE computed column '{setClause.ColumnName}'");

            if (column.Type == WitDataType.RowVersion)
                throw new InvalidOperationException($"Cannot UPDATE ROWVERSION column '{setClause.ColumnName}'");
        }
    }

    /// <summary>
    /// Checks the columns of a table that is being created: each has a name of its own, and the
    /// constraints name columns that are there.
    /// </summary>
    /// <param name="table">The definition of the new table.</param>
    /// <exception cref="InvalidOperationException">Thrown when one of these does not hold.</exception>
    private static void CheckNewTable(DefinitionTable table)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var column in table.Columns)
        {
            if (!names.Add(column.Name))
                throw new InvalidOperationException($"Column '{column.Name}' is named twice in table '{table.Name}'");
        }

        var constrained = (table.PrimaryKey ?? [])
            .Concat((table.UniqueConstraints ?? []).SelectMany(columns => columns))
            .Concat((table.ForeignKeys ?? []).SelectMany(key => key.Columns));

        foreach (var columnName in constrained)
            RequireColumn(table, columnName);
    }

    #endregion
}
