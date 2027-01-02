using OutWit.Database.Constants;
using OutWit.Database.Expressions;
using OutWit.Database.Parser.Analysis;
using OutWit.Database.Parser.Expressions;
using OutWit.Database.Parser.Schema.Clauses;
using OutWit.Database.Parser.Schema.Types;
using OutWit.Database.Sql;
using OutWit.Database.Values;

namespace OutWit.Database.Iterators;

/// <summary>
/// Helper methods and nested types for window functions.
/// </summary>
public sealed partial class IteratorWindow
{
    #region Helper Methods

    /// <summary>
    /// The window functions of an expression: itself, or anywhere in it, as in
    /// <c>Price - LAG(Price) OVER (ORDER BY Day)</c>.
    /// </summary>
    internal static IEnumerable<WitSqlExpressionFunctionCall> WindowCallsOf(WitSqlExpression? expression)
    {
        return WitSqlNodes.SelfAndDescendants(expression)
            .OfType<WitSqlExpressionFunctionCall>()
            .Where(call => call.Over is not null
                           && (SqlFunctions.IsWindowFunction(call.FunctionName) || SqlFunctions.IsAggregate(call.FunctionName)));
    }

    private WitSqlRow BuildResultRow(WindowedRow windowedRow)
    {
        var computed = new Dictionary<WitSqlExpressionFunctionCall, WitSqlValue>(ReferenceEqualityComparer.Instance);
        for (var call = 0; call < m_calls.Count; call++)
        {
            if (windowedRow.WindowValues[call] is { } value)
                computed[m_calls[call]] = value;
        }

        var values = new WitSqlValue[m_selectList.Count];
        var names = new string[m_selectList.Count];

        for (int i = 0; i < m_selectList.Count; i++)
        {
            var item = m_selectList[i];
            names[i] = m_schema![i].Name;

            values[i] = item.Expression is null
                ? WitSqlValue.Null
                : m_evaluator.EvaluateWith(item.Expression, windowedRow.SourceRow, computed);
        }

        return new WitSqlRow(values, names);
    }

    #endregion

    #region Nested Types

    /// <summary>
    /// Represents a row with computed window function values.
    /// </summary>
    private sealed class WindowedRow
    {
        public required WitSqlRow SourceRow { get; init; }
        public required int OriginalIndex { get; init; }

        /// <summary>
        /// The values of the window functions, in the order of their calls.
        /// </summary>
        public required WitSqlValue?[] WindowValues { get; init; }
    }

    /// <summary>
    /// Comparer for sorting partition rows by ORDER BY expressions.
    /// </summary>
    private sealed class WindowOrderComparer(
        List<WindowedRow> windowedRows,
        IReadOnlyList<ClauseOrderByItem> orderBy,
        ExpressionEvaluator evaluator) : IComparer<int>
    {
        public int Compare(int x, int y)
        {
            var rowX = windowedRows[x].SourceRow;
            var rowY = windowedRows[y].SourceRow;

            foreach (var item in orderBy)
            {
                var valueX = evaluator.Evaluate(item.Expression, rowX);
                var valueY = evaluator.Evaluate(item.Expression, rowY);

                // Handle NULLS FIRST/LAST
                if (valueX.IsNull || valueY.IsNull)
                {
                    if (valueX.IsNull && valueY.IsNull)
                        continue;

                    // Determine if nulls should be first or last
                    // Default behavior: NULLS LAST for ASC, NULLS FIRST for DESC
                    bool nullsFirst = item.NullsOrder switch
                    {
                        NullsOrderType.First => true,
                        NullsOrderType.Last => false,
                        _ => item.Descending // Default: nulls first for DESC, last for ASC
                    };

                    if (valueX.IsNull)
                        return nullsFirst ? -1 : 1;

                    return nullsFirst ? 1 : -1;
                }

                int result = valueX.CompareTo(valueY);

                if (item.Descending)
                    result = -result;

                if (result != 0)
                    return result;
            }

            return 0;
        }
    }

    #endregion
}
