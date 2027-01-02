using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using OutWit.Database.Core.Interfaces;

namespace OutWit.Database.Schema;

/// <summary>
/// What the catalogue keeps for a session that returns to a savepoint.
/// </summary>
public sealed partial class SchemaCatalog
{
    #region Fields

    /// <summary>
    /// How many schema records each open transaction has written or deleted.
    /// </summary>
    private readonly ConditionalWeakTable<ITransaction, StrongBox<long>> m_schemaWrites = new();

    #endregion

    #region Schema Writes

    /// <summary>
    /// How many times a transaction has written or deleted a schema record.
    /// </summary>
    /// <param name="transaction">The transaction to ask about.</param>
    /// <returns>The number of writes, zero when it has made none.</returns>
    /// <remarks>
    /// Asked by a session that returns to a savepoint: if the number has not moved, the dictionaries
    /// cannot hold anything the transaction has just given up. Counted per transaction, because the
    /// catalogue is shared: another session's <c>CREATE TABLE</c> is no reason to read it back as this
    /// transaction sees it, which may be without that table.
    /// </remarks>
    internal long SchemaWritesOf(ITransaction transaction)
    {
        return m_schemaWrites.TryGetValue(transaction, out var writes) ? writes.Value : 0;
    }

    private void CountSchemaWrite(ITransaction? transaction)
    {
        if (transaction != null)
            m_schemaWrites.GetOrCreateValue(transaction).Value++;
    }

    #endregion

    #region Row ID Counter

    /// <summary>
    /// Brings a table's row ID counter and its record together after a return to a savepoint.
    /// </summary>
    /// <param name="tableName">The table name.</param>
    /// <param name="transaction">The transaction that has returned to the savepoint.</param>
    /// <remarks>
    /// The record went back with the rows and the counter did not. The higher of the two is right in
    /// either case. After an insert the counter is ahead: another session may have been given the IDs
    /// that follow, so it stays where it is, and the record follows it - a later row with a key of its
    /// own below the counter would not write it, and after a restart the same key would be given out
    /// once more. After a <c>TRUNCATE</c> the record is ahead, as its rows are back.
    /// </remarks>
    internal void SettleRowId(string tableName, ITransaction transaction)
    {
        m_lock.EnterWriteLock();
        try
        {
            if (!m_tables.ContainsKey(tableName))
                return;

            var counter = m_tableRowIds.GetValueOrDefault(tableName);
            var record = ReadTableRowId(tableName, transaction);

            if (counter > record)
                SaveTableRowId(tableName, counter, transaction);
            else
                m_tableRowIds[tableName] = record;
        }
        finally
        {
            m_lock.ExitWriteLock();
        }
    }

    private static long ReadTableRowId(string tableName, ITransaction transaction)
    {
        var data = transaction.Get(RowIdKey(tableName));

        return data is { Length: sizeof(long) } ? BinaryPrimitives.ReadInt64LittleEndian(data) : 0;
    }

    #endregion
}
