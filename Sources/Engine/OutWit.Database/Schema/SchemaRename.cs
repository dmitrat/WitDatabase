using OutWit.Common.Utils;
using OutWit.Database.Definitions;
using OutWit.Database.Parser.Expressions;
using OutWit.Database.Parser.Statements;

namespace OutWit.Database.Schema;

/// <summary>
/// A new name of a table or of a column, and what carries it to every definition that says the old one.
/// </summary>
/// <remarks>
/// In 15.1.0 and before only the table or the column itself got the name. The primary key, the unique
/// constraints, the indexes, the foreign keys of this table and of others, the conditions and the
/// triggers went on with the old one: a table whose key column was renamed took no more rows, and a
/// renamed table lost its triggers and the protection of the rows that refer to it.
/// </remarks>
internal sealed class SchemaRename
{
    #region Fields

    private readonly string m_table;
    private readonly string? m_column;
    private readonly string m_newName;
    private readonly Func<string, DefinitionTable?> m_tableOf;

    #endregion

    #region Constructors

    /// <param name="table">The table that is renamed, or whose column is.</param>
    /// <param name="column">The column that is renamed, or null for the table.</param>
    /// <param name="newName">The new name.</param>
    /// <param name="tableOf">Finds a table as it was before the rename.</param>
    public SchemaRename(string table, string? column, string newName, Func<string, DefinitionTable?> tableOf)
    {
        m_table = table;
        m_column = column;
        m_newName = newName;
        m_tableOf = tableOf;
    }

    #endregion

    #region Names

    public string TableName(string table)
    {
        return m_column is null && Same(table, m_table) ? m_newName : table;
    }

    public string ColumnName(string table, string column)
    {
        return m_column is not null && Same(table, m_table) && Same(column, m_column) ? m_newName : column;
    }

    public IReadOnlyList<string> ColumnNames(string table, IReadOnlyList<string> columns)
    {
        return columns.Select(column => ColumnName(table, column)).ToList();
    }

