using OutWit.Database.Parser.Expressions;
using OutWit.Database.Parser.Schema.Clauses;
using OutWit.Database.Parser.Schema.TableSources;
using OutWit.Database.Parser.Statements;

namespace OutWit.Database.Schema;

/// <summary>
/// The tables that one statement speaks of, under the names it speaks of them by.
/// </summary>
internal sealed class SchemaRenameScope
{
    #region Fields

    private readonly List<(string Name, string? Table)> m_sources = [];
    private readonly HashSet<string> m_outputs = new(StringComparer.OrdinalIgnoreCase);

    #endregion

    #region Functions

    /// <summary>
    /// The scope a statement opens, or null for a node that opens none.
    /// </summary>
    /// <param name="node">The node that is entered.</param>
    /// <param name="isTable">Whether a name in a FROM is that of a table, not of a view or a CTE.</param>
    public static SchemaRenameScope? Of(object node, Func<string, bool> isTable)
    {
        var scope = new SchemaRenameScope();

        switch (node)
        {
            case WitSqlStatementSelect select:
                scope.AddSources(select.FromClause, isTable);
                scope.AddOutputs(select.SelectList);
                scope.IsCombined = select.SetOperations is { Count: > 0 };
                return scope;

            case WitSqlStatementInsert insert:
                scope.Target = insert.TableName;
                scope.Add(insert.TableName, null, isTable);
                return scope;

            case WitSqlStatementUpdate update:
                scope.Target = update.TableName;
                scope.Add(update.TableName, update.TableAlias, isTable);
                scope.AddSources(update.FromClause, isTable);
                return scope;

            case WitSqlStatementDelete delete:
                scope.Target = delete.TableName;
                scope.Add(delete.TableName, delete.TableAlias, isTable);
                scope.AddSources(delete.UsingClause, isTable);
                return scope;

            case WitSqlStatementMerge merge:
                scope.Target = merge.TargetTable;
                scope.Add(merge.TargetTable, merge.TargetAlias, isTable);

                if (merge.SourceTable is not null)
                    scope.Add(merge.SourceTable, merge.SourceAlias, isTable);
                else
                    scope.m_sources.Add((merge.SourceAlias ?? string.Empty, null));

                return scope;

            default:
                return null;
        }
    }

    /// <summary>
    /// The table behind a name, and whether the name is the table's own.
    /// </summary>
    /// <returns>False when this statement knows no such name; a null table is a query, a view or a CTE.</returns>
    public bool TryFind(string name, out string? table, out bool isOwnName)
    {
        foreach (var source in m_sources)
        {
            if (!source.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                continue;

            table = source.Table;
            isOwnName = table is not null && name.Equals(table, StringComparison.OrdinalIgnoreCase);
            return true;
        }

        table = null;
        isOwnName = false;
        return false;
    }

    /// <summary>
    /// Whether an ORDER BY means a column of the result by this name, not one of a table.
    /// </summary>
    public bool OrdersByOutput(string name) => IsOrdering && (IsCombined || m_outputs.Contains(name));

    private void AddSources(IReadOnlyList<TableSource>? sources, Func<string, bool> isTable)
    {
        foreach (var source in sources ?? [])
            AddSource(source, isTable);
    }

    private void AddSource(TableSource source, Func<string, bool> isTable)
    {
        switch (source)
        {
            case TableSourceSimple simple:
                Add(simple.TableName, simple.Alias, isTable);
                break;

            case TableSourceJoin join:
                AddSource(join.Left, isTable);
                AddSource(join.Right, isTable);
                break;

            case TableSourceLateral lateral:
                if (lateral.Left is not null)
                    AddSource(lateral.Left, isTable);

                m_sources.Add((lateral.Alias ?? string.Empty, null));
                break;

            default:
                m_sources.Add((source.Alias ?? string.Empty, null));
                break;
        }
    }

    private void Add(string table, string? alias, Func<string, bool> isTable)
    {
        m_sources.Add((alias ?? table, isTable(table) ? table : null));
    }

    private void AddOutputs(IReadOnlyList<ClauseSelectItem> items)
    {
        foreach (var item in items)
        {
            if ((item.Alias ?? (item.Expression as WitSqlExpressionColumnRef)?.ColumnName) is { } name)
                m_outputs.Add(name);
        }
    }

    #endregion

    #region Properties

    /// <summary>The tables of this statement; a null stands for something that is not one.</summary>
    public IEnumerable<string?> Tables => m_sources.Select(source => source.Table);

    /// <summary>The table the statement writes, or null for a query.</summary>
    public string? Target { get; private set; }

    /// <summary>Whether the statement is a UNION or the like, whose ORDER BY knows only its result.</summary>
    public bool IsCombined { get; private set; }

    /// <summary>Whether the walk is inside the ORDER BY of this statement.</summary>
    public bool IsOrdering { get; set; }

    #endregion
}
