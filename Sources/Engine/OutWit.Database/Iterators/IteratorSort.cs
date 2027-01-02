using OutWit.Database.Context;
using OutWit.Database.Expressions;
using OutWit.Database.Interfaces;
using OutWit.Database.Parser.Schema.Clauses;
using OutWit.Database.Parser.Schema.Types;
using OutWit.Database.Sql;
using OutWit.Database.Values;

namespace OutWit.Database.Iterators;

/// <summary>
/// Iterator that sorts all rows from a source iterator by ORDER BY clause.
/// This is a blocking operator - it must read all rows before returning any.
/// </summary>
public sealed class IteratorSort : IteratorBase
{
    #region Fields

    private readonly IResultIterator m_source;
    private readonly IReadOnlyList<ClauseOrderByItem> m_orderBy;
    private readonly ExpressionEvaluator m_evaluator;
    private List<WitSqlRow>? m_sortedRows;
    private int m_position;

    #endregion

    #region Constructors

    /// <summary>
    /// Creates a new sort iterator.
    /// </summary>
    /// <param name="source">The source iterator to sort.</param>
    /// <param name="orderBy">The ORDER BY clause defining sort order.</param>
    /// <param name="context">The execution context.</param>
    public IteratorSort(IResultIterator source, IReadOnlyList<ClauseOrderByItem> orderBy, ContextExecution context)
    {
        m_source = source;
        m_orderBy = orderBy;
        m_evaluator = new ExpressionEvaluator(context);
        m_position = -1;
    }

    #endregion

    #region Functions

    private int CompareKeys(WitSqlValue[] a, WitSqlValue[] b)
    {
        for (var i = 0; i < m_orderBy.Count; i++)
        {
            var order = m_orderBy[i];
            var valA = a[i];
            var valB = b[i];

            // NULLS FIRST/LAST is independent of ASC/DESC, so it is resolved before the direction is
            // applied and is never flipped by it.
            if (order.NullsOrder != NullsOrderType.Default && (valA.IsNull || valB.IsNull))
            {
                if (valA.IsNull && valB.IsNull)
                    continue;

                var nullsFirst = order.NullsOrder == NullsOrderType.First;
                return valA.IsNull == nullsFirst ? -1 : 1;
            }

            var cmp = valA.CompareTo(valB);
            if (cmp != 0)
                return order.Descending ? -cmp : cmp;
        }
        return 0;
    }

    /// <summary>
    /// What a row is sorted by, each expression evaluated once.
    /// </summary>
    /// <remarks>
    /// An expression may be a subquery, or give something else every time it is asked, such as
    /// <c>RANDOM()</c>. Evaluating here also refuses a column that is not there when there is one row, or
    /// none to compare it with.
    /// </remarks>
    private WitSqlValue[] KeysOf(WitSqlRow row)
    {
        try
        {
            return m_orderBy.Select(order => m_evaluator.Evaluate(order.Expression, row)).ToArray();
        }
        catch (Exception e) when (e is KeyNotFoundException or InvalidOperationException)
        {
            throw new InvalidOperationException($"ORDER BY: {e.Message}", e);
        }
    }

    #endregion

    #region IResultIterator

    /// <inheritdoc/>
    public override void Open()
    {
        base.Open();
        m_source.Open();

        var rows = new List<(WitSqlRow Row, WitSqlValue[] Keys)>();
        while (m_source.MoveNext())
        {
            rows.Add((m_source.Current, KeysOf(m_source.Current)));
        }

        rows.Sort((a, b) => CompareKeys(a.Keys, b.Keys));
        m_sortedRows = rows.ConvertAll(row => row.Row);
        m_position = -1;
    }

    /// <inheritdoc/>
    public override bool MoveNext()
    {
        if (m_sortedRows == null)
            throw new InvalidOperationException("Iterator not open");

        m_position++;
        return m_position < m_sortedRows.Count;
    }

    /// <inheritdoc/>
    public override void Reset()
    {
        base.Reset();
        m_source.Reset();
        m_sortedRows = null;
        m_position = -1;
    }

    #endregion

    #region IDisposable

    /// <inheritdoc/>
    public override void Dispose()
    {
        m_source.Dispose();
    }

    #endregion

    #region Properties

    /// <inheritdoc/>
    public override IReadOnlyList<WitSqlColumnInfo> Schema => m_source.Schema;

    /// <inheritdoc/>
    public override WitSqlRow Current
    {
        get
        {
            if (m_sortedRows == null || m_position < 0 || m_position >= m_sortedRows.Count)
                throw new InvalidOperationException("No current row available");
            return m_sortedRows[m_position];
        }
    }


    #endregion
}