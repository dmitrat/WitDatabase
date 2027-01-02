using OutWit.Common.Utils;
using OutWit.Database.Core.Exceptions;
using OutWit.Database.Core.Interfaces;
using OutWit.Database.Definitions;
using OutWit.Database.Exceptions;
using OutWit.Database.Sql;
using OutWit.Database.Types;
using OutWit.Database.Values;

namespace OutWit.Database.Engine;

/// <summary>
/// Writing the secondary indexes of WitSqlEngine: taking changes back, building an index anew.
/// </summary>
public sealed partial class WitSqlEngine
{
    #region Fields

    private readonly IndexChangeLog m_indexChanges = new();

    #endregion

    #region Entries

    /// <summary>
    /// Adds an entry to an index and remembers it.
    /// </summary>
    /// <param name="indexDef">The index definition.</param>
    /// <param name="index">The physical index.</param>
    /// <param name="indexKey">The key of the entry.</param>
    /// <param name="primaryKey">The row the entry names.</param>
    /// <exception cref="InvalidOperationException">Thrown when the index is unique and has the key.</exception>
    private void AddToIndex(DefinitionIndex indexDef, ISecondaryIndex index, byte[] indexKey, byte[] primaryKey)
    {
        // A unique index over rows that already held equal values keeps them in an index that is not
        // unique - see BuildIndexAnew - so what is new has to be asked about here.
        if (indexDef.IsUnique && !index.IsUnique && index.Contains(indexKey))
            throw new UniqueIndexViolationException($"Index '{indexDef.Name}' already holds the key.");

        index.Add(indexKey, primaryKey);
        m_indexChanges.Added(indexDef.Name, indexKey, primaryKey);
    }

    /// <summary>
    /// Removes an entry from an index and remembers it, if it was there.
    /// </summary>
    /// <param name="indexDef">The index definition.</param>
    /// <param name="index">The physical index.</param>
    /// <param name="indexKey">The key of the entry.</param>
    /// <param name="primaryKey">The row the entry names.</param>
    private void RemoveFromIndex(DefinitionIndex indexDef, ISecondaryIndex index, byte[] indexKey, byte[] primaryKey)
    {
        if (index.Remove(indexKey, primaryKey))
            m_indexChanges.Removed(indexDef.Name, indexKey, primaryKey);
    }

    #endregion

    #region Undo

    /// <summary>
    /// Takes back what was done to the indexes since a position in the log.
    /// </summary>
    /// <param name="position">What the log's count was at the moment to return to.</param>
    /// <remarks>
    /// Called when the rows are already as they were: an index that was created, dropped or emptied
    /// meanwhile has no entries to put back and is built from the rows.
    /// </remarks>
    private void UndoIndexChanges(int position)
    {
        var changes = m_indexChanges.TakeSince(position);
        if (changes.Count == 0)
            return;

        var replaced = changes
            .Where(change => change.Kind == IndexChangeKind.Replaced)
            .Select(change => change.IndexName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var change in changes)
        {
            if (!replaced.Contains(change.IndexName))
                UndoIndexChange(change);
        }

        foreach (var indexName in replaced)
            RestoreIndex(indexName);
    }

    private void UndoIndexChange(IndexChange change)
    {
        var index = m_database.GetIndex(change.IndexName);
        if (index == null)
            return;

        if (change.Kind == IndexChangeKind.Added)
        {
            index.Remove(change.IndexKey, change.PrimaryKey);
            return;
        }

        try
        {
            index.Add(change.IndexKey, change.PrimaryKey);
        }
        catch (UniqueIndexViolationException)
        {
            // Another session has taken the value while this one had given it up. The rest of the
            // rollback has to happen all the same, and the table still holds the row.
        }
    }

    private void RestoreIndex(string indexName)
    {
        var indexDef = m_schema.GetIndex(indexName);

        if (indexDef != null)
            BuildIndexAnew(indexDef);
        else
            m_database.DropIndex(indexName);
    }

    /// <summary>
    /// Remembers that an index was created, dropped, emptied or built anew, where a rollback may come.
    /// </summary>
    /// <param name="indexName">The index.</param>
    private void NoteIndexReplaced(string indexName)
    {
        if (m_currentTransaction != null)
            m_indexChanges.Replaced(indexName);
    }

    /// <summary>
    /// Forgets the changes of a row that is written: without a transaction nothing can undo them.
    /// </summary>
    private void SettleIndexChanges()
    {
        if (m_currentTransaction == null)
            m_indexChanges.Clear();
    }

    #endregion

    #region Building

    /// <summary>
    /// Empties an index, or creates it, and fills it from the rows of its table.
    /// </summary>
    /// <param name="indexDef">The index definition.</param>
    /// <remarks>
    /// A unique index whose table already holds equal values is kept in an index that is not unique, and
    /// <see cref="AddToIndex"/> refuses a further one. Such rows are there because 15.1.0 and before
    /// took 1.5 and 1.50 for two values, and the database has to open with them.
    /// </remarks>
    private void BuildIndexAnew(DefinitionIndex indexDef)
    {
        var table = m_schema.GetTable(indexDef.TableName);
        if (table == null)
            return;

        try
        {
            FillAnew(indexDef, table, indexDef.IsUnique);
        }
        catch (UniqueIndexViolationException)
        {
            FillAnew(indexDef, table, isUnique: false);
        }
    }

    private void FillAnew(DefinitionIndex indexDef, DefinitionTable table, bool isUnique)
    {
        var index = m_database.GetIndex(indexDef.Name);

        if (index != null && index.IsUnique != isUnique)
        {
            m_database.DropIndex(indexDef.Name);
            index = null;
        }

        if (index == null)
            index = m_database.CreateIndex(indexDef.Name, isUnique);
        else
            index.Clear();

        FillIndexFromExistingData(indexDef, table, index);
        index.Flush();
    }

