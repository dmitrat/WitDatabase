using OutWit.Database.Sql;
using OutWit.Database.Values;

namespace OutWit.Database.Iterators;

/// <summary>
/// Puts the rows of the two sides of a join into one.
/// </summary>
/// <remarks>
/// <para>
/// <b>The first values of a row are those of its schema, in the schema's order</b>, and the same values
/// under their qualified names come after them, so that both <c>Id</c> and <c>a.Id</c> are found.
/// Whoever reads a row by position counts on the first half of that.
/// </para>
/// <para>
/// In 15.1.0 and before the two names of a value stood side by side, and <c>SELECT *</c>, which reads
/// by position, took the wrong ones: over a join of (2, 20) and (2, 7) it answered 1, 2, 20, 20.
/// </para>
/// </remarks>
internal sealed class JoinRowBuilder
{
    #region Fields

    private readonly IReadOnlyList<WitSqlColumnInfo> m_left;
    private readonly IReadOnlyList<WitSqlColumnInfo> m_right;
    private readonly string?[] m_qualified;
    private readonly string[] m_names;

    #endregion

    #region Constructors

    /// <summary>
    /// Creates a builder for rows of two sides.
    /// </summary>
    /// <param name="left">The columns of the left side.</param>
    /// <param name="right">The columns of the right side.</param>
    public JoinRowBuilder(IReadOnlyList<WitSqlColumnInfo> left, IReadOnlyList<WitSqlColumnInfo> right)
    {
        m_left = left;
        m_right = right;

        var columns = left.Concat(right).ToArray();

        m_qualified = columns
            .Select(column => column.TableName != null ? $"{column.TableName}.{column.Name}" : null)
            .ToArray();

        m_names = columns
            .Select(column => column.Name)
            .Concat(m_qualified.OfType<string>())
            .ToArray();
    }

    #endregion

    #region Functions

    /// <summary>
    /// The row of the join.
    /// </summary>
    /// <param name="left">The row of the left side, or null where it has no partner.</param>
    /// <param name="right">The row of the right side, or null where it has no partner.</param>
    /// <returns>The values of both, with NULL in every column of a side that is missing.</returns>
    public WitSqlRow Combine(WitSqlRow? left, WitSqlRow? right)
    {
        var values = new WitSqlValue[m_names.Length];
        var second = m_qualified.Length;

        Add(m_left, left, 0, values, ref second);
        Add(m_right, right, m_left.Count, values, ref second);

        return new WitSqlRow(values, m_names);
    }

    private void Add(
        IReadOnlyList<WitSqlColumnInfo> columns,
        WitSqlRow? row,
        int start,
        WitSqlValue[] values,
        ref int second)
    {
        for (int i = 0; i < columns.Count; i++)
        {
            var qualified = m_qualified[start + i];
            var value = row is { } present ? ValueOf(present, i, columns[i].Name, qualified) : WitSqlValue.Null;

            values[start + i] = value;

            if (qualified != null)
                values[second++] = value;
        }
    }

    private static WitSqlValue ValueOf(WitSqlRow row, int position, string name, string? qualified)
    {
        // By position where the row is laid out as its schema is. Of two columns of one name, which a
        // subquery may have, a search finds the first one twice.
        if (position < row.ColumnNames.Count)
        {
            var found = row.ColumnNames[position];

            if (found.Equals(name, StringComparison.OrdinalIgnoreCase)
                || found.Equals(qualified, StringComparison.OrdinalIgnoreCase))
            {
                return row[position];
            }
        }

        if (qualified != null && row.TryGetValue(qualified, out var value))
            return value;

        return row.TryGetValue(name, out value) ? value : WitSqlValue.Null;
    }

    #endregion
}
