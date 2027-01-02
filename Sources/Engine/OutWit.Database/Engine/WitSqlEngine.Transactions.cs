using OutWit.Database.Core.Interfaces;
using OutWit.Database.Transactions;

namespace OutWit.Database.Engine;

/// <summary>
/// Transaction management operations for WitSqlEngine.
/// </summary>
public sealed partial class WitSqlEngine
{
    #region Fields for Savepoint Tracking

    /// <summary>
    /// The savepoints of the current transaction, the oldest first.
    /// </summary>
    private readonly List<TransactionSavepoint> m_savepoints = [];

    #endregion

    #region Transaction Control

    /// <summary>
    /// Begin a new transaction with default isolation level.
    /// </summary>
    /// <returns>A disposable handle that will auto-rollback if not committed.</returns>
    public IDisposable BeginTransaction()
    {
        return BeginTransaction(WitIsolationLevel.ReadCommitted);
    }

    /// <summary>
    /// Begin a new transaction with specified isolation level.
    /// </summary>
    /// <param name="isolationLevel">The isolation level for the transaction.</param>
    /// <returns>A disposable handle that will auto-rollback if not committed.</returns>
    public IDisposable BeginTransaction(WitIsolationLevel isolationLevel)
    {
        if (m_currentTransaction != null)
            throw new InvalidOperationException("A transaction is already active. Commit or rollback it first.");

        m_currentTransaction = m_database.BeginTransaction(isolationLevel);
        m_savepoints.Clear();
        m_indexChanges.Clear();

        // The catalog writes its records through this from here until the transaction ends. Without
        // it every schema write is an autocommit Put that asks for the write lock this transaction
        // is already holding, and DDL inside a transaction threw - after changing the catalog.
        m_schema.AmbientTransaction = m_currentTransaction;

        return new TransactionHandle(this);
    }

    /// <summary>
    /// Commit the current transaction.
    /// </summary>
    public void Commit()
    {
        if (m_currentTransaction == null)
            return;

        // The row counts, row-id counters and row version are already inside this transaction: each
        // is written through it at the moment it changes, so committing makes them durable in the
        // same atomic step as the rows they describe.
        //
        // What used to be here was a best-effort persist AFTER the commit had returned, outside the
        // flush the commit performed, inside a try/catch that swallowed every failure. A crash in
        // that window left the rows on the media and the numbers describing them behind: SELECT
        // returned every row while COUNT(*) reported none, and the row-id counter came back at zero
        // so the next insert took an identity already in use. Both were proven by the
        // out-of-process crash runner and are now closed.
        //
        // Removing it also stops every commit rewriting every table's counters, touched or not.
        m_currentTransaction.Commit();

        // The index entries this transaction added are not inside it: the secondary indexes are
        // separate stores the engine writes as rows change, and the commit above flushed only the
        // main store. Until 14.0.2 nothing flushed them before Dispose, so a process that was
        // killed - or, as a client application found, one that never disposed its connection -
        // kept every row and lost every index entry of the session: a lookup through the index
        // found nothing, a scan found everything. Proven by the out-of-process crash runner
        // (index-commit-kill) and closed here, in the same step that made the rows durable.
        m_database.FlushIndexes();

        m_currentTransaction.Dispose();
        m_currentTransaction = null;
        m_savepoints.Clear();
        m_indexChanges.Clear();
        m_schema.AmbientTransaction = null;
    }

    /// <summary>
    /// Rollback the current transaction.
    /// </summary>
    public void Rollback()
    {
        if (m_currentTransaction == null)
            return;

        m_currentTransaction.Rollback();
        m_currentTransaction.Dispose();
        m_currentTransaction = null;
        m_savepoints.Clear();
        m_schema.AmbientTransaction = null;

        // The whole catalog, not only the row counters. A rolled-back transaction may have created
        // or dropped tables, views, indexes, triggers and sequences, and those changes went into the
        // transaction and died with it - so the in-memory dictionaries now describe a schema the
        // store does not have. Reloading the counters alone is what let a rolled-back CREATE TABLE
        // leave its table behind and a rolled-back DROP TABLE lose one for good.
        m_schema.ReloadFromStore();

        // The indexes are stores of their own, and a transaction does not reach them: what it wrote
        // there is taken back entry by entry, now that the rows and the catalogue are as they were.
        UndoIndexChanges(0);
    }

    /// <summary>
    /// Names this session's transaction to the catalogue before a statement runs.
    /// </summary>
    /// <remarks>
    /// The catalogue is shared and finds the transaction through the execution flow, and the value does
    /// not survive the return from an <c>async</c> method. Begun by <c>await</c>, as Studio and EF Core
    /// do it, a transaction did not cover its own DDL: a table created in it stayed after the rollback,
    /// and one dropped in it was lost. It works the other way round as well: a transaction another
    /// session began in this flow is not this session's.
    /// </remarks>
    internal void JoinTransaction()
    {
        m_schema.AmbientTransaction = m_currentTransaction;
    }

