using OutWit.Database.Parser.Analysis;
using OutWit.Database.Parser.Expressions;
using OutWit.Database.Parser.Schema.Clauses;
using OutWit.Database.Sql;

namespace OutWit.Database.Query;

/// <summary>
/// What an <c>ORDER BY</c> may name beside the columns of the row in front of the sort.
/// </summary>
public sealed partial class QueryPlanner
{
    #region Output Names

    /// <summary>
    /// Puts the select item in the place of a name that the query gives to it.
    /// </summary>
    /// <remarks>
    /// An ordinary query is sorted before its projection, where the row has the columns of the tables and
    /// not the names of the result. So <c>SELECT N AS A FROM T ORDER BY A</c> was refused in 15.1.0 and
    /// before, and <c>SELECT b.N FROM T a JOIN T b ON ... ORDER BY N</c> was sorted by the <c>N</c> of the
    /// other table. A bare name is the name of a result column first, as in PostgreSQL, SQL Server and
    /// SQLite; inside an expression it is a column of a table, as in the first two.
    /// </remarks>
    private static IReadOnlyList<ClauseOrderByItem> ResolveAgainstOutput(
        IReadOnlyList<ClauseOrderByItem> orderByClause,
        IReadOnlyList<ClauseSelectItem> selectList,
        IReadOnlyList<WitSqlColumnInfo> sourceSchema)
    {
        return orderByClause
            .Select(item => ReadOrdinalPosition(item.Expression) is { } position
                ? WithExpression(item, ResolveAgainstSelectList(position, selectList, sourceSchema))
                : OutputOf(item.Expression, selectList) is { } expression
                    ? WithExpression(item, expression)
                    : item)
            .ToList();
    }

    private static WitSqlExpression? OutputOf(WitSqlExpression? expression, IReadOnlyList<ClauseSelectItem> selectList)
    {
        if (expression is WitSqlExpressionCollate collate)
        {
            return OutputOf(collate.Operand, selectList) is { } operand
                ? new WitSqlExpressionCollate { Operand = operand, CollationName = collate.CollationName }
                : null;
        }

        if (expression is not WitSqlExpressionColumnRef { TableName: null } column)
            return null;

        return selectList.FirstOrDefault(
            item => column.ColumnName.Equals(OutputNameOf(item), StringComparison.OrdinalIgnoreCase))?.Expression;
    }

    private static string? OutputNameOf(ClauseSelectItem item)
    {
        return item.Alias ?? (item.Expression as WitSqlExpressionColumnRef)?.ColumnName;
    }

    private static ClauseOrderByItem WithExpression(ClauseOrderByItem item, WitSqlExpression expression)
    {
        return new ClauseOrderByItem
        {
            Expression = expression,
            Descending = item.Descending,
            NullsOrder = item.NullsOrder
        };
    }

    #endregion

    #region Carried Items

    /// <summary>
    /// The select list with what the <c>ORDER BY</c> of a grouped query takes from the group and the query
    /// does not give back: <c>SELECT Kind FROM T GROUP BY Kind ORDER BY SUM(Amount)</c>.
    /// </summary>
    private static IReadOnlyList<ClauseSelectItem> CarryAggregates(
        IReadOnlyList<ClauseSelectItem> selectList,
        IReadOnlyList<ClauseOrderByItem>? orderByClause)
    {
        var carried = (orderByClause ?? [])
            .Select(item => item.Expression)
            .OfType<WitSqlExpression>()
            .Where(expression => SubqueryReferences.AreIn(expression) || WitSqlNodes.SelfAndDescendants(expression)
                .OfType<WitSqlExpressionFunctionCall>()
                .Any(call => IsAggregateFunction(call) && call.Over is null && MatchSelectItem(call, selectList) < 0))
            .Select(expression => new ClauseSelectItem { Expression = expression })
            .ToList();

        return carried.Count == 0 ? selectList : [.. selectList, .. carried];
    }

    /// <summary>
    /// Sorts the rows of a query with window functions, whose row is the result already, also by what the
    /// query does not give back.
    /// </summary>
    /// <param name="selectList">The columns of the result, to which the ones to sort by are added.</param>
    /// <param name="orderByClause">The <c>ORDER BY</c>, which then names the added columns by their place.</param>
    private static (IReadOnlyList<ClauseSelectItem> SelectList, IReadOnlyList<ClauseOrderByItem>? OrderBy) CarrySources(
        IReadOnlyList<ClauseSelectItem> selectList,
        IReadOnlyList<ClauseOrderByItem>? orderByClause)
    {
        if (orderByClause is null)
            return (selectList, null);

        // A position counts the columns of the result, not the ones added here
        orderByClause = ResolveOrdinalPositions(
            orderByClause, position => ResolveAgainstProjectedRow(position, selectList.Count));

        var names = selectList.Select(OutputNameOf).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var carried = selectList.ToList();
        var ordering = new List<ClauseOrderByItem>(orderByClause.Count);

        foreach (var item in orderByClause)
        {
            if (item.Expression is null || !NeedsSources(item.Expression, names))
            {
                ordering.Add(item);
                continue;
            }

            ordering.Add(WithExpression(item, new WitSqlExpressionOrderByColumnIndex { ColumnIndex = carried.Count }));
            carried.Add(new ClauseSelectItem { Expression = item.Expression });
        }

        return (carried, ordering);
    }

    private static bool NeedsSources(WitSqlExpression expression, HashSet<string> names)
    {
        return SubqueryReferences.AreIn(expression) || WitSqlNodes.SelfAndDescendants(expression).Any(node => node switch
        {
            // The result has its columns without the names of the tables
            WitSqlExpressionColumnRef column => column.TableName is not null || !names.Contains(column.ColumnName),
            WitSqlExpressionFunctionCall call => call.Over is not null,
            _ => false
        });
    }

    #endregion
}