    private static bool Same(string left, string right) => left.Equals(right, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether a text stored before 9.0.0 may say the old name. One that does not is left as it is, a tree
    /// or not.
    /// </summary>
    private bool IsIn(string? text)
    {
        return text is not null && text.Contains(m_column ?? m_table, StringComparison.OrdinalIgnoreCase);
    }

    #endregion

    #region Definitions

    public DefinitionTable In(DefinitionTable table)
    {
        var columns = table.Columns.Select(column => In(column, table.Name)).ToList();
        var foreignKeys = table.ForeignKeys?.Select(key => In(key, table.Name)).ToList();
        var constraints = table.NamedConstraints?.Select(constraint => In(constraint, table.Name)).ToList();
        var unique = table.UniqueConstraints?.Select(names => ColumnNames(table.Name, names)).ToList();
        var primaryKey = table.PrimaryKey is null ? null : ColumnNames(table.Name, table.PrimaryKey);

        var renamed = table
            .With(x => x.Name, TableName(table.Name))
            .With(x => x.Columns, columns)
            .With(x => x.PrimaryKey, primaryKey)
            .With(x => x.ForeignKeys, foreignKeys)
            .With(x => x.NamedConstraints, constraints)
            .With(x => x.UniqueConstraints, unique);

        if (table.Checks is null && !(table.CheckExpressions ?? []).Any(IsIn))
            return renamed;

        var checks = table.ResolveChecks().Select(check => In(check, table.Name)!).ToList();

        return renamed
            .With(x => x.Checks, checks)
            .With(x => x.CheckExpressions, null);
    }

    public DefinitionIndex In(DefinitionIndex index)
    {
        var table = index.TableName;

        var renamed = index
            .With(x => x.TableName, TableName(table))
            .With(x => x.Columns, ColumnNames(table, index.Columns))
            .With(x => x.IncludeColumns, index.IncludeColumns is null ? null : ColumnNames(table, index.IncludeColumns));

        if (index.Where is not null || IsIn(index.WhereExpression))
        {
            renamed = renamed
                .With(x => x.Where, In(index.ResolveWhere(), table))
                .With(x => x.WhereExpression, null);
        }

        if (!index.HasExpressions)
            return renamed;

        var expressions = index.Columns
            .Select((_, i) => In(index.ResolveColumnExpression(i), table))
            .ToList();

        return renamed
            .With(x => x.Expressions, expressions)
            .With(x => x.ExpressionColumns, null);
    }

    public DefinitionTrigger In(DefinitionTrigger trigger)
    {
        var table = trigger.TableName;

        var renamed = trigger
            .With(x => x.TableName, TableName(table))
            .With(x => x.UpdateColumns, trigger.UpdateColumns is null ? null : ColumnNames(table, trigger.UpdateColumns));

        if (trigger.When is not null || IsIn(trigger.WhenCondition))
        {
            renamed = renamed
                .With(x => x.When, In(trigger.ResolveWhen(), table))
                .With(x => x.WhenCondition, null);
        }

        if (trigger.Statements is null && !IsIn(trigger.Body))
            return renamed;

        return renamed
            .With(x => x.Statements, In(trigger.ResolveStatements(), table))
            .With(x => x.Body, null);
    }

    public DefinitionView In(DefinitionView view)
    {
        if (view.Query is null && !IsIn(view.SelectSql))
            return view;

        return view
            .With(x => x.Query, new SchemaRenameWalker(this, m_tableOf, null).Rename(view.ResolveQuery()))
            .With(x => x.SelectSql, null);
    }

    public DefinitionProcedure In(DefinitionProcedure procedure)
    {
        return procedure.With(x => x.Statements, In(procedure.Statements, null));
    }

    public DefinitionFunction In(DefinitionFunction function)
    {
        return function.With(x => x.Body, In(function.Body, null)!);
    }

    private DefinitionColumn In(DefinitionColumn column, string table)
    {
        var renamed = column.With(x => x.Name, ColumnName(table, column.Name));

        if (column.ForeignKey is not null)
            renamed = renamed.With(x => x.ForeignKey, In(column.ForeignKey, table));

        if (column.Computed is not null || IsIn(column.ComputedExpression))
        {
            renamed = renamed
                .With(x => x.Computed, In(column.ResolveComputed(), table))
                .With(x => x.ComputedExpression, null);
        }

        if (column.Check is not null || IsIn(column.CheckExpression))
        {
            renamed = renamed
                .With(x => x.Check, In(column.ResolveCheck(), table))
                .With(x => x.CheckExpression, null);
        }

        return renamed;
    }

    private DefinitionForeignKey In(DefinitionForeignKey key, string table)
    {
        return key
            .With(x => x.Columns, ColumnNames(table, key.Columns))
            .With(x => x.ForeignColumns, key.ForeignColumns is null ? null : ColumnNames(key.ForeignTable, key.ForeignColumns))
            .With(x => x.ForeignTable, TableName(key.ForeignTable));
    }

    private DefinitionNamedConstraint In(DefinitionNamedConstraint constraint, string table)
    {
        var renamed = constraint;

        if (constraint.Columns is not null)
            renamed = renamed.With(x => x.Columns, ColumnNames(table, constraint.Columns));

        if (constraint.ForeignKey is not null)
            renamed = renamed.With(x => x.ForeignKey, In(constraint.ForeignKey, table));

        if (constraint.Check is not null || IsIn(constraint.CheckExpression))
        {
            renamed = renamed
                .With(x => x.Check, In(constraint.ResolveCheck(), table))
                .With(x => x.CheckExpression, null);
        }

        return renamed;
    }

    private WitSqlExpression? In(WitSqlExpression? expression, string? table)
    {
        return expression is null ? null : new SchemaRenameWalker(this, m_tableOf, table).Rename(expression);
    }

    private List<WitSqlStatement> In(IReadOnlyList<WitSqlStatement> statements, string? table)
    {
        return statements
            .Select(statement => new SchemaRenameWalker(this, m_tableOf, table).Rename(statement))
            .ToList();
    }

    #endregion
}
