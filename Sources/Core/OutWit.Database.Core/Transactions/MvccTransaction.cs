using System.Runtime.CompilerServices;
using OutWit.Database.Core.Comparers;
using OutWit.Database.Core.Concurrency;
using OutWit.Database.Core.Exceptions;
using OutWit.Database.Core.Interfaces;

namespace OutWit.Database.Core.Transactions
{
    /// <summary>
    /// MVCC transaction implementation with snapshot isolation.
    /// Provides consistent reads from a point-in-time snapshot and 
    /// detects write-write conflicts at commit time.
    /// </summary>
    public sealed class MvccTransaction : IMvccTransaction
    {
        #region Constants

        private static readonly TimeSpan ASYNC_DISPOSE_TIMEOUT = TimeSpan.FromSeconds(5);

        #endregion

        #region Fields

        private readonly MvccTransactionalStore m_store;
        private readonly ITransactionTimestampManager m_timestampManager;
        private readonly IDisposable? m_syncLockHandle;
        private readonly IAsyncDisposable? m_asyncLockHandle;
        private readonly Dictionary<byte[], (byte[]? NewValue, byte[]? OldValue)> m_changes;
        private readonly HashSet<byte[]> m_deletedKeys;
        private readonly HashSet<byte[]> m_readSet;
        private readonly HashSet<byte[]> m_writeSet;
        private readonly HashSet<byte[]> m_lockedKeys;
        private readonly ByteArrayComparer m_comparer;
        private readonly List<Savepoint> m_savepoints;
        private bool m_isReadOnly;

        #endregion

        #region Constructors

        internal MvccTransaction(
            MvccTransactionalStore store,
            long transactionId,
            long snapshotTimestamp,
            ITransactionTimestampManager timestampManager,
            IDisposable? lockHandle = null,
            WitIsolationLevel isolationLevel = WitIsolationLevel.Snapshot)
        {
            m_store = store;
            m_timestampManager = timestampManager;
            m_syncLockHandle = lockHandle;
            m_asyncLockHandle = null;
            
            TransactionId = transactionId;
            SnapshotTimestamp = snapshotTimestamp;
            StartTimestamp = snapshotTimestamp;
            IsolationLevel = isolationLevel;
            State = TransactionState.Active;

            m_comparer = ByteArrayComparer.Default;
            m_changes = new Dictionary<byte[], (byte[]?, byte[]?)>(m_comparer);
            m_deletedKeys = new HashSet<byte[]>(m_comparer);
            m_readSet = new HashSet<byte[]>(m_comparer);
            m_writeSet = new HashSet<byte[]>(m_comparer);
            m_lockedKeys = new HashSet<byte[]>(m_comparer);
            m_savepoints = new List<Savepoint>();
            m_isReadOnly = false;

            m_timestampManager.RegisterTransaction(transactionId, snapshotTimestamp);
        }

        internal MvccTransaction(
            MvccTransactionalStore store,
            long transactionId,
            long snapshotTimestamp,
            ITransactionTimestampManager timestampManager,
            IAsyncDisposable? asyncLockHandle,
            WitIsolationLevel isolationLevel = WitIsolationLevel.Snapshot)
        {
            m_store = store;
            m_timestampManager = timestampManager;
            m_syncLockHandle = null;
            m_asyncLockHandle = asyncLockHandle;
            
            TransactionId = transactionId;
            SnapshotTimestamp = snapshotTimestamp;
            StartTimestamp = snapshotTimestamp;
            IsolationLevel = isolationLevel;
            State = TransactionState.Active;

            m_comparer = ByteArrayComparer.Default;
            m_changes = new Dictionary<byte[], (byte[]?, byte[]?)>(m_comparer);
            m_deletedKeys = new HashSet<byte[]>(m_comparer);
            m_readSet = new HashSet<byte[]>(m_comparer);
            m_writeSet = new HashSet<byte[]>(m_comparer);
            m_lockedKeys = new HashSet<byte[]>(m_comparer);
            m_savepoints = new List<Savepoint>();
            m_isReadOnly = false;

            m_timestampManager.RegisterTransaction(transactionId, snapshotTimestamp);
        }

        #endregion

