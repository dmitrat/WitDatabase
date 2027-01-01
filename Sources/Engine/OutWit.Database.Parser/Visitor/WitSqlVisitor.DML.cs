using Antlr4.Runtime;
using OutWit.Database.Parser.Expressions;
using OutWit.Database.Parser.Generated;
using OutWit.Database.Parser.Schema.Clauses;
using OutWit.Database.Parser.Schema.MergeClauses;
using OutWit.Database.Parser.Schema.TableSources;
using OutWit.Database.Parser.Schema.Types;
using OutWit.Database.Parser.Statements;

namespace OutWit.Database.Parser.Visitor;

internal sealed partial class WitSqlVisitor
{
    #region Query Expression (SELECT with CTE/Set Operations)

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

        // Parse the first query term
        var queryTerm = context.queryTerm(0);
        WitSqlStatementSelect select;

        if (queryTerm.selectStatement() is { } selectCtx)
        {
            select = VisitSelectStatementWithCte(selectCtx, start, isRecursive, cteDefinitions);
        }
        else if (queryTerm.valuesQuery() is { } valuesCtx)
        {
            select = VisitValuesQuery(valuesCtx, start, isRecursive, cteDefinitions);
        }
        else
        {
            // Nested queryExpression in parentheses
            select = VisitQueryExpression(queryTerm.queryExpression(), start, isRecursive, cteDefinitions);
        }

        // Parse set operations (UNION, INTERSECT, EXCEPT)
        var setOperations = context.setOperation();
        if (setOperations.Length > 0)
        {
            var setOpList = new List<ClauseSetOperation>();

            for (int i = 0; i < setOperations.Length; i++)
            {
                var setOp = setOperations[i];
                var rightTerm = context.queryTerm(i + 1);

                WitSqlStatementSelect rightQuery;
                if (rightTerm.selectStatement() is { } rightSelectCtx)
                {
                    rightQuery = VisitSelectStatement(rightSelectCtx);
                }
                else if (rightTerm.valuesQuery() is { } rightValuesCtx)
                {
                    rightQuery = VisitValuesQuery(rightValuesCtx, rightValuesCtx.Start, false, null);
                }
                else
                {
                    rightQuery = VisitQueryExpression(rightTerm.queryExpression());
                }

                setOpList.Add(new ClauseSetOperation
                {
                    OperationType = ParseSetOperationType(setOp),
                    IsAll = setOp.ALL() != null,
                    RightQuery = rightQuery
                });
            }

            select.SetOperations = setOpList;
        }

        // ORDER BY and LIMIT are at queryExpression level
        if (context.orderByClause() is { } orderBy)
            select.OrderByClause = VisitOrderByClause(orderBy);
        if (context.limitClause() is { } limit)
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

        return select;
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

    #endregion

    #region SELECT Statement

    private WitSqlStatementSelect VisitSelectStatementWithCte(
        WitSqlParser.SelectStatementContext context,
        IToken start,
        bool isRecursive,
        List<ClauseCteDefinition>? cteDefinitions)
    {
        return new WitSqlStatementSelect
        {
            Line = start.Line,
            Column = start.Column,
            IsDistinct = context.DISTINCT() != null,
            // TOP n is SQL Server's spelling of a row limit, and it is mapped onto the limit the
            // engine already has rather than carried as a second concept. Nothing downstream needs
            // to learn two ways of saying the same thing.
            LimitCount = context.topClause() is { } top ? VisitExpression(top.expression()) : null,
            IsRecursive = isRecursive,
            CteDefinitions = cteDefinitions,
            SelectList = VisitSelectList(context.selectList()),
            FromClause = context.fromClause() is { } from ? VisitFromClause(from) : null,
            WhereClause = context.whereClause() is { } where ? VisitExpression(where.expression()) : null,
            GroupByClause = context.groupByClause() is { } groupBy
                ? groupBy.expression().Select(VisitExpression).ToList<WitSqlExpression>()
                : null,
            HavingClause = context.havingClause() is { } having ? VisitExpression(having.expression()) : null,
            ForClause = context.forClause() is { } forClause ? VisitForClause(forClause) : null
        };
    }

    private ClauseFor VisitForClause(WitSqlParser.ForClauseContext context)
    {
        var lockingType = context.UPDATE() != null ? LockingType.ForUpdate : LockingType.ForShare;
        var isNoWait = false;
        var isSkipLocked = false;

        foreach (var option in context.forClauseOption())
        {
            if (option.NOWAIT() != null)
                isNoWait = true;
            if (option.SKIP_() != null)
                isSkipLocked = true;
        }

        return new ClauseFor
        {
            LockingType = lockingType,
            IsNoWait = isNoWait,
            IsSkipLocked = isSkipLocked
        };
    }

