using OutWit.Database.Context;
using OutWit.Database.Interfaces;
using OutWit.Database.Parser.Statements;
using OutWit.Database.Query;
using OutWit.Database.Sql;
using OutWit.Database.Types;
using OutWit.Database.Values;

namespace OutWit.Database.Iterators;

/// <summary>
/// Runs a subquery once per row of its left source, with that row in scope.
/// </summary>
/// <remarks>
/// <para>
/// This is <c>LATERAL</c> and <c>CROSS</c>/<c>OUTER APPLY</c> - one capability with two spellings,
/// both drop-in targets have it, and the correlation machinery already existed: a subquery in
/// <c>EXISTS</c>, in <c>IN</c> or in a scalar position is planned with
/// <c>ContextExecution.Outer</c> set, and column resolution falls back to it. All this does is
/// reach the same mechanism from a table source.
/// </para>
/// <para>
/// The subquery is planned per outer row rather than once. It has to be: its plan can depend on the
/// outer values - an index seek chosen for one row is wrong for another - and that is the whole
/// point of the construct. It is also why this is the expensive shape of join and why the planner
/// should not reach for it on its own.
/// </para>
/// </remarks>
public sealed class IteratorLateral : IteratorBase
{
    #region Fields

    private readonly IResultIterator m_left;
    private readonly WitSqlStatementSelect m_subquery;
    private readonly ContextExecution m_context;
    private readonly bool m_isOuter;
    private readonly string? m_alias;
    private readonly IReadOnlyList<string>? m_columnAliases;

    private readonly IReadOnlyList<WitSqlColumnInfo> m_schema;
    private readonly string[] m_rightNames;
    private readonly JoinRowBuilder m_rows;

    private WitSqlRow m_current;

    private IResultIterator? m_right;
    private WitSqlRow m_outerRow;
    private bool m_outerRowEmitted;
    private bool m_hasOuterRow;

    #endregion

    #region Constructors

    public IteratorLateral(IResultIterator left, WitSqlStatementSelect subquery, ContextExecution context,
        bool isOuter, string? alias, IReadOnlyList<string>? columnAliases)
    {
        m_left = left;
        m_subquery = subquery;
        m_context = context;
        m_isOuter = isOuter;
        m_alias = alias;
        m_columnAliases = columnAliases;
        m_current = new WitSqlRow([], []);
        m_outerRow = new WitSqlRow([], []);

        // Known before the first row: whoever plans over this one asks for its columns, and a SELECT *
        // that is told of none gives none. The right side does not exist until an outer row does, but
        // planning it once without one gives the column list, which does not depend on the values -
        // only the plan does.
        var right = RightSchema();

        m_schema = [.. m_left.Schema, .. right];
        m_rightNames = right.Select(column => column.Name).ToArray();
        m_rows = new JoinRowBuilder(m_left.Schema, right);
    }

    #endregion

    #region IResultIterator

    public override void Open()
    {
        base.Open();
        m_left.Open();

        m_right = null;
        m_hasOuterRow = false;
        m_outerRowEmitted = false;
    }

    public override bool MoveNext()
    {
        while (true)
        {
            if (m_right is not null)
            {
                if (MoveRight())
                    return true;

                if (m_isOuter && !m_outerRowEmitted)
                {
                    m_current = Combine(m_outerRow, null);
                    m_outerRowEmitted = true;
                    return true;
                }

                CloseRight();
            }

            if (!m_left.MoveNext())
                return false;

            m_outerRow = m_left.Current;
            m_hasOuterRow = true;
            m_outerRowEmitted = false;
            OpenRight();
        }
    }

    public override void Reset()
    {
        CloseRight();
        m_left.Reset();
        m_hasOuterRow = false;
        base.Reset();
    }

    public override void Dispose()
    {
        CloseRight();
        m_left.Dispose();
        base.Dispose();
    }

    public override long EstimatedRowCount => m_left.EstimatedRowCount;

    public override IReadOnlyList<WitSqlColumnInfo> Schema => m_schema;

    public override WitSqlRow Current => m_current;

    #endregion

    #region The right side

    private void OpenRight()
    {
        var saved = m_context.Outer;
        m_context.Outer = new ContextOuterRow(m_outerRow, saved);

        try
        {
            m_right = new QueryPlanner(m_context).Plan(m_subquery);
            m_right.Open();
        }
        finally
        {
            m_context.Outer = saved;
        }
    }

    private bool MoveRight()
    {
        var saved = m_context.Outer;
        m_context.Outer = new ContextOuterRow(m_outerRow, saved);

        try
        {
            if (!m_right!.MoveNext())
                return false;

            m_current = Combine(m_outerRow, m_right.Current);
            m_outerRowEmitted = true;
            return true;
        }
        finally
        {
            m_context.Outer = saved;
        }
    }

    private void CloseRight()
    {
        m_right?.Dispose();
        m_right = null;
    }

    private IReadOnlyList<WitSqlColumnInfo> RightSchema()
    {
        var saved = m_context.Outer;

        try
        {
            using var probe = new QueryPlanner(m_context).Plan(m_subquery);
            var columns = probe.Schema
                .Where(column => !IteratorExcludeInternal.IsInternalColumn(column.Name))
                .ToArray();

            if (m_columnAliases is { Count: > 0 } names && names.Count != columns.Length)
            {
                throw new InvalidOperationException(
                    $"The derived column list names {names.Count} column(s) but the subquery " +
                    $"produces {columns.Length}.");
            }

            return columns
                .Select((column, i) => new WitSqlColumnInfo
                {
                    Name = m_columnAliases is { Count: > 0 } aliases ? aliases[i] : column.Name,
                    Type = column.Type,
                    IsNullable = true,
                    TableName = m_alias
                })
                .ToList();
        }
        finally
        {
            m_context.Outer = saved;
        }
    }

    #endregion

    #region Rows

    /// <summary>
    /// The outer row followed by the inner one, or by nulls when the subquery gave nothing and this
    /// is the outer form.
    /// </summary>
    private WitSqlRow Combine(WitSqlRow outer, WitSqlRow? inner)
    {
        if (inner is not { } innerRow)
            return m_rows.Combine(outer, null);

        // Under the names of the derived column list, where there is one
        var values = new WitSqlValue[m_rightNames.Length];

        for (var i = 0; i < values.Length; i++)
            values[i] = i < innerRow.Values.Count ? innerRow.Values[i] : WitSqlValue.Null;

        return m_rows.Combine(outer, new WitSqlRow(values, m_rightNames));
    }

    #endregion
}