        #region Get

        /// <inheritdoc/>
        public byte[]? Get(ReadOnlySpan<byte> key)
        {
            ThrowIfNotActive();

            var keyArray = key.ToArray();

            // Track read for conflict detection (RepeatableRead, Serializable)
            if (IsolationLevel == WitIsolationLevel.RepeatableRead || 
                IsolationLevel == WitIsolationLevel.Serializable)
            {
                m_readSet.Add(keyArray);
            }

            // Check local changes first (always see our own writes)
            if (m_changes.TryGetValue(keyArray, out var value))
            {
                return value.NewValue;
            }

            if (m_deletedKeys.Contains(keyArray))
            {
                return null;
            }

            // Read behavior depends on isolation level
            return IsolationLevel switch
            {
                WitIsolationLevel.ReadUncommitted => GetReadUncommitted(key),
                WitIsolationLevel.ReadCommitted => GetReadCommitted(key),
                WitIsolationLevel.RepeatableRead => GetSnapshot(key),
                WitIsolationLevel.Serializable => GetSnapshot(key),
                WitIsolationLevel.Snapshot => GetSnapshot(key),
                _ => GetSnapshot(key)
            };
        }

        /// <summary>
        /// The timestamp and transaction id a read should see, by isolation level.
        /// </summary>
        /// <remarks>
        /// Point reads and range scans have to agree, so they share this. READ COMMITTED reads the
        /// latest committed state at the moment of the read; everything stricter reads the
        /// transaction's snapshot. Passing transaction id 0 excludes uncommitted rows - the
        /// transaction's own writes are served from m_changes before the store is consulted at all.
        /// </remarks>
        private (long Timestamp, long TransactionId) ReadVisibility() => IsolationLevel switch
        {
            WitIsolationLevel.ReadUncommitted => (m_timestampManager.CurrentTimestamp, TransactionId),
            WitIsolationLevel.ReadCommitted => (m_timestampManager.CurrentTimestamp, 0),
            _ => (SnapshotTimestamp, TransactionId)
        };

        /// <summary>
        /// Read Uncommitted: Can see uncommitted changes from other transactions.
        /// </summary>
        private byte[]? GetReadUncommitted(ReadOnlySpan<byte> key)
        {
            // Get the latest version regardless of commit status
            var currentTimestamp = m_timestampManager.CurrentTimestamp;
            return m_store.GetAsOf(key, currentTimestamp, TransactionId);
        }

        /// <summary>
        /// Read Committed: Only sees committed data, but no snapshot (reads current committed state).
        /// Each read sees the latest committed data at the time of the read.
        /// </summary>
        private byte[]? GetReadCommitted(ReadOnlySpan<byte> key)
        {
            // Get the latest committed version at current time
            var currentTimestamp = m_timestampManager.CurrentTimestamp;
            return m_store.GetAsOf(key, currentTimestamp, transactionId: 0);
        }

        /// <summary>
        /// Snapshot/RepeatableRead/Serializable: Reads from a consistent snapshot.
        /// </summary>
        private byte[]? GetSnapshot(ReadOnlySpan<byte> key)
        {
            return m_store.GetAsOf(key, SnapshotTimestamp, TransactionId);
        }

        /// <inheritdoc/>
        public ValueTask<byte[]?> GetAsync(byte[] key, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(Get(key));
        }

        #endregion

        #region Row-Level Locking (FOR UPDATE / FOR SHARE)

        /// <inheritdoc/>
        public byte[]? GetForUpdate(ReadOnlySpan<byte> key, RowLockWaitMode waitMode = RowLockWaitMode.Wait, TimeSpan? timeout = null)
        {
            return GetWithLock(key, RowLockMode.Exclusive, waitMode, timeout);
        }

        /// <inheritdoc/>
        public byte[]? GetForShare(ReadOnlySpan<byte> key, RowLockWaitMode waitMode = RowLockWaitMode.Wait, TimeSpan? timeout = null)
        {
            return GetWithLock(key, RowLockMode.Shared, waitMode, timeout);
        }

