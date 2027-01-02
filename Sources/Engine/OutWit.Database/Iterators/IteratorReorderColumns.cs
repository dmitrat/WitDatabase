using OutWit.Database.Interfaces;
using OutWit.Database.Sql;
using OutWit.Database.Values;

namespace OutWit.Database.Iterators;

/// <summary>
/// Gives the columns of a joined row in the order the query names its tables.
/// </summary>
/// <remarks>
/// The tables of a FROM list are joined in the order that costs least, and the columns of <c>SELECT *</c>
/// stand in the order they are written in.
/// </remarks>
internal sealed class IteratorReorderColumns : IteratorBase
{
    #region Fields

    private readonly IResultIterator m_source;
    private readonly int[] m_positions;
    private WitSqlRow m_current;

    #endregion

    #region Constructors

    /// <param name="source">The joined rows.</param>
    /// <param name="positions">For each column given back, its position in the source.</param>
    public IteratorReorderColumns(IResultIterator source, int[] positions)
    {
        m_source = source;
        m_positions = positions;
        Schema = positions.Select(position => source.Schema[position]).ToArray();
    }

    #endregion

    #region IResultIterator

    /// <inheritdoc/>
    public override void Open()
    {
        base.Open();
        m_source.Open();
    }

    /// <inheritdoc/>
    public override bool MoveNext()
    {
        if (!m_source.MoveNext())
            return false;

        var row = m_source.Current;
        var names = row.ColumnNames.ToArray();
        var values = row.Values.ToArray();

        for (int i = 0; i < m_positions.Length; i++)
        {
            names[i] = row.ColumnNames[m_positions[i]];
            values[i] = row[m_positions[i]];
        }

        m_current = new WitSqlRow(values, names);
        return true;
    }

    /// <inheritdoc/>
    public override void Reset()
    {
        base.Reset();
        m_source.Reset();
        m_current = default;
    }

    /// <inheritdoc/>
    public override void Dispose()
    {
        m_source.Dispose();
    }

    #endregion

    #region Properties

    /// <inheritdoc/>
    public override IReadOnlyList<WitSqlColumnInfo> Schema { get; }

    /// <inheritdoc/>
    public override WitSqlRow Current => m_current;

    /// <inheritdoc/>
    public override long EstimatedRowCount => m_source.EstimatedRowCount;

    #endregion
}
