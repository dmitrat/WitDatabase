using OutWit.Database.Context;
using OutWit.Database.Interfaces;
using OutWit.Database.Sql;

namespace OutWit.Database.Iterators;

/// <summary>
/// Reads a query with the names of its own <c>WITH</c> clause in force, and with those of the reader again
/// afterwards.
/// </summary>
/// <remarks>
/// A subquery of a condition is planned when a row is tested, long after the query around it was. It has to
/// find the names then that held where it is written.
/// </remarks>
internal sealed class IteratorCteScope : IteratorBase
{
    #region Fields

    private readonly IResultIterator m_source;
    private readonly ContextExecution m_context;
    private readonly ContextCteScope? m_scope;

    #endregion

    #region Constructors

    /// <summary>
    /// Creates a new iterator.
    /// </summary>
    /// <param name="source">The query, planned in the scope.</param>
    /// <param name="context">The execution context.</param>
    /// <param name="scope">The scope the query stands in, or null for none.</param>
    public IteratorCteScope(IResultIterator source, ContextExecution context, ContextCteScope? scope)
    {
        m_source = source;
        m_context = context;
        m_scope = scope;
    }

    #endregion

    #region IResultIterator

    /// <inheritdoc/>
    public override void Open()
    {
        base.Open();

        var reader = m_context.Ctes;
        m_context.Ctes = m_scope;

        try
        {
            m_source.Open();
        }
        finally
        {
            m_context.Ctes = reader;
        }
    }

    /// <inheritdoc/>
    public override bool MoveNext()
    {
        var reader = m_context.Ctes;
        m_context.Ctes = m_scope;

        try
        {
            return m_source.MoveNext();
        }
        finally
        {
            m_context.Ctes = reader;
        }
    }

    /// <inheritdoc/>
    public override void Reset()
    {
        base.Reset();
        m_source.Reset();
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
    public override WitSqlRow Current => m_source.Current;

    /// <inheritdoc/>
    public override long EstimatedRowCount => m_source.EstimatedRowCount;

    #endregion
}