        /// <inheritdoc/>
        public async ValueTask<byte[]?> GetForUpdateAsync(
            byte[] key, 
            RowLockWaitMode waitMode = RowLockWaitMode.Wait, 
            TimeSpan? timeout = null, 
            CancellationToken cancellationToken = default)
        {
            return await GetWithLockAsync(key, RowLockMode.Exclusive, waitMode, timeout, cancellationToken)
                .ConfigureAwait(false);
        }

        /// <inheritdoc/>
        public async ValueTask<byte[]?> GetForShareAsync(
            byte[] key, 
            RowLockWaitMode waitMode = RowLockWaitMode.Wait, 
            TimeSpan? timeout = null, 
            CancellationToken cancellationToken = default)
        {
            return await GetWithLockAsync(key, RowLockMode.Shared, waitMode, timeout, cancellationToken)
                .ConfigureAwait(false);
        }

        private byte[]? GetWithLock(ReadOnlySpan<byte> key, RowLockMode lockMode, RowLockWaitMode waitMode, TimeSpan? timeout)
        {
            ThrowIfNotActive();

            var keyArray = key.ToArray();

            // Check if we already have a lock on this key
            if (!m_lockedKeys.Contains(keyArray))
            {
                var lockManager = m_store.RowLockManager;
                var deadlockDetector = m_store.DeadlockDetector;

                var request = new RowLockRequest(keyArray, TransactionId, lockMode, waitMode, timeout);

                // Only a waiting request can take part in a deadlock: NoWait and SkipLocked give up
                // rather than join the wait-for graph.
                var registeredHolders = waitMode == RowLockWaitMode.Wait
                    ? RegisterWaitEdges(deadlockDetector, lockManager, keyArray)
                    : null;

                try
                {
                    var handle = lockManager.AcquireLock(request);
                    if (handle == null)
                    {
                        // SKIP LOCKED - return null to indicate row was skipped
                        return null;
                    }

                    m_lockedKeys.Add(keyArray);
                }
                catch (RowLockException)
                {
                    // NOWAIT - lock could not be acquired
                    throw;
                }
                finally
                {
                    UnregisterWaitEdges(deadlockDetector, registeredHolders);
                }
            }

            // Now read the value
            return Get(key);
        }

        private async ValueTask<byte[]?> GetWithLockAsync(
            byte[] key, 
            RowLockMode lockMode, 
            RowLockWaitMode waitMode, 
            TimeSpan? timeout,
            CancellationToken cancellationToken)
        {
            ThrowIfNotActive();
            cancellationToken.ThrowIfCancellationRequested();

            // Check if we already have a lock on this key
            if (!m_lockedKeys.Contains(key))
            {
                var lockManager = m_store.RowLockManager;
                var deadlockDetector = m_store.DeadlockDetector;

                var request = new RowLockRequest(key, TransactionId, lockMode, waitMode, timeout);

                // Same wait-for bookkeeping as the synchronous path. This path did not even fetch the
                // detector before, so a deadlock between two async waiters was equally invisible.
                var registeredHolders = waitMode == RowLockWaitMode.Wait
                    ? RegisterWaitEdges(deadlockDetector, lockManager, key)
                    : null;

                try
                {
                    var handle = await lockManager.AcquireLockAsync(request, cancellationToken)
                        .ConfigureAwait(false);

                    if (handle == null)
                    {
                        // SKIP LOCKED - return null to indicate row was skipped
                        return null;
                    }

                    m_lockedKeys.Add(key);
                }
                catch (RowLockException)
                {
                    // NOWAIT - lock could not be acquired
                    throw;
                }
                finally
                {
                    UnregisterWaitEdges(deadlockDetector, registeredHolders);
                }
            }

            // Now read the value
            return Get(key);
        }

