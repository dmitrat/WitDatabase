using System.Collections;
using System.Reflection;
using OutWit.Common.Abstract;
using OutWit.Database.Definitions;
using OutWit.Database.Parser.Expressions;
using OutWit.Database.Parser.Schema.Clauses;
using OutWit.Database.Parser.Schema.MergeClauses;
using OutWit.Database.Parser.Schema.TableSources;
using OutWit.Database.Parser.Statements;

namespace OutWit.Database.Schema;

/// <summary>
/// Carries a rename through one stored expression or statement.
/// </summary>
/// <remarks>
/// <para>
/// It changes a copy of the tree. A reference is renamed when the statement around it says that it reads
/// the renamed table: by the table's name or alias, by <c>NEW</c> and <c>OLD</c> in a trigger, or, for a
/// name that stands alone, because the table is the nearest one that has such a column.
/// </para>
/// <para>
/// A column a query gives back keeps its name: <c>SELECT A FROM T</c> becomes <c>SELECT B AS A FROM T</c>,
/// so that whoever reads the view still finds it, as in PostgreSQL.
/// </para>
/// </remarks>
internal sealed class SchemaRenameWalker
{
    #region Constants

    private const int MAX_DEPTH = 64;

    #endregion

    #region Static Fields

    private static readonly Dictionary<Type, PropertyInfo[]> m_properties = new();

    #endregion

    #region Fields

    private readonly SchemaRename m_rename;
    private readonly Func<string, DefinitionTable?> m_tableOf;
    private readonly string? m_rowTable;
    private readonly List<SchemaRenameScope> m_scopes = [];
    private readonly HashSet<string> m_queryNames = new(StringComparer.OrdinalIgnoreCase);

    #endregion

    #region Constructors

    /// <param name="rename">What gets which name.</param>
    /// <param name="tableOf">Finds a table as it was before the rename.</param>
    /// <param name="rowTable">The table whose row the tree is asked about, if it is: that of a CHECK or of a trigger.</param>
    public SchemaRenameWalker(SchemaRename rename, Func<string, DefinitionTable?> tableOf, string? rowTable)
    {
        m_rename = rename;
        m_tableOf = tableOf;
        m_rowTable = rowTable;
    }

    #endregion

    #region Functions

    /// <summary>
    /// The tree with the new name in it; the one given is left alone.
    /// </summary>
    public TNode Rename<TNode>(TNode root)
        where TNode : ModelBase
    {
        var copy = (TNode)root.Clone();

        CollectQueryNames(copy, 0);
        Visit(copy, 0);

        return copy;
    }

    #endregion

    #region Walking

    private void CollectQueryNames(ModelBase node, int depth)
    {
        if (depth > MAX_DEPTH)
            return;

        if (node is ClauseCteDefinition cte)
            m_queryNames.Add(cte.Name);

        foreach (var child in PropertiesOf(node.GetType()).SelectMany(property => Flatten(property.GetValue(node))))
            CollectQueryNames(child, depth + 1);
    }

    private void Visit(ModelBase node, int depth)
    {
        if (depth > MAX_DEPTH)
            return;

        var scope = SchemaRenameScope.Of(node, IsTable);
        if (scope is not null)
            m_scopes.Add(scope);

        var output = (node as ClauseSelectItem)?.Expression is WitSqlExpressionColumnRef column ? column.ColumnName : null;

        foreach (var property in PropertiesOf(node.GetType()))
        {
            if (scope is not null)
                scope.IsOrdering = property.Name == nameof(WitSqlStatementSelect.OrderByClause);

            foreach (var child in Flatten(property.GetValue(node)))
                Visit(child, depth + 1);
        }

        if (scope is not null)
            scope.IsOrdering = false;

        RenameIn(node, output);

        if (scope is not null)
            m_scopes.RemoveAt(m_scopes.Count - 1);
    }

    private static IEnumerable<ModelBase> Flatten(object? value)
    {
        switch (value)
        {
            case ModelBase node:
                yield return node;
                break;

            case IEnumerable sequence and not string:
                foreach (var item in sequence)
                {
                    foreach (var node in Flatten(item))
                        yield return node;
                }

                break;
        }
    }

    #endregion

    #region Renaming

    private void RenameIn(ModelBase node, string? output)
    {
        switch (node)
        {
            case WitSqlExpressionColumnRef column:
                RenameReference(column);
                break;

            case ClauseSelectItem item:
                RenameSelectItem(item, output);
                break;

            case TableSourceSimple source when IsTable(source.TableName):
                Set(source, nameof(source.TableName), m_rename.TableName(source.TableName));
                break;

            case WitSqlStatementInsert insert:
                RenameColumns(insert, nameof(insert.ColumnNames), insert.ColumnNames, insert.TableName);

                if (insert.OnConflict is { } conflict)
                {
                    RenameColumns(conflict, nameof(conflict.ConflictColumns), conflict.ConflictColumns, insert.TableName);
                    RenameAssignments(conflict.UpdateClauses, insert.TableName);
                }

                Set(insert, nameof(insert.TableName), m_rename.TableName(insert.TableName));
                break;

            case WitSqlStatementUpdate update:
                RenameAssignments(update.SetClauses, update.TableName);
                Set(update, nameof(update.TableName), m_rename.TableName(update.TableName));
                break;

            case WitSqlStatementDelete delete:
                Set(delete, nameof(delete.TableName), m_rename.TableName(delete.TableName));
                break;

            case WitSqlStatementTruncate truncate:
                Set(truncate, nameof(truncate.TableName), m_rename.TableName(truncate.TableName));
                break;

            case WitSqlStatementMerge merge:
                RenameMerge(merge);
                break;
        }
    }

