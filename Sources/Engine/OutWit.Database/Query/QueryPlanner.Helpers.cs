using OutWit.Database.Constants;
using OutWit.Database.Iterators;
using OutWit.Database.Parser.Expressions;
using OutWit.Database.Parser.Schema.Clauses;
using OutWit.Database.Parser.Schema.TableSources;
using OutWit.Database.Parser.Statements;
using OutWit.Database.Parser.Analysis;

namespace OutWit.Database.Query;

/// <summary>
/// Helper methods for QueryPlanner (aggregate detection, window functions, etc.).
/// </summary>
public sealed partial class QueryPlanner
{
    #region Aggregate Detection

    private bool IsAggregateQuery(WitSqlStatementSelect select)
    {
        // Query is aggregate if it has GROUP BY or any aggregate function in SELECT (without OVER)
        if (select.GroupByClause != null && select.GroupByClause.Count > 0)
            return true;

        // A HAVING makes one group of the whole table, whatever the SELECT list is. It was passed over:
        // SELECT 'many' FROM T HAVING COUNT(*) > 100 answered a row for every row of T
        if (select.HavingClause != null)
            return true;

        return HasNonWindowAggregates(select.SelectList);
    }

    private static bool HasNonWindowAggregates(IReadOnlyList<ClauseSelectItem> selectList)
    {
        foreach (var item in selectList)
        {
            if (ContainsNonWindowAggregateFunction(item.Expression))
                return true;
        }
        return false;
    }

    /// <summary>
    /// Whether the expression calls an aggregate anywhere, window functions excepted.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Until 2026-08-01 this was a switch over four of the AST's nineteen expression types, falling
    /// through to <c>false</c> - so an aggregate inside <c>BETWEEN</c>, <c>IN</c>, <c>LIKE</c>,
    /// <c>CAST</c>, <c>IIF</c> or a quantified comparison was invisible to it, and
    /// <c>HAVING COUNT(*) BETWEEN 1 AND 5</c> reached the row evaluator, which refuses aggregates.
    /// All three reference engines accept that query.
    /// </para>
    /// <para>
    /// It walks the tree generically now, so a node type cannot be forgotten and a new one is
    /// covered the day the grammar gains it. The walk stops at a nested statement, which is the
    /// boundary the old switch drew by accident: an aggregate inside a subquery is the subquery's.
    /// </para>
    /// </remarks>
    private static bool ContainsNonWindowAggregateFunction(WitSqlExpression? expression) =>
        WitSqlNodes.SelfAndDescendants(expression)
            .OfType<WitSqlExpressionFunctionCall>()
            .Any(func => SqlFunctions.IsAggregate(func.FunctionName) && func.Over == null);

    private static bool HasAggregates(IReadOnlyList<ClauseSelectItem> selectList)
    {
        foreach (var item in selectList)
        {
            if (ContainsAggregateFunction(item.Expression))
                return true;
        }
        return false;
    }

    private static bool ContainsAggregateFunction(WitSqlExpression? expression)
    {
        if (expression == null)
            return false;

        return expression switch
        {
            WitSqlExpressionFunctionCall func => SqlFunctions.IsAggregate(func.FunctionName),
            WitSqlExpressionBinary binary => ContainsAggregateFunction(binary.Left) || ContainsAggregateFunction(binary.Right),
            WitSqlExpressionUnary unary => ContainsAggregateFunction(unary.Operand),
            WitSqlExpressionCase caseExpr => ContainsAggregateFunctionInCase(caseExpr),
            _ => false
        };
    }

    private static bool ContainsAggregateFunctionInCase(WitSqlExpressionCase caseExpr)
    {
        if (ContainsAggregateFunction(caseExpr.Operand))
            return true;

        foreach (var whenClause in caseExpr.WhenClauses)
        {
            if (ContainsAggregateFunction(whenClause.When) || ContainsAggregateFunction(whenClause.Then))
                return true;
        }

        return ContainsAggregateFunction(caseExpr.ElseResult);
    }

    #endregion

    #region Window Function Detection

    /// <summary>
    /// Checks if the SELECT list contains any window functions.
    /// </summary>
    private static bool HasWindowFunctions(IReadOnlyList<ClauseSelectItem> selectList)
    {
        return selectList.Any(item => IteratorWindow.WindowCallsOf(item.Expression).Any());
    }

    #endregion

    #region SELECT List Helpers

    private static bool IsSelectStar(IReadOnlyList<ClauseSelectItem> selectList)
    {
        return selectList.Count == 1 && selectList[0].IsStar && selectList[0].TableName == null;
    }

    #endregion

    #region Table Name Extraction

    /// <summary>
    /// Gets the primary table name from the FROM clause for locking purposes.
    /// For simple queries, returns the first table. For joins, returns the leftmost table.
    /// </summary>
    private static string? GetPrimaryTableName(WitSqlStatementSelect select)
    {
        if (select.FromClause == null || select.FromClause.Count == 0)
            return null;

        return GetTableNameFromSource(select.FromClause[0]);
    }

    private static string? GetTableNameFromSource(TableSource source)
    {
        return source switch
        {
            TableSourceSimple simple => simple.TableName,
            TableSourceJoin join => GetTableNameFromSource(join.Left),
            TableSourceSubquery => null, // Subqueries don't have a table to lock
            _ => null
        };
    }

    #endregion
}