        /// <summary>
        /// Records in the wait-for graph that this transaction is about to wait behind every current
        /// holder of <paramref name="key"/>, and reports a cycle as a deadlock rather than letting both
        /// sides wait out their timeout.
        /// </summary>
        /// <remarks>
        /// <para>
        /// This is what the comment "full implementation would track all holders" asked for. The holder
        /// set is read in one pass under the manager's lock, so a shared lock's several holders are all
        /// accounted for and there is no window between "is it locked" and "who holds it".
        /// </para>
        /// <para>
        /// <b>The transaction that closes the cycle is the victim</b>, whatever
        /// <see cref="DeadlockVictimStrategy"/> the detector was built with. That is a deliberate
        /// limitation rather than an oversight: the other participants are blocked inside
        /// <c>AcquireLock</c>, and there is no mechanism to abort a transaction from another thread, so
        /// the strategy cannot be honoured here. The deadlock still resolves - this transaction fails,
        /// its caller rolls back, and the locks it held are released. The strategy remains meaningful for
        /// the detector's on-demand and background APIs, where nobody is blocked.
        /// </para>
        /// </remarks>
        /// <returns>The holders an edge was added for, to be undone by <see cref="UnregisterWaitEdges"/>.</returns>
        private List<long>? RegisterWaitEdges(
            DeadlockDetector detector,
            IRowLockManager lockManager,
            byte[] key)
        {
            var holders = lockManager.GetHoldingTransactions(key);
            if (holders.Count == 0)
                return null;

            List<long>? registered = null;

            foreach (var holder in holders)
            {
                if (holder == TransactionId)
                    continue;

                try
                {
                    detector.RegisterWait(TransactionId, holder);
                }
                catch (DeadlockException ex)
                {
                    // Undo the edges added for the earlier holders before giving up on this wait.
                    UnregisterWaitEdges(detector, registered);

                    throw new DeadlockException(TransactionId, ex.CycleParticipants ?? [TransactionId, holder]);
                }

                (registered ??= []).Add(holder);
            }

            return registered;
        }

        private void UnregisterWaitEdges(DeadlockDetector detector, List<long>? holders)
        {
            if (holders == null)
                return;

            foreach (var holder in holders)
                detector.UnregisterWait(TransactionId, holder);
        }

        #endregion

        #region Put

        /// <inheritdoc/>
        public void Put(ReadOnlySpan<byte> key, ReadOnlySpan<byte> value)
        {
            ThrowIfNotActive();
            ThrowIfReadOnly();

            var keyArray = key.ToArray();
            var valueArray = value.ToArray();

            byte[]? oldValue = null;
            if (!m_changes.TryGetValue(keyArray, out var existing))
            {
                oldValue = m_store.GetAsOf(key, SnapshotTimestamp, TransactionId);
            }
            else
            {
                oldValue = existing.OldValue;
            }

            m_deletedKeys.Remove(keyArray);
            m_changes[keyArray] = (valueArray, oldValue);
            m_writeSet.Add(keyArray);
        }

        /// <inheritdoc/>
        public ValueTask PutAsync(byte[] key, byte[] value, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Put(key, value);
            return ValueTask.CompletedTask;
        }

        #endregion

        #region Delete

        /// <inheritdoc/>
        public bool Delete(ReadOnlySpan<byte> key)
        {
            ThrowIfNotActive();
            ThrowIfReadOnly();

            var keyArray = key.ToArray();

            byte[]? oldValue = null;
            if (!m_changes.TryGetValue(keyArray, out var existing))
            {
                oldValue = m_store.GetAsOf(key, SnapshotTimestamp, TransactionId);
            }
            else
            {
                oldValue = existing.OldValue;
            }

            bool exists = oldValue != null || m_changes.ContainsKey(keyArray);

            m_changes[keyArray] = (null, oldValue);
            m_deletedKeys.Add(keyArray);
            m_writeSet.Add(keyArray);

            return exists;
        }

        /// <inheritdoc/>
        public ValueTask<bool> DeleteAsync(byte[] key, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(Delete(key));
        }

        #endregion

        #region Scan

        /// <inheritdoc/>
        public IEnumerable<(byte[] Key, byte[] Value)> Scan(byte[]? startKey, byte[]? endKey)
        {
            ThrowIfNotActive();

            // Same visibility rule as Get. It used to be hard-wired to the snapshot while Get chose
            // by isolation level, so under READ COMMITTED one transaction could read a key as '2'
            // by key and '1' by scan. That level permits seeing another transaction's commit; it
            // does not permit two reads in the same transaction to disagree about the same key.
            var (timestamp, visibleTransactionId) = ReadVisibility();
            var storeResults = m_store.ScanAsOf(startKey, endKey, timestamp, visibleTransactionId);

            // Merge store results with local changes
            return MergeScanResults(storeResults, startKey, endKey);
        }

