using OutWit.Database.Definitions;
using OutWit.Database.Schema;
using OutWit.Database.Sql;
using OutWit.Database.Utils;
using OutWit.Database.Values;

namespace OutWit.Database.Engine;

/// <summary>
/// DML (Data Manipulation Language) operations for WitSqlEngine - basic row operations.
/// </summary>
public sealed partial class WitSqlEngine
{
    #region Get Row

    /// <summary>
    /// Get a single row by its row ID. This is a direct key-value lookup, much faster than scanning.
    /// </summary>
    /// <param name="tableName">The table name.</param>
    /// <param name="rowId">The row ID to fetch.</param>
    /// <returns>The row if found, null otherwise.</returns>
    public WitSqlRow? GetRowById(string tableName, long rowId)
    {
        var table = m_schema.GetTable(tableName);
        if (table == null)
            return null;

        // The catalog resolves table names case-insensitively but row keys are built from the raw
        // string, so a caller-supplied name that differs only in case would address a separate key
        // space. Canonicalise here so keys, indexes and row counts all agree.
        tableName = table.Name;

        var key = SchemaCatalog.CreateRowKey(tableName, rowId);
        var value = GetFromStore(key);
        
        if (value == null)
            return null;

        var dataRow = table.DeserializeRow(value);
        
        // Build row with _rowid prepended
        var values = new WitSqlValue[dataRow.ColumnCount + 1];
        var names = new string[dataRow.ColumnCount + 1];
        
        values[0] = WitSqlValue.FromInt(rowId);
        names[0] = "_rowid";
        
        for (int i = 0; i < dataRow.ColumnCount; i++)
        {
            values[i + 1] = dataRow[i];
            names[i + 1] = dataRow.ColumnNames[i];
        }
        
        return new WitSqlRow(values, names);
    }

    #endregion

    #region Insert

    /// <summary>
    /// Insert a row into a table.
    /// </summary>
    /// <param name="tableName">The table name.</param>
    /// <param name="row">The row to insert.</param>
    public void InsertRow(string tableName, WitSqlRow row)
    {
        var table = m_schema.GetTable(tableName)
                    ?? throw new InvalidOperationException($"Table '{tableName}' not found");

        tableName = table.Name;

        // Get row ID from auto-increment primary key column or _rowid
        long rowId = 0;
        bool hasRowId = false;

        // First, try auto-increment primary key column
        var autoIncrementCol = table.Columns.FirstOrDefault(c => c.IsAutoIncrement);
        var keyFromGenerator = false;

        if (autoIncrementCol != null && row.TryGetValue(autoIncrementCol.Name, out var pkValue) && !pkValue.IsNull)
        {
            rowId = pkValue.AsInt64();
            hasRowId = true;

            // The value may have come from the generator rather than from the user: the statement
            // layer fills an AUTOINCREMENT column in before the row gets here, and marks it so that
            // the UNIQUE check is SKIPPED. That skip is the reason a counter behind the data
            // destroys a row instead of raising, so the key is checked below either way.
            keyFromGenerator = true;
        }
        // Then try _rowid column
        else if (row.TryGetValue(table.RowIdColumn, out var rowIdValue) && !rowIdValue.IsNull)
        {
            rowId = rowIdValue.AsInt64();
            hasRowId = true;
        }

        // If no row ID found, generate one (use transaction if active)
        if (!hasRowId)
        {
            rowId = GetNextAutoIncrement(tableName);
        }

        var key = SchemaCatalog.CreateRowKey(tableName, rowId);

        // A generated key that lands on an existing row means the counter is behind the data, and
        // writing over that row is the worst possible answer: the insert reports success and a row the
        // user never touched is gone. An explicit key is already refused in this case - it goes through
        // the UNIQUE check in the statement layer, which never sees a generated one.
        //
        // Renaming a table used to leave the counter behind and produce exactly this, but the guard is
        // not about the rename: any counter that ends up behind the data reaches here, and the engine
        // must not destroy a row on the way to finding out.
        if ((!hasRowId || keyFromGenerator) && GetFromStore(key) != null)
        {
            throw new InvalidOperationException(
                $"UNIQUE constraint failed: {tableName}.{autoIncrementCol?.Name ?? "_rowid"} "
                + $"(duplicate value: {rowId}). The table's key counter is behind its rows; the insert "
                + "was refused rather than overwriting one.");
        }

        var value = table.SerializeRow(row);

        PutToStore(key, value);

        // Update all secondary indexes for this table. A unique-index violation is raised here,
        // after the row has been written, so without compensation a rejected INSERT left the row in
        // the store - invisible to COUNT(*), which reads the catalog's counter, but returned by any
        // SELECT after a reopen. A failure part-way through also left entries in the indexes that
        // did accept the row.
        var indexPosition = m_indexChanges.Count;
        try
        {
            UpdateIndexesOnInsert(tableName, table, rowId, row);
        }
        catch
        {
            DeleteFromStore(key);
            UndoIndexChanges(indexPosition);
            throw;
        }

        SettleIndexChanges();

        // Update row count
        m_schema.IncrementRowCount(tableName, 1, m_currentTransaction);
        
        // For a return to a savepoint
        CountRowsSinceSavepoint(tableName, +1);
    }

