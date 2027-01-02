using OutWit.Database.Definitions;
using OutWit.Database.Expressions;
using OutWit.Database.Sql;
using OutWit.Database.Types;
using OutWit.Database.Values;

namespace OutWit.Database.Statements;

/// <summary>
/// Building a new row, the same way for every statement that inserts one: <c>INSERT … VALUES</c>,
/// <c>INSERT … SELECT</c> and <c>MERGE … WHEN NOT MATCHED</c>.
/// </summary>
/// <remarks>
/// In 15.1.0 and before each of the three had a copy of its own, and only the first was complete: the
/// second wrote NULL into a NOT NULL column, neither the second nor the third moved the key counter
/// behind a key that was given, and the third left a ROWVERSION empty.
/// </remarks>
public sealed partial class StatementExecutor
{
    #region New Rows

    /// <summary>
    /// Builds the row that a statement inserts: the values given, defaults for the rest, a number for
    /// a key that generates one, and the stored computed columns.
    /// </summary>
    /// <param name="table">The table definition.</param>
    /// <param name="columnNames">The columns the statement names, or null when it names none.</param>
    /// <param name="given">The values, in the order of those names or else of the table's columns.</param>
    /// <param name="evaluator">Evaluates defaults and computed columns.</param>
    /// <returns>
    /// The row, its row ID where the key gives one, and the key columns whose value was generated: a
    /// number nobody has had before needs no search for an equal one.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown when a value is given for a column that makes its own, or none is there for one that is
    /// NOT NULL.
    /// </exception>
    private (WitSqlRow Row, long RowId, HashSet<string> GeneratedKeys) BuildNewRow(
        DefinitionTable table,
        IReadOnlyList<string>? columnNames,
        IReadOnlyList<WitSqlValue> given,
        ExpressionEvaluator evaluator)
    {
        var values = BuildDefaultValues(table, evaluator);

        if (columnNames is { Count: > 0 })
            AssignByName(table, columnNames, given, values);
        else
            AssignInOrder(table, given, values);

        var generatedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var rowId = NumberKeys(table, values, generatedKeys);

        var names = table.Columns.Select(column => column.Name).ToArray();
        RecalculateStoredComputedColumns(table, values, names, evaluator);

        for (int i = 0; i < table.Columns.Count; i++)
        {
            if (!table.Columns[i].Nullable && values[i].IsNull)
            {
                throw new InvalidOperationException(
                    $"NOT NULL constraint failed: {table.Name}.{table.Columns[i].Name}");
            }
        }

        return (new WitSqlRow(values, names), rowId, generatedKeys);
    }

    private WitSqlValue[] BuildDefaultValues(DefinitionTable table, ExpressionEvaluator evaluator)
    {
        var noRow = new WitSqlRow([], []);
        var values = new WitSqlValue[table.Columns.Count];

        for (int i = 0; i < table.Columns.Count; i++)
        {
            var column = table.Columns[i];

            if (column.IsComputed || column.IsAutoIncrement)
                values[i] = WitSqlValue.Null;
            else if (column.Type == WitDataType.RowVersion)
                values[i] = WitSqlValue.FromRowVersion(m_context.Database.GetNextRowVersion(table.Name));
            else if (column.ResolveDefault() is { } defaultExpression)
                values[i] = evaluator.Evaluate(defaultExpression, noRow);
            else
                values[i] = WitSqlValue.Null;
        }

        return values;
    }

    private static void AssignByName(
        DefinitionTable table,
        IReadOnlyList<string> columnNames,
        IReadOnlyList<WitSqlValue> given,
        WitSqlValue[] values)
    {
        for (int i = 0; i < columnNames.Count && i < given.Count; i++)
        {
            var index = table.GetOrdinal(columnNames[i]);
            if (index < 0)
                continue;

            var column = table.Columns[index];

            if (column.IsComputed)
                throw new InvalidOperationException($"Cannot INSERT into computed column '{column.Name}'");

            if (column.Type == WitDataType.RowVersion)
                throw new InvalidOperationException($"Cannot INSERT into ROWVERSION column '{column.Name}'");

            values[index] = given[i];
        }
    }

    private static void AssignInOrder(DefinitionTable table, IReadOnlyList<WitSqlValue> given, WitSqlValue[] values)
    {
        var next = 0;

        for (int i = 0; i < table.Columns.Count && next < given.Count; i++)
        {
            // These two make their values themselves, so the list does not speak of them
            if (table.Columns[i].IsComputed || table.Columns[i].Type == WitDataType.RowVersion)
                continue;

            values[i] = given[next++];
        }
    }

    /// <summary>
    /// Gives a key that generates its value the next number, or moves the counter behind the one given.
    /// </summary>
    /// <remarks>
    /// A NULL is no value and is answered with the next number, as SQLite and MySQL answer it. In 15.1.0
    /// and before the row got the number as its place in the table and NULL as its key, so that no
    /// condition on the key could find it.
    /// </remarks>
    private long NumberKeys(DefinitionTable table, WitSqlValue[] values, HashSet<string> generatedKeys)
    {
        long rowId = 0;

        for (int i = 0; i < table.Columns.Count; i++)
        {
            var column = table.Columns[i];
            if (!column.IsAutoIncrement)
                continue;

            if (values[i].IsNull)
            {
                rowId = m_context.Database.GetNextAutoIncrement(table.Name);
                values[i] = WitSqlValue.FromInt(rowId);
                generatedKeys.Add(column.Name);
                continue;
            }

            rowId = values[i].AsInt64();
            m_context.Database.EnsureAutoIncrementAtLeast(table.Name, rowId);
        }

        return rowId;
    }

    #endregion
}