        /// <inheritdoc/>
        public async IAsyncEnumerable<(byte[] Key, byte[] Value)> ScanAsync(
            byte[]? startKey, 
            byte[]? endKey, 
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            ThrowIfNotActive();
            cancellationToken.ThrowIfCancellationRequested();

            // Same visibility rule as Get. It used to be hard-wired to the snapshot while Get chose
            // by isolation level, so under READ COMMITTED one transaction could read a key as '2'
            // by key and '1' by scan. That level permits seeing another transaction's commit; it
            // does not permit two reads in the same transaction to disagree about the same key.
            var (timestamp, visibleTransactionId) = ReadVisibility();
            var storeResults = m_store.ScanAsOf(startKey, endKey, timestamp, visibleTransactionId);

            // Merge store results with local changes
            foreach (var item in MergeScanResults(storeResults, startKey, endKey))
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return item;
            }
        }

        private IEnumerable<(byte[] Key, byte[] Value)> MergeScanResults(
            IEnumerable<(byte[] Key, byte[] Value)> storeResults,
            byte[]? startKey,
            byte[]? endKey)
        {
            // Create a sorted dictionary for merging
            var merged = new SortedDictionary<byte[], byte[]>(m_comparer);

            // Add store results, excluding deleted keys
            foreach (var (key, value) in storeResults)
            {
                if (!m_deletedKeys.Contains(key))
                {
                    merged[key] = value;
                }
            }

            // Apply local changes (inserts, updates, and filter by range)
            foreach (var (key, (newValue, _)) in m_changes)
            {
                // Check if key is in range
                if (!IsKeyInRange(key, startKey, endKey))
                    continue;

                if (newValue == null)
                {
                    // Delete
                    merged.Remove(key);
                }
                else
                {
                    // Insert or Update
                    merged[key] = newValue;
                }
            }

            return merged.Select(kvp => (kvp.Key, kvp.Value));
        }

        private bool IsKeyInRange(byte[] key, byte[]? startKey, byte[]? endKey)
        {
            if (startKey != null && m_comparer.Compare(key, startKey) < 0)
                return false;

            if (endKey != null && m_comparer.Compare(key, endKey) >= 0)
                return false;

            return true;
        }

        #endregion

        #region Savepoints

        /// <inheritdoc/>
        public void CreateSavepoint(string name)
        {
            ThrowIfNotActive();
            ValidateSavepointName(name);

            if (m_savepoints.Any(sp => sp.Name == name))
                throw new ArgumentException($"Savepoint '{name}' already exists.", nameof(name));

            var savepoint = new Savepoint(name, m_changes, m_deletedKeys);
            m_savepoints.Add(savepoint);
        }

        /// <inheritdoc/>
        public ValueTask CreateSavepointAsync(string name, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CreateSavepoint(name);
            return ValueTask.CompletedTask;
        }

        /// <inheritdoc/>
        public void RollbackToSavepoint(string name)
        {
            ThrowIfNotActive();
            ValidateSavepointName(name);

            var index = m_savepoints.FindIndex(sp => sp.Name == name);
            if (index < 0)
                throw new ArgumentException($"Savepoint '{name}' does not exist.", nameof(name));

            var savepoint = m_savepoints[index];
            savepoint.Restore(m_changes, m_deletedKeys);

            // Remove savepoints created after this one
            m_savepoints.RemoveRange(index + 1, m_savepoints.Count - index - 1);

            // Rebuild write set from remaining changes
            m_writeSet.Clear();
            foreach (var key in m_changes.Keys)
            {
                m_writeSet.Add(key);
            }
        }

        /// <inheritdoc/>
        public ValueTask RollbackToSavepointAsync(string name, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RollbackToSavepoint(name);
            return ValueTask.CompletedTask;
        }

