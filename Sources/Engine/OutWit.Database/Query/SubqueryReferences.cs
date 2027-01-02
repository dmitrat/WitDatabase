using System.Runtime.CompilerServices;
using OutWit.Common.Abstract;
using OutWit.Database.Parser.Analysis;
using OutWit.Database.Parser.Expressions;
using OutWit.Database.Parser.Schema.TableSources;
using OutWit.Database.Parser.Statements;

namespace OutWit.Database.Query;

/// <summary>
/// What the subqueries of an expression or a statement read: whether there are any, whether they need the
/// row around them, and which tables they name.
/// </summary>
internal static class SubqueryReferences
{
    #region Static Fields

    private static readonly ConditionalWeakTable<WitSqlExpression, object> ANSWERS = new();

    private static readonly object YES = new();

    private static readonly object NO = new();

    #endregion

    #region Functions

    /// <summary>
    /// Says whether a subquery stands anywhere in an expression.
    /// </summary>
    /// <param name="expression">The expression, or null.</param>
    /// <remarks>
    /// It is asked for every execution of a statement whose tree is kept, so the answer is kept with it.
    /// </remarks>
    public static bool AreIn(WitSqlExpression? expression)
    {
        return !IsSimple(expression) && ANSWERS.GetValue(expression!, Ask) == YES;

        static object Ask(WitSqlExpression node) => WitSqlNodes.NestedStatements(node).Any() ? YES : NO;
    }

    /// <summary>
    /// Says whether an expression has another value from row to row because of a subquery in it, which
    /// names a table that is not its own: <c>(SELECT MAX(q.N) FROM T AS q WHERE q.G = T.G)</c>.
    /// </summary>
    /// <param name="expression">The expression, or null.</param>
    /// <remarks>
    /// Such a one cannot be evaluated once and for all. Evaluated without a row, <c>T.G</c> would be taken
    /// for the <c>G</c> of the subquery's own row, and the condition would hold for every row.
    /// </remarks>
    public static bool NeedTheRow(WitSqlExpression? expression) => AreIn(expression) && ReadsOutward(expression!, []);

    /// <summary>
    /// The names of the tables and views a query reads, those of its subqueries among them.
    /// </summary>
    /// <param name="query">The query.</param>
    public static IEnumerable<string> TablesOf(WitSqlStatementSelect query)
    {
        return SourcesOf(query)
            .OfType<TableSourceSimple>()
            .Select(source => source.TableName)
            .Concat(WitSqlNodes.NestedStatements(query).OfType<WitSqlStatementSelect>().SelectMany(TablesOf));
    }

    /// <summary>
    /// Says whether a query, or one inside of it, reads what a name stands for where the query is written.
    /// </summary>
    /// <param name="query">The query.</param>
    /// <param name="name">The name of a table, a view or a query of a <c>WITH</c>.</param>
    /// <remarks>
    /// A <c>WITH</c> of the query that gives the name to something else hides it, except from the query it
    /// gives it to: without <c>RECURSIVE</c> that one does not see itself.
    /// </remarks>
    public static bool Reads(WitSqlStatementSelect query, string name)
    {
        var definitions = query.CteDefinitions ?? [];

        if (definitions.FirstOrDefault(definition => IsSame(definition.Name, name)) is { } hides)
            return !query.IsRecursive && Reads(hides.Query, name);

        return SourcesOf(query).OfType<TableSourceSimple>().Any(source => IsSame(source.TableName, name))
            || WitSqlNodes.NestedStatements(query).OfType<WitSqlStatementSelect>().Any(nested => Reads(nested, name));
    }

    #endregion

    #region Tools

    private static bool IsSame(string left, string right) => left.Equals(right, StringComparison.OrdinalIgnoreCase);

    private static bool IsSimple(WitSqlExpression? expression) =>
        expression is null or WitSqlExpressionLiteral or WitSqlExpressionParameter or WitSqlExpressionColumnRef;

    private static bool ReadsOutward(ModelBase node, HashSet<string> known)
    {
        foreach (var query in WitSqlNodes.NestedStatements(node).OfType<WitSqlStatementSelect>())
        {
            var names = new HashSet<string>(known, StringComparer.OrdinalIgnoreCase);
            names.UnionWith(SourcesOf(query).Select(NameOf).OfType<string>());

            if (WitSqlNodes.SelfAndDescendants(query).OfType<WitSqlExpressionColumnRef>()
                .Any(column => !column.IsExcluded && !IsOfTrigger(column) && column.TableName != null && !names.Contains(column.TableName)))
                return true;

            if (ReadsOutward(query, names))
                return true;
        }

        return false;
    }

    // OLD and NEW are the same for the whole statement.
    private static bool IsOfTrigger(WitSqlExpressionColumnRef column) =>
        string.Equals(column.TableName, "OLD", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(column.TableName, "NEW", StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<TableSource> SourcesOf(WitSqlStatementSelect query) =>
        (query.FromClause ?? []).SelectMany(SelfAndJoined);

    private static IEnumerable<TableSource> SelfAndJoined(TableSource source) =>
        source is TableSourceJoin join ? SelfAndJoined(join.Left).Concat(SelfAndJoined(join.Right)) : [source];

    private static string? NameOf(TableSource source) => source.Alias ?? (source as TableSourceSimple)?.TableName;

    #endregion
}
