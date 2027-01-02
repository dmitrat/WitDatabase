using OutWit.Database.Context;
using OutWit.Database.Expressions;
using OutWit.Database.Interfaces;
using OutWit.Database.Parser.Expressions;
using OutWit.Database.Parser.Schema.Clauses;
using OutWit.Database.Parser.Schema.Types;
using OutWit.Database.Sql;
using OutWit.Database.Types;
using OutWit.Database.Values;

namespace OutWit.Database.Iterators;

/// <summary>
/// Iterator that projects columns from source rows based on a SELECT list.
/// Evaluates expressions for each selected column.
/// </summary>
public sealed class IteratorProject : IteratorBase
{
    #region Fields

    private readonly IResultIterator m_source;
    private readonly IReadOnlyList<ClauseSelectItem> m_selectList;
    private readonly ExpressionEvaluator m_evaluator;
    private readonly IReadOnlyList<WitSqlColumnInfo> m_schema;
    private WitSqlRow m_current;

    #endregion

    #region Constructors

    /// <summary>
    /// Creates a new projection iterator.
    /// </summary>
    /// <param name="source">The source iterator.</param>
    /// <param name="selectList">The SELECT list defining columns to project.</param>
    /// <param name="context">The execution context.</param>
    public IteratorProject(IResultIterator source, IReadOnlyList<ClauseSelectItem> selectList, ContextExecution context)
    {
        m_source = source;
        m_selectList = selectList;
        m_evaluator = new ExpressionEvaluator(context);
        m_schema = BuildSchema(selectList, source.Schema);
    }

    #endregion

    #region Functions

    private static List<WitSqlColumnInfo> BuildSchema(IReadOnlyList<ClauseSelectItem> selectList, IReadOnlyList<WitSqlColumnInfo> sourceSchema)
    {
        var schema = new List<WitSqlColumnInfo>(selectList.Count);
        for (int i = 0; i < selectList.Count; i++)
        {
            var item = selectList[i];
            var name = item.Alias ?? GetColumnName(item.Expression, i);
            var type = ExpressionTypes.Of(item.Expression, sourceSchema);
            var isNullable = InferNullability(item.Expression, sourceSchema);
            var tableName = GetTableName(item.Expression, sourceSchema);
            schema.Add(new WitSqlColumnInfo 
            { 
                Name = name, 
                Type = type,
                IsNullable = isNullable,
                TableName = tableName
            });
        }
        return schema;
    }

    private static string GetColumnName(WitSqlExpression? expression, int index)
    {
        return expression switch
        {
            WitSqlExpressionColumnRef col => col.ColumnName,
            _ => $"column{index}"
        };
    }

    private static string? GetTableName(WitSqlExpression? expression, IReadOnlyList<WitSqlColumnInfo> sourceSchema)
    {
        if (expression is WitSqlExpressionColumnRef colRef)
        {
            // If table is specified in the expression, use it
            if (!string.IsNullOrEmpty(colRef.TableName))
                return colRef.TableName;
            
            // Otherwise, try to find it in source schema
            var sourceCol = ExpressionTypes.FindColumn(colRef.ColumnName, sourceSchema);
            return sourceCol?.TableName;
        }
        return null;
    }

    private static bool InferNullability(WitSqlExpression? expression, IReadOnlyList<WitSqlColumnInfo> sourceSchema)
    {
        return expression switch
        {
            WitSqlExpressionColumnRef colRef => ExpressionTypes.FindColumn(colRef.ColumnName, sourceSchema, colRef.TableName)?.IsNullable ?? true,
            WitSqlExpressionLiteral { Type: LiteralType.Null } => true,
            _ => true // Conservative default
        };
    }

    #endregion

    #region IResultIterator

    /// <inheritdoc/>
    public override void Open()
    {
        base.Open();
        m_source.Open();
    }

    /// <inheritdoc/>
    public override bool MoveNext()
    {
        if (!m_source.MoveNext())
            return false;

        var values = new WitSqlValue[m_selectList.Count];
        var names = new string[m_selectList.Count];

        for (int i = 0; i < m_selectList.Count; i++)
        {
            var item = m_selectList[i];
            values[i] = item.Expression != null
                ? m_evaluator.Evaluate(item.Expression, m_source.Current)
                : WitSqlValue.Null;
            names[i] = m_schema[i].Name;
        }

        m_current = new WitSqlRow(values, names);
        return true;
    }

    /// <inheritdoc/>
    public override void Reset()
    {
        base.Reset();
        m_source.Reset();
        m_current = default;
    }

    #endregion

    #region IDisposable

    /// <inheritdoc/>
    public override void Dispose()
    {
        m_source.Dispose();
    }

    #endregion

    #region Properties
    
    /// <inheritdoc/>
    public override IReadOnlyList<WitSqlColumnInfo> Schema => m_schema;

    /// <inheritdoc/>
    public override WitSqlRow Current => m_current;

    #endregion
}