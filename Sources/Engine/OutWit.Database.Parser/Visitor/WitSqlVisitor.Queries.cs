using Antlr4.Runtime;
using OutWit.Database.Parser.Generated;
using OutWit.Database.Parser.Schema.Clauses;
using OutWit.Database.Parser.Schema.TableSources;
using OutWit.Database.Parser.Schema.Types;
using OutWit.Database.Parser.Statements;

namespace OutWit.Database.Parser.Visitor;

/// <summary>
/// Queries as a whole: the <c>WITH</c> before one, the set operations that join several, the brackets
/// around one, and the <c>ORDER BY</c> and <c>LIMIT</c> after them all.
/// </summary>
internal sealed partial class WitSqlVisitor
{
    #region Query Expression

    private new WitSqlStatementSelect VisitQueryExpression(WitSqlParser.QueryExpressionContext context) =>
        VisitQueryExpression(context, context.Start, false, null);

    /// <summary>
    /// A query, placed at the token it begins with.
    /// </summary>
    /// <param name="context">The query.</param>
    /// <param name="start">
    /// Where the whole query begins. That is not where its first <c>SELECT</c> is: a <c>WITH</c> comes
    /// before it, and so does a bracket around the first term. Whoever cuts a script into statements
    /// cuts at this place, and a cut at the <c>SELECT</c> leaves the <c>WITH</c> behind.
    /// </param>
    /// <param name="isRecursive">Whether the <c>WITH</c> around these brackets is recursive.</param>
    /// <param name="cteDefinitions">
    /// What the <c>WITH</c> around these brackets defines, or null. The brackets make no node of their
    /// own, so what stands before them belongs to the query inside.
    /// </param>
    private WitSqlStatementSelect VisitQueryExpression(
        WitSqlParser.QueryExpressionContext context,
        IToken start,
        bool isRecursive,
        List<ClauseCteDefinition>? cteDefinitions)
    {
        // Parse CTE definitions if present
        if (context.withClause() is { } withClause)
        {
            var own = withClause.cteDefinition()
                .Select(VisitCteDefinition)
                .ToList();

            // A name defined again inside the brackets hides the one outside them.
            var outer = (cteDefinitions ?? [])
                .Where(cte => !own.Any(inner => inner.Name.Equals(cte.Name, StringComparison.OrdinalIgnoreCase)));

            isRecursive |= withClause.RECURSIVE() != null;
            cteDefinitions = [.. outer, .. own];
        }

        var first = context.queryTerm(0);

        var select = IsCutShort(context)
            ? ReadAsTable(VisitQueryTerm(first, first.Start, false, null), start, isRecursive, cteDefinitions)
            : VisitQueryTerm(first, start, isRecursive, cteDefinitions);

        // Brackets around the first term may hold set operations of their own. Set operations are
        // carried out from left to right, so these come first and the ones out here after them.
        if (context.setOperation().Length > 0)
            select.SetOperations = [.. select.SetOperations ?? [], .. VisitSetOperations(context)];

        // ORDER BY and LIMIT are at queryExpression level
        if (context.orderByClause() is { } orderBy)
            select.OrderByClause = VisitOrderByClause(orderBy);
        if (context.limitClause() is { } limit)
            ApplyLimit(select, limit);

        return select;
    }

    /// <summary>
    /// One term of a query: a <c>SELECT</c>, a <c>VALUES</c>, or a query in brackets.
    /// </summary>
    private WitSqlStatementSelect VisitQueryTerm(
        WitSqlParser.QueryTermContext context,
        IToken start,
        bool isRecursive,
        List<ClauseCteDefinition>? cteDefinitions)
    {
        if (context.selectStatement() is { } selectContext)
            return VisitSelectStatementWithCte(selectContext, start, isRecursive, cteDefinitions);

        if (context.valuesQuery() is { } valuesContext)
            return VisitValuesQuery(valuesContext, start, isRecursive, cteDefinitions);

        return VisitQueryExpression(context.queryExpression(), start, isRecursive, cteDefinitions);
    }

    private IEnumerable<ClauseSetOperation> VisitSetOperations(WitSqlParser.QueryExpressionContext context)
    {
        var setOperations = context.setOperation();

        for (var i = 0; i < setOperations.Length; i++)
        {
            var term = context.queryTerm(i + 1);

            yield return new ClauseSetOperation
            {
                OperationType = ParseSetOperationType(setOperations[i]),
                IsAll = setOperations[i].ALL() != null,
                RightQuery = VisitQueryTerm(term, term.Start, false, null)
            };
        }
    }

