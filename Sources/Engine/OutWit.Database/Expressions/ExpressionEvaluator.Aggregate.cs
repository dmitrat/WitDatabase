using System.Text;
using OutWit.Database.Constants;
using OutWit.Database.Parser.Expressions;
using OutWit.Database.Parser.Schema.Types;
using OutWit.Database.Sql;
using OutWit.Database.Values;
using OutWit.Database.Parser.Analysis;

namespace OutWit.Database.Expressions;

/// <summary>
/// Aggregate expression evaluation: evaluates expressions over groups of rows for HAVING clauses.
/// Handles aggregate functions (COUNT, SUM, AVG, MIN, MAX, GROUP_CONCAT) and mixed expressions
/// containing both aggregate and non-aggregate components.
/// </summary>
public sealed partial class ExpressionEvaluator
{
    #region Aggregate Expression Evaluation

    /// <summary>
    /// Evaluates an expression that may contain aggregate functions over a group of rows.
    /// Used for HAVING clause evaluation where aggregates need to be computed over the group.
    /// </summary>
    /// <param name="expression">The expression to evaluate.</param>
    /// <param name="groupRows">The rows in the current group.</param>
    /// <param name="resultRow">The aggregated result row (for non-aggregate column access).</param>
    /// <returns>The evaluated value.</returns>
    /// <summary>
    /// Evaluates an expression that may contain aggregates, over one group.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Until 2026-08-01 this was a switch over four expression types whose default handed the whole
    /// expression to the plain row evaluator - which refuses aggregates. So the same aggregate that
    /// works beside a comparison threw inside <c>BETWEEN</c> or <c>IN</c>, and the message a caller
    /// saw was an internal invariant.
    /// </para>
    /// <para>
    /// The structure is gone. Every aggregate call in the expression is computed for this group
    /// first, and the expression is then evaluated by the ordinary evaluator with those results in
    /// hand. That is total by construction: it works for every node type the grammar has and for
    /// every one it gains, because the ordinary evaluator already handles them all.
    /// </para>
    /// </remarks>
    public WitSqlValue EvaluateAggregate(WitSqlExpression expression, IReadOnlyList<WitSqlRow> groupRows, WitSqlRow resultRow)
    {
        var calls = WitSqlNodes.SelfAndDescendants(expression)
            .OfType<WitSqlExpressionFunctionCall>()
            .Where(func => IsAggregateFunction(func) && func.Over == null)
            .ToArray();

        if (calls.Length == 0)
            return Evaluate(expression, resultRow);

        var resolved = new Dictionary<WitSqlExpressionFunctionCall, WitSqlValue>(ReferenceEqualityComparer.Instance);

        foreach (var call in calls)
            resolved[call] = EvaluateAggregateFunctionOverGroup(call, groupRows);

        return EvaluateWith(expression, resultRow, resolved);
    }

    /// <summary>
    /// Evaluates an expression some calls of which are computed already: aggregates over a group, or
    /// window functions.
    /// </summary>
    /// <param name="expression">The expression to evaluate.</param>
    /// <param name="row">The row for everything else in it.</param>
    /// <param name="computed">The values of the calls, which are told apart by identity.</param>
    /// <returns>The evaluated value.</returns>
    internal WitSqlValue EvaluateWith(
        WitSqlExpression expression,
        WitSqlRow row,
        IReadOnlyDictionary<WitSqlExpressionFunctionCall, WitSqlValue> computed)
    {
        m_aggregates = computed;

        try
        {
            return Evaluate(expression, row);
        }
        finally
        {
            m_aggregates = null;
        }
    }

    #endregion

    #region Aggregate Functions

    private static bool IsAggregateFunction(WitSqlExpressionFunctionCall func)
    {
        return SqlFunctions.IsAggregate(func.FunctionName);
    }

    private WitSqlValue EvaluateAggregateFunctionOverGroup(WitSqlExpressionFunctionCall func, IReadOnlyList<WitSqlRow> groupRows)
    {
        var funcName = func.FunctionName.ToUpperInvariant();

        return funcName switch
        {
            "COUNT" => EvaluateAggregateCount(func, groupRows),
            "SUM" => EvaluateAggregateSum(func, groupRows),
            "AVG" => EvaluateAggregateAvg(func, groupRows),
            "MIN" => EvaluateAggregateMin(func, groupRows),
            "MAX" => EvaluateAggregateMax(func, groupRows),
            "GROUP_CONCAT" or "STRING_AGG" => EvaluateAggregateGroupConcat(func, groupRows),
            _ => WitSqlValue.Null
        };
    }

