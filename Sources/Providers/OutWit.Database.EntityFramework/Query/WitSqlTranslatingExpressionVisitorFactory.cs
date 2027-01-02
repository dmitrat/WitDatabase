using Microsoft.EntityFrameworkCore.Query;

namespace OutWit.Database.EntityFramework.Query;

/// <summary>
/// Factory for creating <see cref="WitSqlTranslatingExpressionVisitor"/> instances.
/// </summary>
public sealed class WitSqlTranslatingExpressionVisitorFactory : IRelationalSqlTranslatingExpressionVisitorFactory
{
    #region Fields

    private readonly RelationalSqlTranslatingExpressionVisitorDependencies m_dependencies;

    #endregion

    #region Constructors

    /// <summary>
    /// Initializes a new instance of the <see cref="WitSqlTranslatingExpressionVisitorFactory"/> class.
    /// </summary>
    /// <param name="dependencies">The services the translation needs.</param>
    public WitSqlTranslatingExpressionVisitorFactory(RelationalSqlTranslatingExpressionVisitorDependencies dependencies)
    {
        m_dependencies = dependencies;
    }

    #endregion

    #region Factory Methods

    /// <inheritdoc/>
    public RelationalSqlTranslatingExpressionVisitor Create(
        QueryCompilationContext queryCompilationContext,
        QueryableMethodTranslatingExpressionVisitor queryableMethodTranslatingExpressionVisitor)
    {
        return new WitSqlTranslatingExpressionVisitor(
            m_dependencies,
            queryCompilationContext,
            queryableMethodTranslatingExpressionVisitor);
    }

    #endregion
}