    public override WitSqlStatementSelect VisitSelectStatement(WitSqlParser.SelectStatementContext context)
    {
        return VisitSelectStatementWithCte(context, context.Start, false, null);
    }

    /// <summary>
    /// <c>VALUES (1), (2)</c> - a query whose rows are written out rather than read.
    /// </summary>
    private WitSqlStatementSelect VisitValuesQuery(
        WitSqlParser.ValuesQueryContext context,
        IToken start,
        bool isRecursive,
        List<ClauseCteDefinition>? cteDefinitions)
    {
        var rows = context.valuesList().valueRow()
            .Select(row => (IReadOnlyList<WitSqlExpression>)row.expression()
                .Select(VisitExpression)
                .ToList())
            .ToList();

        return new WitSqlStatementSelect
        {
            Line = start.Line,
            Column = start.Column,
            IsRecursive = isRecursive,
            CteDefinitions = cteDefinitions,
            SelectList = [new ClauseSelectItem { IsStar = true }],
            ValuesRows = rows
        };
    }

    public override List<ClauseSelectItem> VisitSelectList(WitSqlParser.SelectListContext context)
    {
        return context.selectItem().Select(VisitSelectItem).ToList();
    }

    private ClauseSelectItem VisitSelectItem(WitSqlParser.SelectItemContext context)
    {
        return context switch
        {
            WitSqlParser.SelectAllContext => new ClauseSelectItem { IsStar = true },
            WitSqlParser.SelectTableAllContext tableAll => new ClauseSelectItem
            {
                IsStar = true,
                TableName = GetTableName(tableAll.tableName())
            },
            WitSqlParser.SelectExpressionContext expr => new ClauseSelectItem
            {
                Expression = VisitExpression(expr.expression()),
                Alias = GetAlias(expr.alias())
            },
            _ => throw new InvalidOperationException($"Unknown select item type: {context.GetType()}")
        };
    }

    public override List<TableSource> VisitFromClause(WitSqlParser.FromClauseContext context)
    {
        return context.tableSource().Select(VisitTableSource).ToList();
    }

    private TableSource VisitTableSource(WitSqlParser.TableSourceContext context)
    {
        return context switch
        {
            WitSqlParser.SimpleTableSourceContext simple => new TableSourceSimple
            {
                TableName = GetTableName(simple.tableName()),
                Alias = GetAlias(simple.alias())
            },
            WitSqlParser.JoinTableSourceContext join => new TableSourceJoin
            {
                Left = VisitTableSource(join.tableSource(0)),
                Right = VisitTableSource(join.tableSource(1)),
                JoinType = ParseJoinType(join.joinType()),
                OnCondition = join.expression() != null ? VisitExpression(join.expression()) : null,
                Alias = null
            },
            WitSqlParser.LateralTableSourceContext lat => new TableSourceLateral
            {
                Subquery = VisitQueryExpression(lat.queryExpression()),
                IsOuter = false,
                ColumnAliases = lat.derivedColumnList() is { } lateralNames
                    ? lateralNames.columnName().Select(GetColumnName).ToList()
                    : null,
                Alias = NormalizeIdentifier(lat.alias().GetText())
            },
            WitSqlParser.ApplyTableSourceContext app => new TableSourceLateral
            {
                Left = VisitTableSource(app.tableSource()),
                Subquery = VisitQueryExpression(app.queryExpression()),
                IsOuter = app.applyKind().OUTER() != null,
                ColumnAliases = app.derivedColumnList() is { } applyNames
                    ? applyNames.columnName().Select(GetColumnName).ToList()
                    : null,
                Alias = NormalizeIdentifier(app.alias().GetText())
            },
            WitSqlParser.SubqueryTableSourceContext sub => new TableSourceSubquery
            {
                Subquery = VisitQueryExpression(sub.queryExpression()),
                ColumnAliases = sub.derivedColumnList() is { } derived
                    ? derived.columnName().Select(GetColumnName).ToList()
                    : null,
                Alias = NormalizeIdentifier(sub.alias().GetText())
            },
            _ => throw new InvalidOperationException($"Unknown table source type: {context.GetType()}")
        };
    }

    private static JoinType ParseJoinType(WitSqlParser.JoinTypeContext context)
    {
        if (context.LEFT() != null) return JoinType.Left;
        if (context.RIGHT() != null) return JoinType.Right;
        if (context.FULL() != null) return JoinType.Full;
        if (context.CROSS() != null) return JoinType.Cross;
        return JoinType.Inner;
    }