    private void RenameReference(WitSqlExpressionColumnRef column)
    {
        var table = TableOf(column, out var isOwnName);
        if (table is null)
            return;

        Set(column, nameof(column.ColumnName), m_rename.ColumnName(table, column.ColumnName));

        if (isOwnName)
            Set(column, nameof(column.TableName), m_rename.TableName(column.TableName!));
    }

    private void RenameSelectItem(ClauseSelectItem item, string? output)
    {
        if (item.TableName is { } name && TryFind(name, out _, out var isOwnName) && isOwnName)
            Set(item, nameof(item.TableName), m_rename.TableName(name));

        // What the query gives back keeps its name
        if (item.Alias is null && output is not null
            && item.Expression is WitSqlExpressionColumnRef column && column.ColumnName != output)
        {
            Set(item, nameof(item.Alias), output);
        }
    }

    private void RenameMerge(WitSqlStatementMerge merge)
    {
        foreach (var clause in merge.WhenClauses)
        {
            RenameAssignments(clause.SetClauses, merge.TargetTable);
            RenameColumns(clause, nameof(ClauseMergeWhen.InsertColumns), clause.InsertColumns, merge.TargetTable);
        }

        Set(merge, nameof(merge.TargetTable), m_rename.TableName(merge.TargetTable));

        if (merge.SourceTable is not null && IsTable(merge.SourceTable))
            Set(merge, nameof(merge.SourceTable), m_rename.TableName(merge.SourceTable));
    }

    private void RenameAssignments(IReadOnlyList<ClauseSet>? assignments, string table)
    {
        foreach (var assignment in assignments ?? [])
            Set(assignment, nameof(assignment.ColumnName), m_rename.ColumnName(table, assignment.ColumnName));
    }

    private void RenameColumns(ModelBase node, string property, IReadOnlyList<string>? columns, string table)
    {
        if (columns is not null)
            Set(node, property, m_rename.ColumnNames(table, columns));
    }

    #endregion

    #region Resolving

    private bool IsTable(string name) => !m_queryNames.Contains(name) && m_tableOf(name) is not null;

    /// <summary>
    /// The table a reference reads, or null when that is not a table or cannot be told.
    /// </summary>
    private string? TableOf(WitSqlExpressionColumnRef column, out bool isOwnName)
    {
        isOwnName = false;

        if (column.IsExcluded)
            return m_scopes.LastOrDefault(scope => scope.Target is not null)?.Target;

        if (column.TableName is { } name)
        {
            if (TryFind(name, out var table, out isOwnName))
                return table;

            if (m_rowTable is null)
                return null;

            isOwnName = name.Equals(m_rowTable, StringComparison.OrdinalIgnoreCase);

            return isOwnName || IsRowName(name) ? m_rowTable : null;
        }

        for (int i = m_scopes.Count - 1; i >= 0; i--)
        {
            var scope = m_scopes[i];

            if (scope.OrdersByOutput(column.ColumnName))
                return null;

            var table = scope.Tables.FirstOrDefault(
                candidate => candidate is not null && m_tableOf(candidate)?.GetColumn(column.ColumnName) is not null);

            if (table is not null)
                return table;

            // A query, a view or a CTE may have a column of this name, and is the nearer one
            if (scope.Tables.Contains(null))
                return null;
        }

        return m_rowTable;
    }

    private bool TryFind(string name, out string? table, out bool isOwnName)
    {
        for (int i = m_scopes.Count - 1; i >= 0; i--)
        {
            if (m_scopes[i].TryFind(name, out table, out isOwnName))
                return true;
        }

        table = null;
        isOwnName = false;
        return false;
    }

    private static bool IsRowName(string name)
    {
        return name.Equals("NEW", StringComparison.OrdinalIgnoreCase)
            || name.Equals("OLD", StringComparison.OrdinalIgnoreCase);
    }

    #endregion

    #region Reflection

    private static void Set(ModelBase node, string property, object? value)
    {
        node.GetType().GetProperty(property)!.SetValue(node, value);
    }

    private static PropertyInfo[] PropertiesOf(Type type)
    {
        lock (m_properties)
        {
            if (m_properties.TryGetValue(type, out var known))
                return known;

            var properties = type
                .GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(property => property.CanRead && property.GetIndexParameters().Length == 0)
                .Where(property => property.PropertyType != typeof(string))
                .Where(property => typeof(ModelBase).IsAssignableFrom(property.PropertyType)
                                   || typeof(IEnumerable).IsAssignableFrom(property.PropertyType))
                .ToArray();

            m_properties[type] = properties;
            return properties;
        }
    }

    #endregion
}
