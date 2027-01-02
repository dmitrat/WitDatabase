using OutWit.Database.Context;
using OutWit.Database.Interfaces;
using OutWit.Database.Iterators;
using OutWit.Database.Model;
using OutWit.Database.Parser.Schema.Clauses;
using OutWit.Database.Parser.Statements;
using OutWit.Database.Sql;

namespace OutWit.Database.Query;

/// <summary>
/// CTE (Common Table Expression) handling for QueryPlanner.
/// </summary>
public sealed partial class QueryPlanner
{
    #region CTE Scope

    /// <summary>
    /// Plans a query with the names of a scope in force, and sees to it that they are when it is read.
    /// </summary>
    /// <param name="scope">The scope, or null for a query that stands in none.</param>
    /// <param name="plan">Plans the query.</param>
    private IResultIterator PlanInScope(ContextCteScope? scope, Func<IResultIterator> plan)
    {
        var reader = m_context.Ctes;
        m_context.Ctes = scope;

        try
        {
            return new IteratorCteScope(plan(), m_context, scope);
        }
        finally
        {
            m_context.Ctes = reader;
        }
    }

    private ContextCteScope CreateCteScope(WitSqlStatementSelect select) =>
        new(select.CteDefinitions!, select.IsRecursive, m_context.Ctes, m_context.Outer);

    /// <summary>
    /// Says whether a name stands for a query of a <c>WITH</c> clause here. What is known about the table of
    /// that name has nothing to do with the query then.
    /// </summary>
    private bool IsCte(string name) => m_context.Ctes?.Find(name) != null;

    #endregion

    #region CTE Iterator Creation

    /// <summary>
    /// Gives the rows of a query of a <c>WITH</c> clause, which is read once, when it is first asked for.
    /// </summary>
    /// <param name="scope">The scope that holds the name.</param>
    /// <param name="name">The name of the query.</param>
    /// <param name="alias">What the reader calls it.</param>
    private IResultIterator CreateCteIterator(ContextCteScope scope, string name, string alias)
    {
        var rows = scope.RowsOf(name) ?? ReadCte(scope, scope.DefinitionOf(name));

        return WrapWithAlias(new IteratorInMemory(rows.Rows, rows.Schema), alias);
    }

    private CteCacheEntry ReadCte(ContextCteScope scope, ClauseCteDefinition cte)
    {
        scope.BeginReading(cte.Name);

        var reader = m_context.Ctes;
        var readerRows = m_context.Outer;

        m_context.Ctes = scope;
        m_context.Outer = scope.Outer;

        CteCacheEntry? result = null;

        try
        {
            result = scope.IsRecursive && SubqueryReferences.Reads(cte.Query, cte.Name)
                ? ReadRecursiveCte(scope, cte)
                : ReadToTheEnd(Plan(cte.Query), cte.ColumnNames);

            return result;
        }
        finally
        {
            m_context.Ctes = reader;
            m_context.Outer = readerRows;
            scope.EndReading(cte.Name, result);
        }
    }

    private static CteCacheEntry ReadToTheEnd(IResultIterator iterator, IReadOnlyList<string>? names = null)
    {
        using (iterator)
        {
            iterator.Open();

            var rows = new List<WitSqlRow>();
            while (iterator.MoveNext())
                rows.Add(RenameRowColumns(iterator.Current, names));

            // Asked for after opening: a VALUES query knows its types only then
            return new CteCacheEntry { Rows = rows, Schema = RenameSchemaColumns(iterator.Schema, names) };
        }
    }

    #endregion

    #region CTE Helper Methods

    private static WitSqlRow RenameRowColumns(WitSqlRow row, IReadOnlyList<string>? newNames)
    {
        if (newNames == null || newNames.Count == 0)
            return row;

        var names = new string[row.ColumnCount];
        for (int i = 0; i < row.ColumnCount; i++)
        {
            names[i] = i < newNames.Count ? newNames[i] : row.ColumnNames[i];
        }

        return new WitSqlRow(row.Values.ToArray(), names);
    }

    private static IReadOnlyList<WitSqlColumnInfo> RenameSchemaColumns(
        IReadOnlyList<WitSqlColumnInfo> schema,
        IReadOnlyList<string>? newNames)
    {
        if (newNames == null || newNames.Count == 0)
            return schema;

        var result = new List<WitSqlColumnInfo>(schema.Count);

        for (int i = 0; i < schema.Count; i++)
        {
            var newName = i < newNames.Count ? newNames[i] : schema[i].Name;
            result.Add(new WitSqlColumnInfo
            {
                Name = newName,
                Type = schema[i].Type,
                IsNullable = schema[i].IsNullable,
                TableName = schema[i].TableName
            });
        }

        return result;
    }

    #endregion
}
