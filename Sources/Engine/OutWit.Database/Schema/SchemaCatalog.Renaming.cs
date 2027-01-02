using OutWit.Database.Definitions;

namespace OutWit.Database.Schema;

/// <summary>
/// Renaming part of SchemaCatalog.
/// </summary>
public sealed partial class SchemaCatalog
{
    #region Renaming

    /// <summary>
    /// Renames a table, here and in every definition that names it.
    /// </summary>
    /// <param name="oldName">The name it has.</param>
    /// <param name="newName">The name it gets.</param>
    /// <exception cref="InvalidOperationException">Thrown when there is no such table, or the new name is taken.</exception>
    public void RenameTable(string oldName, string newName)
    {
        m_lock.EnterWriteLock();
        try
        {
            if (!m_tables.ContainsKey(oldName))
                throw new InvalidOperationException($"Table '{oldName}' not found");

            if (m_tables.ContainsKey(newName))
                throw new InvalidOperationException($"Table '{newName}' already exists");

            CarryThrough(oldName, null, newName);

            // Move row count to new name
            if (m_tableRowCounts.TryGetValue(oldName, out var count))
            {
                m_tableRowCounts.Remove(oldName);
                m_tableRowCounts[newName] = count;
            }

            // And the key generator with it. It is persisted under a key built from the table NAME, so
            // leaving it behind gives the renamed table a counter of zero - and the next generated
            // INSERT then lands on key 1 and OVERWRITES the row that is there, silently. It also
            // leaves the old name holding a counter that a later table created under that name would
            // inherit, which is the same defect pointing the other way.
            if (m_tableRowIds.TryGetValue(oldName, out var lastRowId))
            {
                DeleteTableRowId(oldName);

                m_tableRowIds[newName] = lastRowId;
                SaveTableRowId(newName, lastRowId, transaction: null);
            }
        }
        finally
        {
            m_lock.ExitWriteLock();
        }
    }

    /// <summary>
    /// Renames a column, here and in every definition that names it.
    /// </summary>
    /// <param name="tableName">The table of the column.</param>
    /// <param name="oldColumnName">The name it has.</param>
    /// <param name="newColumnName">The name it gets.</param>
    /// <exception cref="InvalidOperationException">
    /// Thrown when there is no such table or column, or another column has the new name.
    /// </exception>
    public void RenameColumn(string tableName, string oldColumnName, string newColumnName)
    {
        m_lock.EnterWriteLock();
        try
        {
            if (!m_tables.TryGetValue(tableName, out var table))
                throw new InvalidOperationException($"Table '{tableName}' not found");

            var column = table.GetColumn(oldColumnName)
                ?? throw new InvalidOperationException($"Column '{oldColumnName}' not found in table '{table.Name}'");

            // The same name in other letters is a new name for the column itself
            if (table.GetColumn(newColumnName) is { } other && !ReferenceEquals(other, column))
                throw new InvalidOperationException($"Column '{newColumnName}' already exists on table '{table.Name}'");

            CarryThrough(table.Name, column.Name, newColumnName);
        }
        finally
        {
            m_lock.ExitWriteLock();
        }
    }

    private void CarryThrough(string tableName, string? columnName, string newName)
    {
        // Statements are read by the tables as they are written in them, so by the old names
        var before = new Dictionary<string, DefinitionTable>(m_tables, StringComparer.OrdinalIgnoreCase);
        var rename = new SchemaRename(tableName, columnName, newName, name => before.GetValueOrDefault(name));

        foreach (var table in before.Values)
        {
            var renamed = rename.In(table);

            m_tables.Remove(table.Name);
            m_tables[renamed.Name] = renamed;
        }

        foreach (var index in m_indexes.Values.ToList())
            m_indexes[index.Name] = rename.In(index);

        SaveSchema();

        if (m_triggers.Count > 0)
        {
            foreach (var trigger in m_triggers.Values.ToList())
                m_triggers[trigger.Name] = rename.In(trigger);

            SaveTriggers();
        }

        if (m_views.Count > 0)
        {
            foreach (var view in m_views.Values.ToList())
                m_views[view.Name] = rename.In(view);

            SaveViews();
        }

        if (m_functions.Count > 0)
        {
            foreach (var function in m_functions.Values.ToList())
                m_functions[function.Name] = rename.In(function);

            SaveFunctions();
        }

        if (m_procedures.Count > 0)
        {
            foreach (var procedure in m_procedures.Values.ToList())
                m_procedures[procedure.Name] = rename.In(procedure);

            SaveProcedures();
        }
    }

    #endregion
}
