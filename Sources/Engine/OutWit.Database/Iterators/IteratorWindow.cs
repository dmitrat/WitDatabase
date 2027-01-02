using OutWit.Database.Constants;
using OutWit.Database.Context;
using OutWit.Database.Expressions;
using OutWit.Database.Interfaces;
using OutWit.Database.Model;
using OutWit.Database.Parser.Expressions;
using OutWit.Database.Parser.Schema.Clauses;
using OutWit.Database.Parser.Schema.Specs;
using OutWit.Database.Parser.Schema.Types;
using OutWit.Database.Sql;
using OutWit.Database.Types;
using OutWit.Database.Values;

namespace OutWit.Database.Iterators;

/// <summary>
/// Iterator that evaluates window functions over a result set.
/// Window functions are evaluated after the base query is complete
/// but before final projection, allowing functions like ROW_NUMBER(),
/// RANK(), LAG(), LEAD(), and aggregate window functions.
/// </summary>
/// <remarks>
/// This is a blocking operator - it must read all rows before returning any
/// because window functions require knowledge of the entire partition.
/// </remarks>
public sealed partial class IteratorWindow : IteratorBase
{
    #region Fields

    private readonly IResultIterator m_source;
    private readonly IReadOnlyList<ClauseSelectItem> m_selectList;
    private readonly ExpressionEvaluator m_evaluator;
    private readonly ContextExecution m_context;

    private List<WindowedRow>? m_windowedRows;
    private IEnumerator<WindowedRow>? m_rowEnumerator;
    private WitSqlRow m_current;
    private IReadOnlyList<WitSqlColumnInfo>? m_schema;

    #endregion

    #region Constructors

    /// <summary>
    /// Creates a new window function iterator.
    /// </summary>
    /// <param name="source">The source iterator providing base rows.</param>
    /// <param name="selectList">The SELECT list containing window functions.</param>
    /// <param name="context">The execution context.</param>
    public IteratorWindow(
        IResultIterator source,
        IReadOnlyList<ClauseSelectItem> selectList,
        ContextExecution context)
    {
        m_source = source;
        m_selectList = selectList;
        m_context = context;
        m_evaluator = new ExpressionEvaluator(context);
    }

    #endregion

    #region Schema Building

    private IReadOnlyList<WitSqlColumnInfo> BuildSchema()
    {
        var schema = new List<WitSqlColumnInfo>(m_selectList.Count);

        for (int i = 0; i < m_selectList.Count; i++)
        {
            var item = m_selectList[i];
            var name = item.Alias ?? GetColumnName(item.Expression, i);
            var type = InferColumnType(item.Expression, m_source.Schema);
            schema.Add(new WitSqlColumnInfo { Name = name, Type = type });
        }

        return schema;
    }

    private static string GetColumnName(WitSqlExpression? expression, int index)
    {
        return expression switch
        {
            WitSqlExpressionColumnRef col => col.ColumnName,
            WitSqlExpressionFunctionCall func => func.FunctionName,
            _ => $"column{index}"
        };
    }

    private static WitSqlType InferColumnType(
        WitSqlExpression? expression,
        IReadOnlyList<WitSqlColumnInfo> sourceSchema)
    {
        if (expression is not WitSqlExpressionFunctionCall func)
            return IteratorProject.InferColumnType(expression, sourceSchema);

        var funcName = func.FunctionName.ToUpperInvariant();

        // Ranking functions return integers
        if (SqlFunctions.IsWindowRanking(funcName))
        {
            return funcName switch
            {
                "PERCENT_RANK" or "CUME_DIST" => WitSqlType.Real,
                _ => WitSqlType.Integer
            };
        }

        // Aggregate functions
        return funcName switch
        {
            "COUNT" => WitSqlType.Integer,
            "SUM" or "AVG" => WitSqlType.Real,

            // One of the values of its first argument.
            "LAG" or "LEAD" or "FIRST_VALUE" or "LAST_VALUE" or "NTH_VALUE" when func.Arguments is { Count: > 0 }
                => IteratorProject.InferColumnType(func.Arguments[0], sourceSchema),

            _ => IteratorProject.InferColumnType(func, sourceSchema)
        };
    }

    #endregion

    #region Window Processing

    private void ProcessWindows()
    {
        // Collect all rows from source
        var allRows = new List<(WitSqlRow Row, int OriginalIndex)>();
        int index = 0;

        while (m_source.MoveNext())
        {
            allRows.Add((m_source.Current, index++));
        }

        // Initialize windowed rows with computed values
        m_windowedRows = new List<WindowedRow>(allRows.Count);

        for (int i = 0; i < allRows.Count; i++)
        {
            m_windowedRows.Add(new WindowedRow
            {
                SourceRow = allRows[i].Row,
                OriginalIndex = allRows[i].OriginalIndex,
                WindowValues = new Dictionary<int, WitSqlValue>()
            });
        }

        // Process each window function in the select list
        for (int selectIndex = 0; selectIndex < m_selectList.Count; selectIndex++)
        {
            var item = m_selectList[selectIndex];
            if (item.Expression is WitSqlExpressionFunctionCall func && func.Over != null)
            {
                ProcessWindowFunction(selectIndex, func, allRows);
            }
        }
    }

