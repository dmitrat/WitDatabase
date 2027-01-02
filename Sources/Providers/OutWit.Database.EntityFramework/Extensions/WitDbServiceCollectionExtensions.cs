using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Conventions.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore.Update;
using Microsoft.Extensions.DependencyInjection;
using OutWit.Database.EntityFramework.Diagnostics;
using OutWit.Database.EntityFramework.Infrastructure;
using OutWit.Database.EntityFramework.Metadata;
using OutWit.Database.EntityFramework.Migrations;
using OutWit.Database.EntityFramework.Query;
using OutWit.Database.EntityFramework.Storage;
using OutWit.Database.EntityFramework.Update;

namespace OutWit.Database.EntityFramework.Extensions;

/// <summary>
/// Extension methods for <see cref="IServiceCollection"/> to add WitDatabase Entity Framework services.
/// </summary>
public static class WitDbServiceCollectionExtensions
{
    #region Extension Methods

    /// <summary>
    /// Adds the services required by the WitDatabase database provider for Entity Framework Core.
    /// </summary>
    /// <param name="services">The service collection to add services to.</param>
    /// <returns>The same service collection for method chaining.</returns>
    public static IServiceCollection AddEntityFrameworkWitDb(this IServiceCollection services)
    {
        var builder = new EntityFrameworkRelationalServicesBuilder(services);

        builder
            // Core infrastructure
            .TryAdd<LoggingDefinitions, WitLoggingDefinitions>()
            .TryAdd<IDatabaseProvider, WitDatabaseProvider>()

            // Model building conventions. Mandatory for a relational provider: without it EF Core
            // uses the core ProviderConventionSetBuilder and the whole relational convention set is
            // missing, which (among much else) makes default table names come from the entity CLR
            // type instead of the DbSet property. See WitConventionSetBuilder.
            .TryAdd<IProviderConventionSetBuilder, WitConventionSetBuilder>()

            // Connection and type mapping
            .TryAdd<IRelationalTypeMappingSource, WitTypeMappingSource>()
            .TryAdd<ISqlGenerationHelper, WitSqlGenerationHelper>()
            .TryAdd<IRelationalConnection, WitRelationalConnection>()
            
            // Query generation
            .TryAdd<IQuerySqlGeneratorFactory, WitQuerySqlGeneratorFactory>()
            .TryAdd<IRelationalSqlTranslatingExpressionVisitorFactory, WitSqlTranslatingExpressionVisitorFactory>()
            .TryAdd<IMethodCallTranslatorProvider, WitMethodCallTranslatorProvider>()
            .TryAdd<IMemberTranslatorProvider, WitMemberTranslatorProvider>()
            
            // Update pipeline
            .TryAdd<IUpdateSqlGenerator, WitUpdateSqlGenerator>()
            .TryAdd<IModificationCommandBatchFactory, WitModificationCommandBatchFactory>()
            
            // Model building and validation
            .TryAdd<IRelationalAnnotationProvider, WitAnnotationProvider>()
            .TryAdd<IModelValidator, WitModelValidator>()
            
            // Migrations. IMigrationsModelDiffer and IModelRuntimeInitializer are deliberately NOT
            // overridden: the stock relational implementations are correct once the convention set
            // builder above is registered, and the previous overrides masked the resulting failures
            // by returning an empty operation list (KnownIssues #1a).
            .TryAdd<IMigrationsSqlGenerator, WitMigrationsSqlGenerator>()
            .TryAdd<IHistoryRepository, WitHistoryRepository>()

            // Database creation
            .TryAdd<IRelationalDatabaseCreator, WitDatabaseCreator>();

        // Add all core services that EF Core provides by default
        builder.TryAddCoreServices();

        return services;
    }

    #endregion
}