    #endregion

    #region Update

    /// <summary>
    /// Update a row in a table.
    /// </summary>
    /// <param name="tableName">The table name.</param>
    /// <param name="rowId">The row ID to update.</param>
    /// <param name="newRow">The new row data.</param>
    public void UpdateRow(string tableName, long rowId, WitSqlRow newRow)
    {
        UpdateRow(tableName, rowId, newRow, modifiedColumns: null);
    }

    /// <summary>
    /// Update a row in a table with knowledge of which columns were modified.
    /// This enables optimization to skip index updates when no indexed columns changed.
    /// </summary>
    /// <param name="tableName">The table name.</param>
    /// <param name="rowId">The row ID to update.</param>
    /// <param name="newRow">The new row data.</param>
    /// <param name="modifiedColumns">Set of column names that were modified, or null to update all indexes.</param>
    public void UpdateRow(string tableName, long rowId, WitSqlRow newRow, IReadOnlySet<string>? modifiedColumns)
    {
        var table = m_schema.GetTable(tableName)
                    ?? throw new InvalidOperationException($"Table '{tableName}' not found");

        tableName = table.Name;

        // Read old row for index update
        var key = SchemaCatalog.CreateRowKey(tableName, rowId);
        var oldValue = GetFromStore(key);
        WitSqlRow? oldRow = null;
        
        if (oldValue != null)
        {
            oldRow = table.DeserializeRow(oldValue);

            if (TryMoveRow(tableName, table, rowId, oldRow.Value, newRow))
                return;
        }

        // Update the row data
        var newValue = table.SerializeRow(newRow);
        PutToStore(key, newValue);

        // Update indexes (remove old keys, add new keys)
        // Pass modified columns for optimization
        var indexPosition = m_indexChanges.Count;
        try
        {
            UpdateIndexesOnUpdate(tableName, table, rowId, oldRow, newRow, modifiedColumns);
        }
        catch
        {
            // A rejected UPDATE must not leave the new values behind, neither in the row nor in the
            // indexes that had accepted them before one refused.
            if (oldValue != null)
                PutToStore(key, oldValue);
            else
                DeleteFromStore(key);

            UndoIndexChanges(indexPosition);
            throw;
        }

        SettleIndexChanges();

        // Note: UPDATE does not change row count
    }

    /// <summary>
    /// Writes a row under another number, when an update has given its key another value.
    /// </summary>
    /// <remarks>
    /// The value of an AUTOINCREMENT key IS the number a row is stored under, and a condition on the key
    /// goes straight to that place. In 15.1.0 and before the column was written and the row stayed where
    /// it was: <c>WHERE Id = 100</c> found nothing and <c>WHERE Id = 1</c> gave the row whose
    /// <c>Id</c> is 100. A row such a version has left behind moves to its place with the next update.
    /// </remarks>
    /// <param name="tableName">The table name, as it is stored.</param>
    /// <param name="table">The table.</param>
    /// <param name="rowId">The number the row is stored under.</param>
    /// <param name="oldRow">The row as it is stored.</param>
    /// <param name="newRow">The row as it is to be.</param>
    /// <returns>True when the row was written here; false when it keeps its place.</returns>
    /// <exception cref="InvalidOperationException">Thrown when the key becomes NULL or is taken.</exception>
    private bool TryMoveRow(string tableName, DefinitionTable table, long rowId, WitSqlRow oldRow, WitSqlRow newRow)
    {
        var keyColumn = table.Columns.FirstOrDefault(column => column.IsAutoIncrement);

        if (keyColumn == null || !newRow.TryGetValue(keyColumn.Name, out var newKey))
            return false;

        var keyIsSet = !oldRow.TryGetValue(keyColumn.Name, out var oldKey) || !oldKey.Equals(newKey);

        if (newKey.IsNull)
        {
            if (!keyIsSet || oldKey.IsNull)
                return false;

            throw new InvalidOperationException(
                $"NOT NULL constraint failed: {tableName}.{keyColumn.Name} is the number of its row");
        }

        var newRowId = newKey.AsInt64();
        if (newRowId == rowId)
            return false;

        var target = SchemaCatalog.CreateRowKey(tableName, newRowId);

        if (GetFromStore(target) != null)
        {
            if (!keyIsSet)
                return false;

            throw new InvalidOperationException(
                $"UNIQUE constraint failed: {tableName}.{keyColumn.Name} (duplicate value: {newRowId})");
        }

        MoveRow(tableName, table, rowId, oldRow, newRowId, newRow);
        return true;
    }