    public override List<ClauseOrderByItem> VisitOrderByClause(WitSqlParser.OrderByClauseContext context)
    {
        return context.orderByItem().Select(item => new ClauseOrderByItem
        {
            Expression = VisitExpression(item.expression()),
            Descending = item.DESC() != null,
            NullsOrder = item.FIRST() != null ? NullsOrderType.First
                       : item.LAST() != null ? NullsOrderType.Last
                       : NullsOrderType.Default
        }).ToList();
    }

    #endregion

    #region INSERT Statement

    public override WitSqlStatementInsert VisitInsertStatement(WitSqlParser.InsertStatementContext context)
    {
        var columns = context.columnName()?.Select(c => GetColumnName(c)).ToList();

        List<List<WitSqlExpression>>? values = null;
        if (context.valuesList() is { } valuesList)
        {
            values = new List<List<WitSqlExpression>>();
            // Parse each row of values
            foreach (var valueRow in valuesList.valueRow())
            {
                var row = valueRow.expression().Select(VisitExpression).ToList<WitSqlExpression>();
                values.Add(row);
            }
        }
        else if (context.DEFAULT() != null)
        {
            // INSERT ... DEFAULT VALUES is one row that supplies no values. Representing it as a
            // single empty row rather than as a new flag means the executor needs no change at all:
            // BuildInsertRowWithAutoGenInfo already seeds every column with its default,
            // auto-increment or ROWVERSION and only then applies the supplied values, and its
            // positional loop is bounded by the value count, so an empty row applies nothing.
            values = [[]];
        }

        var conflictResolution = ConflictResolutionType.None;
        if (context.REPLACE() != null)
            conflictResolution = ConflictResolutionType.Replace;
        else if (context.IGNORE() != null)
            conflictResolution = ConflictResolutionType.Ignore;

        ClauseOnConflict? onConflict = null;
        if (context.onConflictClause() is { } onConflictCtx)
        {
            onConflict = VisitOnConflictClause(onConflictCtx);
        }

        return new WitSqlStatementInsert
        {
            Line = context.Start.Line,
            Column = context.Start.Column,
            TableName = GetTableName(context.tableName()),
            ColumnNames = columns,
            Values = values,
            SelectSource = context.selectStatement() is { } select ? VisitSelectStatement(select) : null,
            ReturningClause = context.returningClause() is { } returning
                ? VisitSelectList(returning.selectList())
                : null,
            ConflictResolution = conflictResolution,
            OnConflict = onConflict
        };
    }

    private ClauseOnConflict VisitOnConflictClause(WitSqlParser.OnConflictClauseContext context)
    {
        var conflictColumns = context.columnName()?.Select(c => GetColumnName(c)).ToList();
        var conflictAction = context.conflictAction();

        var actionType = conflictAction.NOTHING() != null
            ? ConflictActionType.Nothing
            : ConflictActionType.Update;

        List<ClauseSet>? updateClauses = null;
        WitSqlExpression? whereClause = null;

        if (actionType == ConflictActionType.Update)
        {
            updateClauses = conflictAction.setClause()
                .Select(s => new ClauseSet
                {
                    ColumnName = GetColumnName(s.columnName()),
                    Value = VisitExpression(s.expression())
                })
                .ToList();

            if (conflictAction.expression() is { } whereExpr)
            {
                whereClause = VisitExpression(whereExpr);
            }
        }

        return new ClauseOnConflict
        {
            ConflictColumns = conflictColumns,
            ActionType = actionType,
            UpdateClauses = updateClauses,
            WhereClause = whereClause
        };
    }

    #endregion

    #region UPDATE Statement

    public override WitSqlStatementUpdate VisitUpdateStatement(WitSqlParser.UpdateStatementContext context)
    {
        return new WitSqlStatementUpdate
        {
            Line = context.Start.Line,
            Column = context.Start.Column,
            TableName = GetTableName(context.tableName()),
            TableAlias = GetAlias(context.alias()),
            SetClauses = context.setClause().Select(s => new ClauseSet
            {
                ColumnName = GetColumnName(s.columnName()),
                Value = VisitExpression(s.expression())
            }).ToList(),
            FromClause = context.tableSource()?.Select(VisitTableSource).ToList(),
            WhereClause = context.whereClause() is { } where ? VisitExpression(where.expression()) : null,
            ReturningClause = context.returningClause() is { } returning
                ? VisitSelectList(returning.selectList())
                : null
        };
    }

    #endregion

    #region DELETE Statement

