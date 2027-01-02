using OutWit.Database.Constants;
using OutWit.Database.Definitions;
using OutWit.Database.Expressions;
using OutWit.Database.Iterators;
using OutWit.Database.Parser.Analysis;
using OutWit.Database.Parser.Expressions;
using OutWit.Database.Parser.Schema.Clauses;
using OutWit.Database.Parser.Schema.TableSources;
using OutWit.Database.Parser.Schema.Types;
using OutWit.Database.Parser.Statements;
using OutWit.Database.Sql;
using OutWit.Database.Types;
using OutWit.Database.Values;

namespace OutWit.Database.Statements;

public sealed partial class StatementExecutor
{
    #region SELECT

    private WitSqlResult ExecuteSelect(WitSqlStatementSelect select)
    {
        // Try fast path for simple PK-based SELECT
        if (TryExecuteSelectFastPath(select, out var fastResult))
        {
            return fastResult;
        }

        // Try batch fast path for PK IN (...) pattern
        if (TryExecuteSelectBatchFastPath(select, out var batchResult))
        {
            return batchResult;
        }

        // Fall back to standard query planning
        return ExecuteSelectStandard(select);
    }

    /// <summary>
    /// Attempts to execute SELECT using fast path (direct row lookup).
    /// Fast path is used when:
    /// - Single simple table (no JOINs, no subqueries)
    /// - Simple PK equality WHERE clause (Id = @value)
    /// - PK column is AUTOINCREMENT (ensures PK value equals _rowid)
    /// - No aggregates, no GROUP BY, no HAVING
    /// - No ORDER BY, DISTINCT, LIMIT, OFFSET
    /// </summary>
    private bool TryExecuteSelectFastPath(WitSqlStatementSelect select, out WitSqlResult result)
    {
        result = default!;

        // Fast path not applicable for complex queries
        if (!IsSimpleSelectQuery(select))
            return false;

        // Must have exactly one simple table source
        if (select.FromClause == null || select.FromClause.Count != 1)
            return false;

        if (select.FromClause[0] is not TableSourceSimple tableSource)
            return false;

        // Get table definition
        var table = m_context.Database.GetTable(tableSource.TableName);
        if (table == null)
            return false;

        // Must have WHERE clause
        if (select.WhereClause == null)
            return false;

        // Try to extract simple PK equality condition
        var pkCondition = TryExtractSimplePkCondition(select.WhereClause, table);
        if (pkCondition == null)
            return false;

        // Evaluate PK value
        var evaluator = new ExpressionEvaluator(m_context);
        var dummyRow = new WitSqlRow([], []);

        WitSqlValue pkValue;
        try
        {
            pkValue = evaluator.Evaluate(pkCondition.Value.ValueExpression, dummyRow);
        }
        catch
        {
            return false; // Expression evaluation failed
        }

        if (pkValue.IsNull)
        {
            // NULL PK matches nothing - return empty result
            result = CreateEmptySelectResult(select, table, tableSource.Alias);
            return true;
        }

        // Get row directly by ID
        if (!TryReadRowId(pkValue, out var rowId))
            return false;

        var row = m_context.Database.GetRowById(tableSource.TableName, rowId);

        if (row == null)
        {
            // Row not found - return empty result
            result = CreateEmptySelectResult(select, table, tableSource.Alias);
            return true;
        }

        // Apply column projection
        var tableAlias = tableSource.Alias ?? tableSource.TableName;
        var projectedRow = ApplySelectProjection(row.Value, select.SelectList, table, tableAlias, evaluator);
        var schema = BuildSelectColumnSchema(select.SelectList, table, tableAlias);

        result = new WitSqlResult([projectedRow], schema);
        return true;
    }