    private void MoveRow(
        string tableName,
        DefinitionTable table,
        long rowId,
        WitSqlRow oldRow,
        long newRowId,
        WitSqlRow newRow)
    {
        var source = SchemaCatalog.CreateRowKey(tableName, rowId);
        var target = SchemaCatalog.CreateRowKey(tableName, newRowId);
        var oldValue = GetFromStore(source)!;

        DeleteFromStore(source);
        PutToStore(target, table.SerializeRow(newRow));

        // Every entry names the row by its number, so all of them change and not only those over a
        // changed column.
        var indexPosition = m_indexChanges.Count;
        try
        {
            UpdateIndexesOnDelete(tableName, table, rowId, oldRow);
            UpdateIndexesOnInsert(tableName, table, newRowId, newRow);
        }
        catch
        {
            DeleteFromStore(target);
            PutToStore(source, oldValue);
            UndoIndexChanges(indexPosition);
            throw;
        }

        SettleIndexChanges();

        // The next generated key must not land on it.
        m_schema.EnsureRowIdAtLeast(tableName, newRowId, m_currentTransaction);
    }

    #endregion

    #region Delete

    /// <summary>
    /// Delete a row from a table.
    /// </summary>
    /// <param name="tableName">The table name.</param>
    /// <param name="rowId">The row ID to delete.</param>
    public void DeleteRow(string tableName, long rowId)
    {
        var table = m_schema.GetTable(tableName);
        if (table != null)
            tableName = table.Name;

        // Read the row before deletion for index cleanup
        var key = SchemaCatalog.CreateRowKey(tableName, rowId);
        WitSqlRow? oldRow = null;
        
        if (table != null)
        {
            // No such row: nothing to delete, and nothing to take from the count.
            var oldValue = GetFromStore(key);
            if (oldValue == null)
                return;

            oldRow = table.DeserializeRow(oldValue);
        }

        // Delete the row
        DeleteFromStore(key);

        // Remove from all indexes
        if (table != null && oldRow != null)
        {
            UpdateIndexesOnDelete(tableName, table, rowId, oldRow.Value);
            SettleIndexChanges();
        }
        
        // Update row count
        m_schema.DecrementRowCount(tableName, 1, m_currentTransaction);
        
        // For a return to a savepoint
        CountRowsSinceSavepoint(tableName, -1);
    }

    #endregion

    #region Truncate

    /// <summary>
    /// Truncate all rows from a table.
    /// Faster than DELETE without WHERE - removes all data and resets auto-increment.
    /// Does NOT fire triggers.
    /// </summary>
    /// <param name="tableName">The table name.</param>
    public void TruncateTable(string tableName)
    {
        var table = m_schema.GetTable(tableName)
            ?? throw new InvalidOperationException($"Table '{tableName}' not found");

        tableName = table.Name;

        // Get current row count before truncate for delta tracking
        var currentCount = m_schema.GetRowCount(tableName);

        // Get all indexes for this table
        var indexes = m_schema.GetTableIndexes(tableName).ToList();

        // Delete all rows from the table
        DeleteAllRowData(tableName);

        // Clear all secondary indexes for this table
        foreach (var indexDef in indexes)
        {
            var secondaryIndex = m_database.GetIndex(indexDef.Name);
            secondaryIndex?.Clear();
            NoteIndexReplaced(indexDef.Name);
        }

        // Reset auto-increment counter to 0
        m_schema.ResetRowId(tableName, 0, m_currentTransaction);
        MoveRowIdSinceSavepoint(tableName);
        
        // Reset row count to 0
        m_schema.ResetRowCount(tableName, 0, m_currentTransaction);
        
        // For a return to a savepoint
        if (currentCount > 0)
        {
            CountRowsSinceSavepoint(tableName, -currentCount);
        }
    }

    #endregion

    #region Store Access

    private void PutToStore(byte[] key, byte[] value)
    {
        if (m_currentTransaction != null)
            m_currentTransaction.Put(key, value);
        else
            m_database.Put(key, value);
    }

    private byte[]? GetFromStore(byte[] key)
    {
        if (m_currentTransaction != null)
            return m_currentTransaction.Get(key);
        else
            return m_database.Get(key);
    }

    private void DeleteFromStore(byte[] key)
    {
        if (m_currentTransaction != null)
            m_currentTransaction.Delete(key);
        else
            m_database.Delete(key);
    }

    /// <summary>
    /// Scans a key range through the active transaction when there is one.
    /// </summary>
    /// <remarks>
    /// The counterpart of <see cref="PutToStore"/> for reads. Several DDL paths still call
    /// <c>m_database.Scan</c> directly, which reads outside the transaction and therefore cannot see
    /// rows the same transaction has written.
    /// </remarks>
    private IEnumerable<(byte[] Key, byte[] Value)> ScanStore(byte[]? startKey, byte[]? endKey)
    {
        return m_currentTransaction != null
            ? m_currentTransaction.Scan(startKey, endKey)
            : m_database.Scan(startKey, endKey);
    }

    #endregion
}