    private void ProcessWindowFunction(
        int selectIndex,
        WitSqlExpressionFunctionCall func,
        List<(WitSqlRow Row, int OriginalIndex)> allRows)
    {
        var funcName = func.FunctionName.ToUpperInvariant();
        var windowSpec = func.Over!;

        // Group rows by partition key
        var partitions = GroupByPartition(allRows, windowSpec.PartitionBy);

        foreach (var partition in partitions.Values)
        {
            // Sort partition by ORDER BY if specified
            var sortedPartition = SortPartition(partition, windowSpec.OrderBy);

            // Evaluate window function for each row in the partition
            EvaluateWindowFunction(selectIndex, funcName, func, sortedPartition, windowSpec);
        }
    }

    /// <summary>
    /// Resolves the frame an OVER clause actually means when it does not spell one out.
    /// </summary>
    /// <remarks>
    /// SQL's default depends on whether the window is ordered. With an ORDER BY the default is
    /// <c>RANGE BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW</c>, which is what makes
    /// <c>SUM(x) OVER (ORDER BY y)</c> a running total; without one it is the whole partition.
    /// Treating both cases as the whole partition turned every ordered window into the partition
    /// total.
    /// </remarks>
    private static SpecFrame? EffectiveFrame(SpecWindow windowSpec)
    {
        if (windowSpec.Frame != null || windowSpec.OrderBy is not { Count: > 0 })
            return windowSpec.Frame;

        return new SpecFrame
        {
            FrameType = FrameType.Range,
            Start = new SpecFrameBound { BoundType = FrameBoundType.UnboundedPreceding },
            End = new SpecFrameBound { BoundType = FrameBoundType.CurrentRow }
        };
    }

    private Dictionary<RowKey, List<int>> GroupByPartition(
        List<(WitSqlRow Row, int OriginalIndex)> allRows,
        IReadOnlyList<WitSqlExpression>? partitionBy)
    {
        var partitions = new Dictionary<RowKey, List<int>>();

        for (int i = 0; i < allRows.Count; i++)
        {
            var key = ComputePartitionKey(allRows[i].Row, partitionBy);

            if (!partitions.TryGetValue(key, out var list))
            {
                list = [];
                partitions[key] = list;
            }

            list.Add(i);
        }

        return partitions;
    }

    /// <summary>
    /// The values a row is partitioned by, as values: in text NULL and the empty string are one, and
    /// 1.5 and 1.50 are two.
    /// </summary>
    private RowKey ComputePartitionKey(WitSqlRow row, IReadOnlyList<WitSqlExpression>? partitionBy)
    {
        return new RowKey(partitionBy?.Select(expression => m_evaluator.Evaluate(expression, row)).ToArray() ?? []);
    }

    private List<int> SortPartition(
        List<int> partitionIndices,
        IReadOnlyList<ClauseOrderByItem>? orderBy)
    {
        if (orderBy == null || orderBy.Count == 0)
            return partitionIndices;

        // Use Order() with comparer to sort the indices based on the ORDER BY expressions
        return [.. partitionIndices.Order(new WindowOrderComparer(
            m_windowedRows!,
            orderBy,
            m_evaluator))];
    }

    private void EvaluateWindowFunction(
        int selectIndex,
        string funcName,
        WitSqlExpressionFunctionCall func,
        List<int> sortedIndices,
        SpecWindow windowSpec)
    {
        var peers = ComputePeers(sortedIndices, windowSpec.OrderBy);

        if (SqlFunctions.IsWindowRanking(funcName))
        {
            EvaluateRankingFunction(selectIndex, funcName, func, sortedIndices, peers);
        }
        else if (SqlFunctions.IsWindowValue(funcName))
        {
            EvaluateValueFunction(
                selectIndex, funcName, func, sortedIndices, ComputeFrames(sortedIndices, windowSpec, peers));
        }
        else if (SqlFunctions.IsAggregate(funcName))
        {
            EvaluateAggregateWindowFunction(
                selectIndex, funcName, func, sortedIndices, ComputeFrames(sortedIndices, windowSpec, peers));
        }
    }

    #endregion

    #region IResultIterator

    /// <inheritdoc/>
    public override void Open()
    {
        base.Open();
        m_source.Open();
        m_schema = BuildSchema();
        ProcessWindows();
        m_rowEnumerator = m_windowedRows?.GetEnumerator();
    }

    /// <inheritdoc/>
    public override bool MoveNext()
    {
        if (m_rowEnumerator == null || !m_rowEnumerator.MoveNext())
            return false;

        m_current = BuildResultRow(m_rowEnumerator.Current);
        return true;
    }

    /// <inheritdoc/>
    public override void Reset()
    {
        base.Reset();
        m_source.Reset();
        m_rowEnumerator?.Dispose();
        m_rowEnumerator = null;
        m_windowedRows = null;
        m_schema = null;
        m_current = default;
    }

    #endregion

    #region IDisposable

    /// <inheritdoc/>
    public override void Dispose()
    {
        m_rowEnumerator?.Dispose();
        m_source.Dispose();
    }

    #endregion

    #region Properties

    /// <inheritdoc/>
    public override IReadOnlyList<WitSqlColumnInfo> Schema
    {
        get
        {
            // Build schema lazily if not yet built (can happen before Open)
            m_schema ??= BuildSchema();
            return m_schema;
        }
    }

    /// <inheritdoc/>
    public override WitSqlRow Current => m_current;

    #endregion
}