    #endregion

    #region Key Format

    /// <summary>
    /// Writes the indexes anew whose keys an earlier version wrote in another form.
    /// </summary>
    /// <remarks>
    /// <para>
    /// 15.1.0 and before kept DECIMAL as text and GUID in the order of its bytes in memory, which is not
    /// the order of the values, and -0.0 apart from 0.0. An index of such a column answers wrongly until
    /// its keys are in the form that is asked for, so it is filled from the rows, once, and the catalogue
    /// remembers the form - see <see cref="DefinitionIndex.CURRENT_KEY_FORMAT"/>. An index over other
    /// columns is the same in both forms, and a database that has only such ones is not written to.
    /// </para>
    /// <para>
    /// The definitions are saved after every index has reached its store: a process that ends in between
    /// finds the old form in the catalogue and does the work again.
    /// </para>
    /// </remarks>
    private void RewriteOldIndexKeys()
    {
        // Every session over the database comes here, and only the first has anything to do.
        lock (m_schema)
        {
            var old = OldIndexes();
            if (old.Count == 0)
                return;

            foreach (var indexDef in old)
                BuildIndexAnew(indexDef);

            m_schema.ReplaceIndexes(old.Select(WithCurrentKeyFormat).ToList());
        }
    }

    /// <summary>
    /// Refuses a database that <see cref="RewriteOldIndexKeys"/> would write to.
    /// </summary>
    /// <exception cref="WitOldIndexesException">Thrown when there is such an index.</exception>
    private void RefuseOldIndexes()
    {
        lock (m_schema)
        {
            if (OldIndexes() is { Count: > 0 } old)
                throw new WitOldIndexesException(old.Select(indexDef => indexDef.Name).ToList());
        }
    }

    private List<DefinitionIndex> OldIndexes()
    {
        return m_database.SupportsIndexes ? m_schema.GetIndexes().Where(HasOldKeys).ToList() : [];
    }

    private bool HasOldKeys(DefinitionIndex indexDef)
    {
        if (indexDef.KeyFormat >= DefinitionIndex.CURRENT_KEY_FORMAT)
            return false;

        var table = m_schema.GetTable(indexDef.TableName);

        return table != null && indexDef.HasKeysThatChanged(table);
    }

    private static DefinitionIndex WithCurrentKeyFormat(DefinitionIndex indexDef)
    {
        return indexDef.With(x => x.KeyFormat, DefinitionIndex.CURRENT_KEY_FORMAT);
    }

    #endregion

    #region Column Type

    /// <summary>
    /// Refuses a change of a column's type that would make two rows of a unique index equal.
    /// </summary>
    /// <param name="table">The table as it is before the change.</param>
    /// <param name="columnIndex">The position of the column.</param>
    /// <param name="newType">The type it is to have.</param>
    /// <param name="rows">The values of the rows, already in the new type.</param>
    /// <exception cref="InvalidOperationException">Thrown when two rows would hold the same key.</exception>
    private void RefuseEqualKeysInNewType(
        DefinitionTable table,
        int columnIndex,
        WitDataType newType,
        IReadOnlyList<(long rowId, WitSqlValue[] values)> rows)
    {
        var names = table.Columns.Select(column => column.Name).ToArray();

        foreach (var indexDef in IndexesOver(table.Name, table.Columns[columnIndex].Name).Where(i => i.IsUnique))
        {
            var ordinals = indexDef.Columns
                .Select(name => Array.FindIndex(names, x => x.Equals(name, StringComparison.OrdinalIgnoreCase)))
                .ToArray();

            // An expression has no column of its own, and its key is made when the index is.
            if (ordinals.Any(ordinal => ordinal < 0))
                continue;

            var types = ordinals.Select(i => i == columnIndex ? newType : table.Columns[i].Type).ToArray();
            var seen = new HashSet<string>(StringComparer.Ordinal);

            foreach (var (_, values) in rows)
            {
                var key = ordinals.Select(i => values[i]).ToArray();

                if (key.Any(value => value.IsNull) || !EvaluatePartialIndexCondition(indexDef, new WitSqlRow(values, names)))
                    continue;

                if (!seen.Add(Convert.ToHexString(WitTypeConverter.SerializeIndexKey(key, types))))
                {
                    throw new InvalidOperationException(
                        $"Cannot change the type of '{table.Name}.{names[columnIndex]}' to {newType}: two rows "
                        + $"would hold the same value in the unique index '{indexDef.Name}'. Nothing was changed.");
                }
            }
        }
    }

    /// <summary>
    /// Fills the indexes over a column anew, after its values have been written in another type.
    /// </summary>
    /// <param name="tableName">The table.</param>
    /// <param name="columnName">The column.</param>
    private void RebuildIndexesOver(string tableName, string columnName)
    {
        var indexes = IndexesOver(tableName, columnName);
        if (indexes.Count == 0)
            return;

        foreach (var indexDef in indexes)
        {
            NoteIndexReplaced(indexDef.Name);
            BuildIndexAnew(indexDef);
        }

        m_schema.ReplaceIndexes(indexes.Select(WithCurrentKeyFormat).ToList());
    }

    private List<DefinitionIndex> IndexesOver(string tableName, string columnName)
    {
        if (!m_database.SupportsIndexes)
            return [];

        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { columnName };

        return m_schema.GetTableIndexes(tableName)
            .Where(indexDef => IndexUsesAnyColumn(indexDef, columns))
            .ToList();
    }

    #endregion
}
