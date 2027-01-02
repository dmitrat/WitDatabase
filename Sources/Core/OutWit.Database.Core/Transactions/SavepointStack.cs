using OutWit.Database.Core.Comparers;

namespace OutWit.Database.Core.Transactions
{
    /// <summary>
    /// The savepoints of one transaction, the oldest first, over the changes it has not committed yet.
    /// </summary>
    internal sealed class SavepointStack
    {
        #region Fields

        private readonly Dictionary<byte[], (byte[]? NewValue, byte[]? OldValue)> m_changes;
        private readonly HashSet<byte[]> m_deletedKeys;
        private readonly List<Savepoint> m_savepoints = [];

        #endregion

        #region Constructors

        /// <summary>
        /// Creates the savepoints of a transaction.
        /// </summary>
        /// <param name="changes">What the transaction has written.</param>
        /// <param name="deletedKeys">The keys among them that it has deleted.</param>
        public SavepointStack(
            Dictionary<byte[], (byte[]? NewValue, byte[]? OldValue)> changes,
            HashSet<byte[]> deletedKeys)
        {
            m_changes = changes;
            m_deletedKeys = deletedKeys;
        }

        #endregion

        #region Functions

        /// <summary>
        /// Sets a savepoint at the present moment.
        /// </summary>
        /// <param name="name">The name of the savepoint.</param>
        /// <exception cref="ArgumentNullException">Thrown when the name is null or empty.</exception>
        /// <exception cref="ArgumentException">Thrown when there is a savepoint of the name.</exception>
        public void Create(string name)
        {
            ValidateName(name);

            if (Contains(name))
                throw new ArgumentException($"Savepoint '{name}' already exists.", nameof(name));

            m_savepoints.Add(new Savepoint(name));
        }

        /// <summary>
        /// Remembers what a key holds. Called before every change of the transaction.
        /// </summary>
        /// <param name="key">The key about to change. It is kept, so it must be the transaction's own.</param>
        public void BeforeChange(byte[] key)
        {
            if (m_savepoints.Count == 0)
                return;

            // The last one only: to return to an earlier savepoint is to return to each after it first.
            m_savepoints[^1].Remember(key, m_changes.TryGetValue(key, out var entry) ? entry : null);
        }

        /// <summary>
        /// Brings the changes of the transaction back to a savepoint, which stays; those set after it
        /// are gone.
        /// </summary>
        /// <param name="name">The name of the savepoint.</param>
        /// <returns>The keys that were brought back and what each held until now.</returns>
        /// <exception cref="ArgumentNullException">Thrown when the name is null or empty.</exception>
        /// <exception cref="ArgumentException">Thrown when there is no savepoint of the name.</exception>
        public IReadOnlyDictionary<byte[], (byte[]? NewValue, byte[]? OldValue)> RollbackTo(string name)
        {
            var index = Find(name);
            var undone = new Dictionary<byte[], (byte[]? NewValue, byte[]? OldValue)>(ByteArrayComparer.Default);

            for (var i = m_savepoints.Count - 1; i >= index; i--)
            {
                foreach (var (key, before) in m_savepoints[i].Before)
                {
                    if (m_changes.TryGetValue(key, out var entry))
                        undone.TryAdd(key, entry);

                    Restore(key, before);
                }
            }

            m_savepoints[index].Clear();
            m_savepoints.RemoveRange(index + 1, m_savepoints.Count - index - 1);

            return undone;
        }

        /// <summary>
        /// Forgets a savepoint and those set after it, keeping the changes.
        /// </summary>
        /// <param name="name">The name of the savepoint.</param>
        /// <exception cref="ArgumentNullException">Thrown when the name is null or empty.</exception>
        /// <exception cref="ArgumentException">Thrown when there is no savepoint of the name.</exception>
        public void Release(string name)
        {
            var index = Find(name);

            if (index > 0)
            {
                // The one before still has to lead back over what changed since. The oldest value of a
                // key is the one that counts, so they are handed over in the order they were set.
                for (var i = index; i < m_savepoints.Count; i++)
                {
                    foreach (var (key, before) in m_savepoints[i].Before)
                        m_savepoints[index - 1].Remember(key, before);
                }
            }

            m_savepoints.RemoveRange(index, m_savepoints.Count - index);
        }

        /// <summary>
        /// Tells whether there is a savepoint of a name.
        /// </summary>
        /// <param name="name">The name to look for.</param>
        /// <returns>True when there is one.</returns>
        public bool Contains(string name)
        {
            return !string.IsNullOrEmpty(name) && m_savepoints.Exists(savepoint => savepoint.Name == name);
        }

        /// <summary>
        /// Forgets every savepoint: the transaction is over.
        /// </summary>
        public void Clear()
        {
            m_savepoints.Clear();
        }

        private void Restore(byte[] key, (byte[]? NewValue, byte[]? OldValue)? before)
        {
            if (before == null)
            {
                m_changes.Remove(key);
                m_deletedKeys.Remove(key);
                return;
            }

            m_changes[key] = before.Value;

            if (before.Value.NewValue == null)
                m_deletedKeys.Add(key);
            else
                m_deletedKeys.Remove(key);
        }

        private int Find(string name)
        {
            ValidateName(name);

            var index = m_savepoints.FindIndex(savepoint => savepoint.Name == name);
            if (index < 0)
                throw new ArgumentException($"Savepoint '{name}' does not exist.", nameof(name));

            return index;
        }

        private static void ValidateName(string name)
        {
            if (string.IsNullOrEmpty(name))
                throw new ArgumentNullException(nameof(name), "Savepoint name cannot be null or empty.");
        }

        #endregion

        #region Properties

        /// <summary>
        /// Gets the names of the savepoints, the oldest first.
        /// </summary>
        public IReadOnlyList<string> Names => m_savepoints.ConvertAll(savepoint => savepoint.Name).AsReadOnly();

        #endregion
    }
}