    private ClauseCteDefinition VisitCteDefinition(WitSqlParser.CteDefinitionContext context)
    {
        var columnNames = context.columnName()?.Select(c => GetColumnName(c)).ToList();

        return new ClauseCteDefinition
        {
            Name = NormalizeIdentifier(context.IDENTIFIER().GetText()),
            ColumnNames = columnNames,
            Query = VisitQueryExpression(context.queryExpression())
        };
    }

    private static SetOperationType ParseSetOperationType(WitSqlParser.SetOperationContext context)
    {
        if (context.UNION() != null) return SetOperationType.Union;
        if (context.INTERSECT() != null) return SetOperationType.Intersect;
        if (context.EXCEPT() != null) return SetOperationType.Except;
        throw new InvalidOperationException($"Unknown set operation type: {context.GetText()}");
    }

    private void ApplyLimit(WitSqlStatementSelect select, WitSqlParser.LimitClauseContext limit)
    {
        if (limit.LIMIT() == null)
        {
            // OFFSET with no LIMIT: the single expression is the offset, not the count.
            select.LimitCount = null;
            select.LimitOffset = limit.expression(0) is { } onlyOffset ? VisitExpression(onlyOffset) : null;
        }
        else if (limit.COMMA() != null)
        {
            // MySQL's `LIMIT offset, count`. The operands are in the OPPOSITE order to the
            // standard `LIMIT count OFFSET offset`, so the same positions mean different things
            // in the two forms and they cannot share a branch.
            select.LimitOffset = limit.expression(0) is { } mySqlOffset ? VisitExpression(mySqlOffset) : null;
            select.LimitCount = limit.expression(1) is { } mySqlCount ? VisitExpression(mySqlCount) : null;
        }
        else
        {
            select.LimitCount = limit.expression(0) is { } limitExpr ? VisitExpression(limitExpr) : null;
            select.LimitOffset = limit.expression(1) is { } offsetExpr ? VisitExpression(offsetExpr) : null;
        }
    }

    #endregion

    #region Brackets

    /// <summary>
    /// Whether the first term of a query chooses its rows itself and more is done to them afterwards.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A query has one <c>ORDER BY</c> and one <c>LIMIT</c>, and they apply to everything it joins. So
    /// <c>(SELECT Id FROM T ORDER BY Id DESC LIMIT 2) ORDER BY Id LIMIT 1</c> cannot be one query: the
    /// clauses outside the brackets would take the place of those inside. The same goes for
    /// <c>SELECT TOP 1 Id FROM T UNION ALL SELECT 9</c>, where the <c>TOP</c> is the first arm's alone.
    /// </para>
    /// <para>
    /// An <c>ORDER BY</c> without a limit chooses nothing. Followed by another one it does not matter,
    /// and followed by a <c>LIMIT</c> it says which rows that one keeps. Only a set operation makes a
    /// difference to it, because there it would come to order both arms.
    /// </para>
    /// </remarks>
    private static bool IsCutShort(WitSqlParser.QueryExpressionContext context)
    {
        var setOperationFollows = context.setOperation().Length > 0;

        if (!setOperationFollows && context.orderByClause() == null && context.limitClause() == null)
            return false;

        var term = context.queryTerm(0);

        // Without brackets the ORDER BY that follows is the one that says which rows TOP keeps.
        if (term.selectStatement() is { } select)
            return setOperationFollows && select.topClause() != null;

        // Brackets inside brackets, for as long as there is nothing else in them.
        for (var inner = term.queryExpression(); inner != null; inner = term.queryExpression())
        {
            if (inner.limitClause() != null || (setOperationFollows && inner.orderByClause() != null))
                return true;

            if (inner.setOperation().Length > 0)
                return false;

            term = inner.queryTerm(0);
        }

        return term.selectStatement()?.topClause() != null;
    }

    /// <summary>
    /// The rows of a query as a table of their own: <c>SELECT * FROM (query)</c>.
    /// </summary>
    private static WitSqlStatementSelect ReadAsTable(
        WitSqlStatementSelect query,
        IToken start,
        bool isRecursive,
        List<ClauseCteDefinition>? cteDefinitions)
    {
        return new WitSqlStatementSelect
        {
            Line = start.Line,
            Column = start.Column,
            IsRecursive = isRecursive,
            CteDefinitions = cteDefinitions,
            SelectList = [new ClauseSelectItem { IsStar = true }],
            FromClause = [new TableSourceSubquery { Subquery = query, Alias = TableSourceSubquery.BRACKETS_ALIAS }]
        };
    }

    #endregion
}