    /// <summary>
    /// Rolls back a transaction that is still open when the engine is closed.
    /// </summary>
    private void RollbackOnClose()
    {
        if (m_currentTransaction == null)
            return;

        try
        {
            Rollback();
        }
        catch
        {
            // Best effort, as the flush below is: the database may have been closed already, and a
            // storage without synchronous operations cannot be read here.
        }
    }

    #endregion

    #region Savepoints

    /// <summary>
    /// Create a savepoint within the current transaction.
    /// </summary>
    /// <param name="name">The savepoint name.</param>
    public void CreateSavepoint(string name)
    {
        if (m_currentTransaction == null)
            throw new InvalidOperationException("No active transaction. Begin a transaction first.");

        if (m_currentTransaction is ITransactionWithSavepoints txWithSavepoints)
        {
            txWithSavepoints.CreateSavepoint(name);
            
            m_savepoints.Add(new TransactionSavepoint(
                name, m_indexChanges.Count, m_schema.SchemaWritesOf(m_currentTransaction)));
        }
        else
        {
            throw new NotSupportedException("Current transaction does not support savepoints.");
        }
    }

    /// <summary>
    /// Release a savepoint within the current transaction.
    /// </summary>
    /// <param name="name">The savepoint name.</param>
    public void ReleaseSavepoint(string name)
    {
        if (m_currentTransaction == null)
            throw new InvalidOperationException("No active transaction.");

        if (m_currentTransaction is ITransactionWithSavepoints txWithSavepoints)
        {
            txWithSavepoints.ReleaseSavepoint(name);
            ForgetSavepoint(name);
        }
        else
        {
            throw new NotSupportedException("Current transaction does not support savepoints.");
        }
    }

    /// <summary>
    /// Rollback to a savepoint within the current transaction.
    /// </summary>
    /// <param name="name">The savepoint name.</param>
    public void RollbackToSavepoint(string name)
    {
        if (m_currentTransaction == null)
            throw new InvalidOperationException("No active transaction.");

        if (m_currentTransaction is ITransactionWithSavepoints txWithSavepoints)
        {
            txWithSavepoints.RollbackToSavepoint(name);
            
            ReturnToSavepoint(name);
        }
        else
        {
            throw new NotSupportedException("Current transaction does not support savepoints.");
        }
    }

    /// <summary>
    /// Brings the catalogue, the row counts and the indexes back to a savepoint, after the rows.
    /// </summary>
    private void ReturnToSavepoint(string name)
    {
        var position = m_savepoints.FindIndex(savepoint => savepoint.Name == name);
        if (position < 0)
            return;

        var target = m_savepoints[position];

        if (m_schema.SchemaWritesOf(m_currentTransaction!) != target.SchemaWrites)
        {
            // Something was created, altered or dropped since, and went into the transaction. Only
            // then: the dictionaries are shared, and this transaction may see an older state of them.
            m_schema.ReloadFromStore();
        }
        else
        {
            foreach (var savepoint in m_savepoints.Skip(position))
            {
                foreach (var (tableName, delta) in savepoint.RowCounts)
                    m_schema.AdjustRowCountCache(tableName, -delta);

                foreach (var tableName in savepoint.RowIds)
                    m_schema.SettleRowId(tableName, m_currentTransaction!);
            }
        }

        // The savepoint itself stays and can be returned to again; those after it are gone.
        m_savepoints.RemoveRange(position + 1, m_savepoints.Count - position - 1);
        target.ForgetRows();

        UndoIndexChanges(target.IndexPosition);
    }

    /// <summary>
    /// Forgets a released savepoint and those after it, leaving their rows to the one before.
    /// </summary>
    private void ForgetSavepoint(string name)
    {
        var position = m_savepoints.FindIndex(savepoint => savepoint.Name == name);
        if (position < 0)
            return;

        if (position > 0)
        {
            var previous = m_savepoints[position - 1];

            foreach (var savepoint in m_savepoints.Skip(position))
            {
                foreach (var (tableName, delta) in savepoint.RowCounts)
                    previous.CountRows(tableName, delta);

                foreach (var tableName in savepoint.RowIds)
                    previous.MoveRowId(tableName);
            }
        }

        m_savepoints.RemoveRange(position, m_savepoints.Count - position);
    }

    /// <summary>
    /// Notes rows gained or lost, so that a return to a savepoint can correct the row count.
    /// </summary>
    /// <param name="tableName">The table that was modified.</param>
    /// <param name="delta">The row count change (+1 for insert, -1 for delete).</param>
    private void CountRowsSinceSavepoint(string tableName, long delta)
    {
        if (m_savepoints.Count > 0)
            m_savepoints[^1].CountRows(tableName, delta);
    }

    /// <summary>
    /// Notes that a table's row ID counter has moved, whether or not a row comes of it.
    /// </summary>
    /// <param name="tableName">The table whose counter has moved.</param>
    private void MoveRowIdSinceSavepoint(string tableName)
    {
        if (m_savepoints.Count > 0)
            m_savepoints[^1].MoveRowId(tableName);
    }

    #endregion
}
