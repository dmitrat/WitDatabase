using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;

namespace OutWit.Database.EntityFramework.Query;

/// <summary>
/// Translates expressions of a query to SQL, with <c>LEAST</c> and <c>GREATEST</c> for the least and the greatest
/// of several values of one row.
/// </summary>
/// <remarks>
/// EF Core takes <c>Math.Min</c>, <c>Math.Max</c>, <c>EF.Functions.Least</c> and <c>EF.Functions.Greatest</c> to this
/// class and not to the translators of methods, so a translator of these never hears of them.
/// </remarks>
public sealed class WitSqlTranslatingExpressionVisitor : RelationalSqlTranslatingExpressionVisitor
{
    #region Constants

    private const string LEAST = "LEAST";

    private const string GREATEST = "GREATEST";

    #endregion

    #region Fields

    private readonly ISqlExpressionFactory m_sqlExpressionFactory;

    #endregion

    #region Constructors

    /// <summary>
    /// Initializes a new instance of the <see cref="WitSqlTranslatingExpressionVisitor"/> class.
    /// </summary>
    /// <param name="dependencies">The services the translation needs.</param>
    /// <param name="queryCompilationContext">The query that is compiled.</param>
    /// <param name="queryableMethodTranslatingExpressionVisitor">The visitor that translates its subqueries.</param>
    public WitSqlTranslatingExpressionVisitor(
        RelationalSqlTranslatingExpressionVisitorDependencies dependencies,
        QueryCompilationContext queryCompilationContext,
        QueryableMethodTranslatingExpressionVisitor queryableMethodTranslatingExpressionVisitor)
        : base(dependencies, queryCompilationContext, queryableMethodTranslatingExpressionVisitor)
    {
        m_sqlExpressionFactory = dependencies.SqlExpressionFactory;
    }

    #endregion

    #region Translation

    /// <inheritdoc/>
    public override SqlExpression? GenerateLeast(IReadOnlyList<SqlExpression> expressions, Type resultType)
    {
        return OfOneRow(LEAST, expressions, resultType);
    }

    /// <inheritdoc/>
    public override SqlExpression? GenerateGreatest(IReadOnlyList<SqlExpression> expressions, Type resultType)
    {
        return OfOneRow(GREATEST, expressions, resultType);
    }

    #endregion

    #region Tools

    private SqlExpression OfOneRow(string function, IReadOnlyList<SqlExpression> expressions, Type resultType)
    {
        // NULL if one of the values is
        return m_sqlExpressionFactory.Function(
            function,
            expressions,
            nullable: true,
            argumentsPropagateNullability: Enumerable.Repeat(true, expressions.Count),
            resultType,
            ExpressionExtensions.InferTypeMapping(expressions));
    }

    #endregion
}
