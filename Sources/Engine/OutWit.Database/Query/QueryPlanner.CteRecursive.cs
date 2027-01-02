using OutWit.Database.Context;
using OutWit.Database.Expressions;
using OutWit.Database.Interfaces;
using OutWit.Database.Iterators;
using OutWit.Database.Model;
using OutWit.Database.Parser.Schema.Clauses;
using OutWit.Database.Parser.Schema.Types;
using OutWit.Database.Parser.Statements;
using OutWit.Database.Sql;
using OutWit.Database.Validators;

namespace OutWit.Database.Query;

/// <summary>
/// The queries of a <c>WITH RECURSIVE</c> that read themselves.
/// </summary>
/// <remarks>
/// <para>
/// Such a query starts with one or more that do not read it, and goes on with one or more that do. What the
/// first ones give is the first step; the others are read over and over, each time with the rows of the step
/// before under the query's own name, until a step gives nothing.
/// </para>
/// <para>
/// The columns are called as in the first of them. In 15.1.0 and before the rows of every step kept the
/// names of the query that made them, and without a list of columns after the name they could not be read.
/// </para>
/// </remarks>
public sealed partial class QueryPlanner
{
    #region Recursive CTE

    private CteCacheEntry ReadRecursiveCte(ContextCteScope scope, ClauseCteDefinition cte)
    {
        var query = cte.Query;

        // The definition may have a WITH of its own, and every part of it reads that
        if (query.CteDefinitions is { Count: > 0 })
            m_context.Ctes = CreateCteScope(query);

        var steps = StepsOf(cte, out var start, out var isAll);
        var most = query.OrderByClause is { Count: > 0 } ? long.MaxValue : MostRowsOf(query);

        var first = ReadToTheEnd(Plan(start), cte.ColumnNames);
        var names = first.Schema.Select(column => column.Name).ToArray();
        var seen = isAll ? null : new HashSet<RowKey>();

        var rows = new List<WitSqlRow>();
        var step = NewRows(first.Rows, names, seen);

        for (int depth = 0; step.Count > 0; depth++)
        {
            rows.AddRange(step);

            if (rows.Count >= most)
                break;

            if (depth >= MAX_RECURSION_DEPTH)
                throw new InvalidOperationException($"Recursive CTE '{cte.Name}' exceeded maximum recursion depth of {MAX_RECURSION_DEPTH}");

            scope.SetStep(cte.Name, new CteCacheEntry { Rows = step, Schema = first.Schema });

            var next = new List<WitSqlRow>();
            foreach (var arm in steps)
            {
                var made = ReadToTheEnd(Plan(arm));
                ValidatorSetOperationSchema.ValidateColumnCount(first.Schema, made.Schema, "UNION");

                next.AddRange(NewRows(made.Rows, names, seen));
            }

            step = next;
        }

        return InOrder(new CteCacheEntry { Rows = rows, Schema = first.Schema }, query);
    }

    /// <summary>
    /// Takes the definition apart: the query it starts from, and those that are read for every step.
    /// </summary>
    private static IReadOnlyList<WitSqlStatementSelect> StepsOf(ClauseCteDefinition cte, out WitSqlStatementSelect start, out bool isAll)
    {
        var operations = cte.Query.SetOperations ?? [];

        start = new WitSqlStatementSelect
        {
            IsDistinct = cte.Query.IsDistinct,
            SelectList = cte.Query.SelectList,
            FromClause = cte.Query.FromClause,
            WhereClause = cte.Query.WhereClause,
            GroupByClause = cte.Query.GroupByClause,
            HavingClause = cte.Query.HavingClause,
            ValuesRows = cte.Query.ValuesRows,
            SetOperations = operations.TakeWhile(operation => !SubqueryReferences.Reads(operation.RightQuery, cte.Name)).ToList()
        };

        var steps = operations.Skip(start.SetOperations.Count).ToList();

        if (SubqueryReferences.Reads(start, cte.Name) || steps.Count == 0)
            throw new InvalidOperationException(
                $"Recursive CTE '{cte.Name}' must begin with a query that does not read it, followed by UNION ALL or UNION.");

        isAll = steps[0].IsAll;

        foreach (var step in steps)
        {
            if (step.OperationType != SetOperationType.Union || step.IsAll != isAll || !SubqueryReferences.Reads(step.RightQuery, cte.Name))
                throw new InvalidOperationException(
                    $"The queries of recursive CTE '{cte.Name}' that read it must come last, each after UNION ALL or each after UNION.");
        }

        return steps.Select(step => step.RightQuery).ToList();
    }

    /// <summary>
    /// The rows under the names of the query's columns, and after a <c>UNION</c> only those not met before.
    /// </summary>
    private static List<WitSqlRow> NewRows(IEnumerable<WitSqlRow> rows, string[] names, HashSet<RowKey>? seen) =>
        rows.Where(row => seen == null || seen.Add(new RowKey(row))).Select(row => row.Renamed(names)).ToList();

    /// <summary>
    /// The number of rows after which the definition's <c>LIMIT</c> needs no more.
    /// </summary>
    private long MostRowsOf(WitSqlStatementSelect query)
    {
        if (query.LimitCount == null)
            return long.MaxValue;

        var evaluator = new ExpressionEvaluator(m_context);
        var limit = evaluator.Evaluate(query.LimitCount, new WitSqlRow([], [])).AsInt64();
        var offset = query.LimitOffset == null ? 0 : evaluator.Evaluate(query.LimitOffset, new WitSqlRow([], [])).AsInt64();

        return limit < 0 ? long.MaxValue : limit + Math.Max(offset, 0);
    }

    private CteCacheEntry InOrder(CteCacheEntry all, WitSqlStatementSelect query)
    {
        if (query.OrderByClause is not { Count: > 0 } && query.LimitCount == null && query.LimitOffset == null)
            return all;

        ValidateSetOperationOrderBy(query.OrderByClause, all.Schema);

        IResultIterator iterator = new IteratorInMemory(all.Rows, all.Schema);
        iterator = ApplyOrderByClause(iterator, query.OrderByClause);

        return ReadToTheEnd(ApplyLimitClause(iterator, query.LimitCount, query.LimitOffset));
    }

    #endregion
}