    /// <summary>
    /// Attempts to execute SELECT using batch fast path (direct row lookup for multiple rows).
    /// Batch fast path is used when:
    /// - Single simple table (no JOINs, no subqueries)
    /// - Simple PK IN (...) WHERE clause with value list
    /// - PK column is AUTOINCREMENT
    /// - No aggregates, no GROUP BY, no HAVING
    /// - ORDER BY, LIMIT, OFFSET are allowed (applied after fetch)
    /// </summary>
    private bool TryExecuteSelectBatchFastPath(WitSqlStatementSelect select, out WitSqlResult result)
    {
        result = default!;

        // Batch fast path not applicable for complex queries
        if (!IsSimpleBatchSelectQuery(select))
            return false;

        // Must have exactly one simple table source
        if (select.FromClause == null || select.FromClause.Count != 1)
            return false;

        if (select.FromClause[0] is not TableSourceSimple tableSource)
            return false;

        // Get table definition
        var table = m_context.Database.GetTable(tableSource.TableName);
        if (table == null)
            return false;

        // Must have WHERE clause
        if (select.WhereClause == null)
            return false;

        // Try to extract PK IN (...) condition
        var pkInCondition = TryExtractPkInCondition(select.WhereClause, table);
        if (pkInCondition == null)
            return false;

        // Evaluate all PK values
        var evaluator = new ExpressionEvaluator(m_context);
        var dummyRow = new WitSqlRow([], []);

        if (!TryReadRowIds(pkInCondition.Value.ValueExpressions, evaluator, out var pkValues))
            return false;

        if (pkValues.Count == 0)
        {
            // No valid PK values - return empty result
            result = CreateEmptySelectResult(select, table, tableSource.Alias);
            return true;
        }

        // Fetch all rows directly
        var rows = new List<WitSqlRow>();
        var tableAlias = tableSource.Alias ?? tableSource.TableName;

        foreach (var rowId in pkValues)
        {
            var row = m_context.Database.GetRowById(tableSource.TableName, rowId);
            if (row != null)
            {
                var projectedRow = ApplySelectProjection(row.Value, select.SelectList, table, tableAlias, evaluator);
                rows.Add(projectedRow);
            }
        }

        // Apply ORDER BY if present
        if (select.OrderByClause != null && select.OrderByClause.Count > 0)
        {
            rows = ApplyOrderByToRows(rows, select.OrderByClause, evaluator);
        }

        // Apply LIMIT/OFFSET if present
        if (select.LimitOffset != null)
        {
            var offsetValue = evaluator.Evaluate(select.LimitOffset, dummyRow);
            if (!offsetValue.IsNull)
            {
                rows = rows.Skip((int)offsetValue.AsInt64()).ToList();
            }
        }
        if (select.LimitCount != null)
        {
            var limitValue = evaluator.Evaluate(select.LimitCount, dummyRow);
            // A negative limit means unbounded; Take(-1) would return nothing.
            if (!limitValue.IsNull && limitValue.AsInt64() >= 0)
            {
                rows = rows.Take((int)limitValue.AsInt64()).ToList();
            }
        }

        var schema = BuildSelectColumnSchema(select.SelectList, table, tableAlias);
        result = new WitSqlResult(rows, schema);
        return true;
    }

    /// <summary>
    /// Standard iterator-based SELECT execution.
    /// </summary>
    private WitSqlResult ExecuteSelectStandard(WitSqlStatementSelect select)
    {
        var iterator = m_planner.Plan(select);
        iterator.Open();

        // Create cleanup action for CTE state
        var context = m_context;
        Action cleanupAction = () =>
        {
            context.CteDefinitions.Clear();
            context.CteCache.Clear();

            var keysToRemove = context.State.Keys
                .Where(k => k.StartsWith("CTE_"))
                .ToList();
            foreach (var key in keysToRemove)
            {
                context.State.Remove(key);
            }
        };

        return new WitSqlResult(iterator, cleanupAction);
    }

    #endregion

    #region SELECT Fast Path Helpers

    /// <summary>
    /// Checks if a SELECT query is simple enough for single-row fast path.
    /// </summary>
    private static bool IsSimpleSelectQuery(WitSqlStatementSelect select)
    {
        // No set operations (UNION, INTERSECT, EXCEPT)
        if (select.SetOperations != null && select.SetOperations.Count > 0)
            return false;

        // No CTEs
        if (select.CteDefinitions != null && select.CteDefinitions.Count > 0)
            return false;

        // No GROUP BY
        if (select.GroupByClause != null && select.GroupByClause.Count > 0)
            return false;

        // No HAVING
        if (select.HavingClause != null)
            return false;

        // No ORDER BY (for single row it doesn't matter, but keep it simple)
        if (select.OrderByClause != null && select.OrderByClause.Count > 0)
            return false;

        // No DISTINCT
        if (select.IsDistinct)
            return false;

        // No LIMIT/OFFSET
        if (select.LimitCount != null || select.LimitOffset != null)
            return false;

        // No aggregates and no window functions
        if (NeedsOtherRows(select.SelectList))
            return false;

        // No FOR UPDATE/SHARE locking
        if (select.ForClause != null)
            return false;

        return true;
    }

    /// <summary>
    /// Checks if a SELECT query is simple enough for batch fast path.
    /// Similar to single-row but allows ORDER BY and LIMIT/OFFSET.
    /// </summary>
    private static bool IsSimpleBatchSelectQuery(WitSqlStatementSelect select)
    {
        // No set operations
        if (select.SetOperations != null && select.SetOperations.Count > 0)
            return false;

        // No CTEs
        if (select.CteDefinitions != null && select.CteDefinitions.Count > 0)
            return false;

        // No GROUP BY
        if (select.GroupByClause != null && select.GroupByClause.Count > 0)
            return false;

        // No HAVING
        if (select.HavingClause != null)
            return false;

        // No DISTINCT
        if (select.IsDistinct)
            return false;

        // No aggregates and no window functions
        if (NeedsOtherRows(select.SelectList))
            return false;

        // No FOR UPDATE/SHARE locking
        if (select.ForClause != null)
            return false;

        return true;
    }

    /// <summary>
    /// Whether an item calls an aggregate or a window function anywhere, which needs more than its own row.
    /// </summary>
    private static bool NeedsOtherRows(IReadOnlyList<ClauseSelectItem>? selectList)
    {
        return (selectList ?? [])
            .SelectMany(item => WitSqlNodes.SelfAndDescendants(item.Expression))
            .OfType<WitSqlExpressionFunctionCall>()
            .Any(call => call.Over is not null || SqlFunctions.IsAggregate(call.FunctionName));
    }