    public override WitSqlStatementDelete VisitDeleteStatement(WitSqlParser.DeleteStatementContext context)
    {
        return new WitSqlStatementDelete
        {
            Line = context.Start.Line,
            Column = context.Start.Column,
            TableName = GetTableName(context.tableName()),
            TableAlias = GetAlias(context.alias()),
            UsingClause = context.tableSource()?.Select(VisitTableSource).ToList(),
            WhereClause = context.whereClause() is { } where ? VisitExpression(where.expression()) : null,
            ReturningClause = context.returningClause() is { } returning
                ? VisitSelectList(returning.selectList())
                : null
        };
    }

    #endregion

    #region MERGE Statement

    public override WitSqlStatementMerge VisitMergeStatement(WitSqlParser.MergeStatementContext context)
    {
        // Both aliases are optional, so their position in context.alias() does not identify them:
        // with only the source aliased, `USING Source AS s` lands at index 0 and reading it as the
        // target's alias makes every unqualified reference resolve to the wrong table. Split them by
        // where they sit relative to USING instead.
        var usingTokenIndex = context.USING()?.Symbol.TokenIndex ?? int.MaxValue;

        string? targetAlias = null;
        string? sourceAlias = null;
        foreach (var alias in context.alias())
        {
            if (alias.Start.TokenIndex < usingTokenIndex)
                targetAlias = GetAlias(alias);
            else
                sourceAlias = GetAlias(alias);
        }

        var mergeSource = context.mergeSource();
        string? sourceTable = null;
        WitSqlStatementSelect? sourceSelect = null;

        if (mergeSource.tableName() is { } sourceTableCtx)
        {
            sourceTable = GetTableName(sourceTableCtx);
        }
        else if (mergeSource.selectStatement() is { } selectCtx)
        {
            sourceSelect = VisitSelectStatement(selectCtx);
        }

        var whenClauses = context.mergeClause().Select(VisitMergeClause).ToList();

        return new WitSqlStatementMerge
        {
            Line = context.Start.Line,
            Column = context.Start.Column,
            TargetTable = GetTableName(context.tableName()),
            TargetAlias = targetAlias,
            SourceTable = sourceTable,
            SourceSelect = sourceSelect,
            SourceAlias = sourceAlias,
            OnCondition = VisitExpression(context.expression()),
            WhenClauses = whenClauses
        };
    }

    private ClauseMergeWhen VisitMergeClause(WitSqlParser.MergeClauseContext context)
    {
        return context switch
        {
            WitSqlParser.MergeMatchedClauseContext matched => VisitMergeMatchedClause(matched),
            WitSqlParser.MergeNotMatchedClauseContext notMatched => VisitMergeNotMatchedClause(notMatched),
            _ => throw new InvalidOperationException($"Unknown merge clause type: {context.GetType()}")
        };
    }

    private ClauseMergeWhen VisitMergeMatchedClause(WitSqlParser.MergeMatchedClauseContext context)
    {
        var updateClause = context.mergeUpdateClause();
        var isDelete = updateClause.DELETE() != null;

        List<ClauseSet>? setClauses = null;
        if (!isDelete)
        {
            setClauses = updateClause.mergeSetClause()
                .Select(s =>
                {
                    var colRef = s.columnRef();
                    var colName = colRef switch
                    {
                        WitSqlParser.SimpleColumnRefContext simple => GetColumnName(simple.columnName()),
                        WitSqlParser.ExcludedColumnRefContext excluded => GetColumnName(excluded.columnName()),
                        _ => NormalizeIdentifier(colRef.GetText())
                    };
                    var tableName = colRef is WitSqlParser.SimpleColumnRefContext simpleRef && simpleRef.tableName() != null
                        ? GetTableName(simpleRef.tableName())
                        : null;

                    return new ClauseSet
                    {
                        ColumnName = tableName != null ? $"{tableName}.{colName}" : colName,
                        Value = VisitExpression(s.expression())
                    };
                })
                .ToList();
        }

        return new ClauseMergeWhen
        {
            IsMatched = true,
            Condition = context.expression() is { } condExpr ? VisitExpression(condExpr) : null,
            ActionType = isDelete ? MergeActionType.Delete : MergeActionType.Update,
            SetClauses = setClauses
        };
    }

    private ClauseMergeWhen VisitMergeNotMatchedClause(WitSqlParser.MergeNotMatchedClauseContext context)
    {
        var insertClause = context.mergeInsertClause();
        var columns = insertClause.columnName()?.Select(c => GetColumnName(c)).ToList();
        var values = insertClause.expression().Select(VisitExpression).ToList<WitSqlExpression>();

        return new ClauseMergeWhen
        {
            IsMatched = false,
            Condition = context.expression() is { } condExpr ? VisitExpression(condExpr) : null,
            ActionType = MergeActionType.Insert,
            InsertColumns = columns,
            InsertValues = values
        };
    }

    #endregion
}