        /// <inheritdoc/>
        public void ReleaseSavepoint(string name)
        {
            ThrowIfNotActive();
            ValidateSavepointName(name);

            var index = m_savepoints.FindIndex(sp => sp.Name == name);
            if (index < 0)
                throw new ArgumentException($"Savepoint '{name}' does not exist.", nameof(name));

            m_savepoints.RemoveRange(index, m_savepoints.Count - index);
        }

        /// <inheritdoc/>
        public ValueTask ReleaseSavepointAsync(string name, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ReleaseSavepoint(name);
            return ValueTask.CompletedTask;
        }

        /// <inheritdoc/>
        public bool HasSavepoint(string name)
        {
            if (string.IsNullOrEmpty(name))
                return false;

            return m_savepoints.Any(sp => sp.Name == name);
        }

        private static void ValidateSavepointName(string name)
        {
            if (string.IsNullOrEmpty(name))
                throw new ArgumentNullException(nameof(name), "Savepoint name cannot be null or empty.");
        }

        #endregion

        #region Conflict Detection

        /// <inheritdoc/>
        public bool HasWriteConflict()
        {
            if (m_writeSet.Count == 0 && 
                (IsolationLevel != WitIsolationLevel.RepeatableRead && IsolationLevel != WitIsolationLevel.Serializable))
            {
                return false;
            }

            // Check if any of our written keys have been modified since our snapshot
            foreach (var key in m_writeSet)
            {
                if (m_store.HasConflict(key, SnapshotTimestamp, TransactionId))
                {
                    return true;
                }
            }

            // For RepeatableRead and Serializable: also check read set
            // If any key we read has been modified since our snapshot, that's a conflict
            if (IsolationLevel == WitIsolationLevel.RepeatableRead || 
                IsolationLevel == WitIsolationLevel.Serializable)
            {
                foreach (var key in m_readSet)
                {
                    // Skip keys we've written (already checked)
                    if (m_writeSet.Contains(key))
                        continue;

                    if (m_store.HasConflict(key, SnapshotTimestamp, TransactionId))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        /// <summary>
        /// Checks if any key in the read set has been modified by another transaction.
        /// Used for RepeatableRead and Serializable isolation levels.
        /// </summary>
        public bool HasReadConflict()
        {
            if (m_readSet.Count == 0)
                return false;

            foreach (var key in m_readSet)
            {
                if (m_store.HasConflict(key, SnapshotTimestamp, TransactionId))
                {
                    return true;
                }
            }

            return false;
        }

        /// <inheritdoc/>
        public void SetReadOnly()
        {
            ThrowIfNotActive();

            if (m_writeSet.Count > 0)
            {
                throw new InvalidOperationException(
                    "Cannot set transaction to read-only after writes have been performed.");
            }

            m_isReadOnly = true;
        }

        #endregion

        #region Commit

        /// <inheritdoc/>
        public void Commit()
        {
            ThrowIfNotActive();

            try
            {
                // Everything from validation to publishing the timestamp is one critical section.
                // The commit timestamp is allocated before the versions are installed, and snapshots
                // come from the same counter, so without this a reader could take a snapshot above
                // this commit and then see only the part of it that had landed - a partial commit.
                // Publishing at the end is what makes it all-or-nothing: snapshots read the
                // watermark, so they see this transaction either entirely or not at all.
                //
                // Validation is inside for a second reason: outside, two writers could both pass and
                // both install, losing one of the updates.
                m_store.FlushGate.EnterRead();
                try
                {
                    long commitTimestamp;
                    lock (m_store.CommitLock)
                    {
                        ValidateNoConflicts();

                        commitTimestamp = m_timestampManager.GetNextTimestamp();

                        foreach (var (key, (newValue, _)) in m_changes)
                        {
                            if (newValue == null)
                            {
                                m_store.DeleteVersion(key, commitTimestamp, TransactionId);
                            }
                            else
                            {
                                m_store.PutVersion(key, newValue, commitTimestamp, TransactionId);
                            }
                        }

                        // Marks the records committed and calls MarkCommitted on the timestamp manager
                        // itself - calling it again here would be redundant.
                        m_store.CommitTransaction(TransactionId, commitTimestamp);

                        State = TransactionState.Committed;

                        m_timestampManager.Publish(commitTimestamp);
                    }
                }
                finally
                {
                    m_store.FlushGate.ExitRead();
                }

                // Make the commit durable before returning. Without this a successful COMMIT was
                // lost by a process kill, and this path has no journal to replay from. A flush
                // failure surfaces to the caller rather than being swallowed - the transaction is
                // applied but not durable, and the caller has to know that.
                if (m_store.SynchronousCommit)
                    m_store.Flush();
            }
            finally
            {
                m_savepoints.Clear();
                ReleaseLocks();
                m_store.NotifyTransactionComplete(this);
            }
        }

        /// <inheritdoc/>
        public async ValueTask CommitAsync(CancellationToken cancellationToken = default)
        {
            ThrowIfNotActive();

            try
            {
                // Same critical section as Commit(); see the comment there. Nothing inside is async,
                // so a plain lock is fine - and the flush below must stay outside it, both because a
                // lock cannot span an await and because holding it across I/O would serialise every
                // commit behind a disk write.
                //
                // Cancellation is checked before entering: cancelling half way through installing
                // would leave the transaction partly applied, which is the very thing this closes.
                cancellationToken.ThrowIfCancellationRequested();

                await m_store.FlushGate.EnterReadAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    long commitTimestamp;
                    lock (m_store.CommitLock)
                    {
                        ValidateNoConflicts();

                        commitTimestamp = m_timestampManager.GetNextTimestamp();

                        foreach (var (key, (newValue, _)) in m_changes)
                        {
                            if (newValue == null)
                            {
                                m_store.DeleteVersion(key, commitTimestamp, TransactionId);
                            }
                            else
                            {
                                m_store.PutVersion(key, newValue, commitTimestamp, TransactionId);
                            }
                        }

                        m_store.CommitTransaction(TransactionId, commitTimestamp);

                        State = TransactionState.Committed;

                        m_timestampManager.Publish(commitTimestamp);
                    }
                }
                finally
                {
                    m_store.FlushGate.ExitRead();
                }

                // See Commit(): the commit is not durable until the store has been flushed.
                if (m_store.SynchronousCommit)
                    await m_store.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                m_savepoints.Clear();
                await ReleaseLocksAsync().ConfigureAwait(false);
                m_store.NotifyTransactionComplete(this);
            }
        }

        private void ValidateNoConflicts()
        {
            // ReadUncommitted and ReadCommitted don't detect conflicts on read set
            if (IsolationLevel == WitIsolationLevel.ReadUncommitted || 
                IsolationLevel == WitIsolationLevel.ReadCommitted)
            {
                // Only check write-write conflicts
                if (m_writeSet.Count > 0)
                {
                    foreach (var key in m_writeSet)
                    {
                        if (m_store.HasConflict(key, SnapshotTimestamp, TransactionId))
                        {
                            throw new InvalidOperationException(
                                "Transaction cannot commit due to write-write conflict. " +
                                "Another transaction has modified data that this transaction also modified.");
                        }
                    }
                }
                return;
            }

            // Snapshot, RepeatableRead, Serializable - check write conflicts
            if (HasWriteConflict())
            {
                if (IsolationLevel == WitIsolationLevel.RepeatableRead || 
                    IsolationLevel == WitIsolationLevel.Serializable)
                {
                    throw new InvalidOperationException(
                        $"Transaction cannot commit due to serialization failure ({IsolationLevel}). " +
                        "Data read or written by this transaction has been modified by another transaction.");
                }
                
                throw new InvalidOperationException(
                    "Transaction cannot commit due to write-write conflict. " +
                    "Another transaction has modified data that this transaction also modified.");
            }
        }

        #endregion

        #region Rollback

        /// <inheritdoc/>
        public void Rollback()
        {
            if (State != TransactionState.Active)
                return; // Already completed, nothing to do

            RollbackInternal();
        }

        /// <inheritdoc/>
        public async ValueTask RollbackAsync(CancellationToken cancellationToken = default)
        {
            if (State != TransactionState.Active)
                return; // Already completed, nothing to do

            await RollbackInternalAsync().ConfigureAwait(false);
        }

        /// <summary>
        /// Internal rollback implementation.
        /// </summary>
        private void RollbackInternal()
        {
            // Set state first so even if cleanup fails, transaction is marked as rolled back
            State = TransactionState.RolledBack;
            
            try
            {
                m_changes.Clear();
                m_deletedKeys.Clear();
                m_savepoints.Clear();
                m_readSet.Clear();
                m_writeSet.Clear();

                m_store.RollbackTransaction(TransactionId);
                m_timestampManager.UnregisterTransaction(TransactionId);
            }
            finally
            {
                ReleaseLocks();
                m_store.NotifyTransactionComplete(this);
            }
        }

        /// <summary>
        /// Internal async rollback implementation.
        /// </summary>
        private async ValueTask RollbackInternalAsync()
        {
            // Set state first so even if cleanup fails, transaction is marked as rolled back
            State = TransactionState.RolledBack;
            
            try
            {
                m_changes.Clear();
                m_deletedKeys.Clear();
                m_savepoints.Clear();
                m_readSet.Clear();
                m_writeSet.Clear();

                m_store.RollbackTransaction(TransactionId);
                m_timestampManager.UnregisterTransaction(TransactionId);
            }
            finally
            {
                await ReleaseLocksAsync().ConfigureAwait(false);
                m_store.NotifyTransactionComplete(this);
            }
        }

        #endregion

        #region Tools

        private void ThrowIfNotActive()
        {
            if (State != TransactionState.Active)
                throw new InvalidOperationException($"Transaction is {State}, not Active");
        }

        private void ThrowIfReadOnly()
        {
            if (m_isReadOnly)
                throw new InvalidOperationException("Transaction is read-only and cannot perform writes.");
        }

        private void ReleaseLocks()
        {
            // Release row-level locks
            if (m_lockedKeys.Count > 0)
            {
                m_store.RowLockManager.ReleaseAllLocks(TransactionId);
                m_store.DeadlockDetector.TransactionCompleted(TransactionId);
                m_lockedKeys.Clear();
            }

            // Release database-level locks
            m_syncLockHandle?.Dispose();

            if (m_asyncLockHandle != null)
            {
                try
                {
                    var disposeTask = Task.Run(async () =>
                        await m_asyncLockHandle.DisposeAsync().ConfigureAwait(false));

                    disposeTask.Wait(ASYNC_DISPOSE_TIMEOUT);
                }
                catch (AggregateException)
                {
                    // Ignore dispose exceptions
                }
            }
        }

        private async ValueTask ReleaseLocksAsync()
        {
            // Release row-level locks
            if (m_lockedKeys.Count > 0)
            {
                m_store.RowLockManager.ReleaseAllLocks(TransactionId);
                m_store.DeadlockDetector.TransactionCompleted(TransactionId);
                m_lockedKeys.Clear();
            }

            // Release database-level locks
            m_syncLockHandle?.Dispose();

            if (m_asyncLockHandle != null)
            {
                await m_asyncLockHandle.DisposeAsync().ConfigureAwait(false);
            }
        }

        #endregion

        #region IDisposable

        public void Dispose()
        {
            if (State == TransactionState.Active)
            {
                Rollback();
            }
        }

        #endregion

        #region IAsyncDisposable

        public async ValueTask DisposeAsync()
        {
            if (State == TransactionState.Active)
            {
                await RollbackAsync().ConfigureAwait(false);
            }
        }

        #endregion

        #region Properties

        /// <inheritdoc/>
        public TransactionState State { get; private set; }

        /// <inheritdoc/>
        public long TransactionId { get; }

        /// <inheritdoc/>
        public WitIsolationLevel IsolationLevel { get; }

        /// <inheritdoc/>
        public long SnapshotTimestamp { get; }

        /// <inheritdoc/>
        public long StartTimestamp { get; }

        /// <inheritdoc/>
        public bool IsReadOnly => m_isReadOnly;

        /// <inheritdoc/>
        public IReadOnlySet<byte[]> ReadSet => m_readSet;

        /// <inheritdoc/>
        public IReadOnlySet<byte[]> WriteSet => m_writeSet;

        /// <inheritdoc/>
        public IReadOnlyList<string> Savepoints => m_savepoints.Select(sp => sp.Name).ToList().AsReadOnly();

        #endregion
    }
}