    /// <summary>
    /// Creates an empty result set for SELECT queries that match no rows.
    /// </summary>
    private WitSqlResult CreateEmptySelectResult(WitSqlStatementSelect select, DefinitionTable table, string? tableAlias)
    {
        var schema = BuildSelectColumnSchema(select.SelectList, table, tableAlias ?? table.Name);
        return new WitSqlResult(Array.Empty<WitSqlRow>(), schema);
    }

    /// <summary>
    /// Applies column projection to a row based on SELECT list.
    /// </summary>
    private WitSqlRow ApplySelectProjection(
        WitSqlRow sourceRow, 
        IReadOnlyList<ClauseSelectItem>? selectList, 
        DefinitionTable table,
        string tableAlias,
        ExpressionEvaluator evaluator)
    {
        // Handle SELECT * 
        if (selectList == null || selectList.Count == 0 || 
            (selectList.Count == 1 && selectList[0].IsStar && selectList[0].TableName == null))
        {
            // Return all columns except _rowid
            var values = new List<WitSqlValue>();
            var names = new List<string>();

            foreach (var colName in sourceRow.ColumnNames)
            {
                if (colName == "_rowid")
                    continue;

                values.Add(sourceRow[colName]);
                names.Add(colName);
            }

            return new WitSqlRow(values.ToArray(), names.ToArray());
        }

        var resultValues = new List<WitSqlValue>();
        var resultNames = new List<string>();

        foreach (var item in selectList)
        {
            if (item.IsStar)
            {
                // table.* - expand all columns from that table
                foreach (var col in table.Columns)
                {
                    resultValues.Add(sourceRow[col.Name]);
                    resultNames.Add(col.Name);
                }
            }
            else if (item.Expression != null)
            {
                var value = evaluator.Evaluate(item.Expression, sourceRow);
                var name = item.Alias ?? GetSelectExpressionName(item.Expression);
                resultValues.Add(value);
                resultNames.Add(name);
            }
        }

        return new WitSqlRow(resultValues.ToArray(), resultNames.ToArray());
    }

    /// <summary>
    /// Builds the column schema for a SELECT result.
    /// </summary>
    private static IReadOnlyList<WitSqlColumnInfo> BuildSelectColumnSchema(
        IReadOnlyList<ClauseSelectItem>? selectList, 
        DefinitionTable table,
        string tableAlias)
    {
        var columns = table.Columns.Select(c => new WitSqlColumnInfo
        {
            Name = c.Name,
            Type = c.Type.ToSqlType(),
            IsNullable = c.Nullable,
            TableName = table.Name
        }).ToList();

        // Handle SELECT *
        if (selectList == null || selectList.Count == 0 ||
            (selectList.Count == 1 && selectList[0].IsStar && selectList[0].TableName == null))
        {
            return columns;
        }

        var schema = new List<WitSqlColumnInfo>();

        foreach (var item in selectList)
        {
            if (item.IsStar)
            {
                if (item.TableName is { } name && !name.Equals(tableAlias, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"Table '{name}' of '{name}.*' not found in FROM");

                schema.AddRange(columns);
            }
            else if (item.Expression != null)
            {
                var name = item.Alias ?? GetSelectExpressionName(item.Expression);
                var columnType = IteratorProject.InferColumnType(item.Expression, columns);
                schema.Add(new WitSqlColumnInfo
                {
                    Name = name,
                    Type = columnType,
                    IsNullable = true,
                    TableName = null
                });
            }
        }

        return schema;
    }

    /// <summary>
    /// Gets a name for an expression (for result column naming).
    /// </summary>
    private static string GetSelectExpressionName(WitSqlExpression expr)
    {
        return expr switch
        {
            WitSqlExpressionColumnRef col => col.ColumnName,
            WitSqlExpressionFunctionCall func => func.FunctionName,
            _ => "column"
        };
    }

    /// <summary>
    /// Applies ORDER BY to a list of rows.
    /// </summary>
    private List<WitSqlRow> ApplyOrderByToRows(
        List<WitSqlRow> rows, 
        IReadOnlyList<ClauseOrderByItem> orderBy,
        ExpressionEvaluator evaluator)
    {
        if (orderBy.Count == 0 || rows.Count <= 1)
            return rows;

        // Sort by first ORDER BY item
        var firstItem = orderBy[0];
        
        IOrderedEnumerable<WitSqlRow> sorted = firstItem.Descending
            ? rows.OrderByDescending(row => evaluator.Evaluate(firstItem.Expression, row))
            : rows.OrderBy(row => evaluator.Evaluate(firstItem.Expression, row));

        // Apply additional ORDER BY items
        for (int i = 1; i < orderBy.Count; i++)
        {
            var item = orderBy[i];
            sorted = item.Descending
                ? sorted.ThenByDescending(row => evaluator.Evaluate(item.Expression, row))
                : sorted.ThenBy(row => evaluator.Evaluate(item.Expression, row));
        }

        return sorted.ToList();
    }

    #endregion
}