    /// <summary>
    /// What an aggregate is made of: the values of its argument without the NULLs, and each of them once
    /// under <c>DISTINCT</c>.
    /// </summary>
    private IEnumerable<WitSqlValue> ArgumentValues(WitSqlExpressionFunctionCall func, IReadOnlyList<WitSqlRow> groupRows)
    {
        if (func.Arguments is not { Count: > 0 })
            return [];

        var values = groupRows
            .Select(row => Evaluate(func.Arguments[0], row))
            .Where(value => !value.IsNull);

        return func.IsDistinct ? values.Distinct() : values;
    }

    private WitSqlValue EvaluateAggregateCount(WitSqlExpressionFunctionCall func, IReadOnlyList<WitSqlRow> groupRows)
    {
        return func.IsStar || func.Arguments is not { Count: > 0 }
            ? WitSqlValue.FromInt(groupRows.Count)
            : WitSqlValue.FromInt(ArgumentValues(func, groupRows).LongCount());
    }

    private WitSqlValue EvaluateAggregateSum(WitSqlExpressionFunctionCall func, IReadOnlyList<WitSqlRow> groupRows)
    {
        WitSqlValue? sum = null;
        foreach (var value in ArgumentValues(func, groupRows))
            sum = sum?.Add(value) ?? value;

        return sum ?? WitSqlValue.Null;
    }

    private WitSqlValue EvaluateAggregateAvg(WitSqlExpressionFunctionCall func, IReadOnlyList<WitSqlRow> groupRows)
    {
        WitSqlValue? sum = null;
        long count = 0;
        foreach (var value in ArgumentValues(func, groupRows))
        {
            sum = sum?.Add(value) ?? value;
            count++;
        }

        return sum?.Divide(WitSqlValue.FromInt(count)) ?? WitSqlValue.Null;
    }

    private WitSqlValue EvaluateAggregateMin(WitSqlExpressionFunctionCall func, IReadOnlyList<WitSqlRow> groupRows)
    {
        WitSqlValue? min = null;
        foreach (var value in ArgumentValues(func, groupRows))
        {
            if (min == null || value < min.Value)
                min = value;
        }

        return min ?? WitSqlValue.Null;
    }

    private WitSqlValue EvaluateAggregateMax(WitSqlExpressionFunctionCall func, IReadOnlyList<WitSqlRow> groupRows)
    {
        WitSqlValue? max = null;
        foreach (var value in ArgumentValues(func, groupRows))
        {
            if (max == null || value > max.Value)
                max = value;
        }

        return max ?? WitSqlValue.Null;
    }

    private WitSqlValue EvaluateAggregateGroupConcat(WitSqlExpressionFunctionCall func, IReadOnlyList<WitSqlRow> groupRows)
    {
        var text = new StringBuilder();
        var taken = func.IsDistinct ? new HashSet<WitSqlValue>() : null;
        var isEmpty = true;

        foreach (var row in groupRows)
        {
            var value = Evaluate(func.Arguments![0], row);
            if (value.IsNull || taken?.Add(value) == false)
                continue;

            if (!isEmpty)
                text.Append(SeparatorBefore(func, row));

            text.Append(value.AsString());
            isEmpty = false;
        }

        return isEmpty ? WitSqlValue.Null : WitSqlValue.FromText(text.ToString());
    }

    /// <summary>
    /// What GROUP_CONCAT puts before the value of a row that is not the first: its second argument, which
    /// may be another one in every row, nothing where that is NULL, and a comma without one.
    /// </summary>
    /// <param name="func">The call.</param>
    /// <param name="row">The row.</param>
    /// <returns>The separator.</returns>
    internal string SeparatorBefore(WitSqlExpressionFunctionCall func, WitSqlRow row)
    {
        if (func.Arguments is not { Count: > 1 })
            return ",";

        var separator = Evaluate(func.Arguments[1], row);

        return separator.IsNull ? string.Empty : separator.AsString();
    }

    #endregion
}
