using OutWit.Database.Core.Comparers;

namespace OutWit.Database.Core.Transactions
{
    /// <summary>
    /// A savepoint within a transaction: what every key changed since it held before the change.
    /// </summary>
    /// <remarks>
    /// In 15.1.0 and before a savepoint was a copy of all the transaction had written by then, so each
    /// one cost as much as the whole transaction before it. What is kept now is paid for by the keys that
    /// change after it, which is what lets the engine set one before every statement.
    /// </remarks>
    internal sealed class Savepoint
    {
        #region Fields

        private readonly Dictionary<byte[], (byte[]? NewValue, byte[]? OldValue)?> m_before = new(ByteArrayComparer.Default);

        #endregion

        #region Constructors

        /// <summary>
        /// Creates a savepoint at which nothing has changed yet.
        /// </summary>
        /// <param name="name">The name of the savepoint.</param>
        public Savepoint(string name)
        {
            Name = name;
        }

        #endregion

        #region Functions

        /// <summary>
        /// Remembers what a key held, unless it is remembered from an earlier moment already.
        /// </summary>
        /// <param name="key">The key about to change.</param>
        /// <param name="entry">What the transaction had for it, or null when it had not touched it.</param>
        public void Remember(byte[] key, (byte[]? NewValue, byte[]? OldValue)? entry)
        {
            m_before.TryAdd(key, entry);
        }

        /// <summary>
        /// Forgets what has been remembered: the transaction is back at this savepoint.
        /// </summary>
        public void Clear()
        {
            m_before.Clear();
        }

        #endregion

        #region Properties

        /// <summary>
        /// Gets the name of the savepoint.
        /// </summary>
        public string Name { get; }

        /// <summary>
        /// Gets what each key changed since the savepoint held at it. Null is a key the transaction
        /// had not touched by then.
        /// </summary>
        public IReadOnlyDictionary<byte[], (byte[]? NewValue, byte[]? OldValue)?> Before => m_before;

        #endregion
    }
}
