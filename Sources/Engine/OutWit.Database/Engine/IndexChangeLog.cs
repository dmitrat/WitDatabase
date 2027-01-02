namespace OutWit.Database.Engine;

/// <summary>
/// Remembers what a transaction did to the secondary indexes, so that a rollback can undo it.
/// </summary>
/// <remarks>
/// The indexes are stores of their own, and a transaction does not reach them: an entry is written the
/// moment its row is. Rolling the transaction back returned the rows and left the entries, in 15.1.0
/// and before. A row whose indexed value had been changed was no longer found by its value, a deleted
/// one neither, a <c>UNIQUE</c> column refused a value that no row held and accepted one that a row did.
/// </remarks>
internal sealed class IndexChangeLog
{
    #region Fields

    private readonly List<IndexChange> m_changes = [];

    #endregion

    #region Functions

    /// <summary>
    /// Remembers an entry that was added.
    /// </summary>
    /// <param name="indexName">The index.</param>
    /// <param name="indexKey">The key of the entry.</param>
    /// <param name="primaryKey">The row the entry names.</param>
    public void Added(string indexName, byte[] indexKey, byte[] primaryKey)
    {
        m_changes.Add(new IndexChange(IndexChangeKind.Added, indexName, indexKey, primaryKey));
    }

    /// <summary>
    /// Remembers an entry that was there and was removed.
    /// </summary>
    /// <param name="indexName">The index.</param>
    /// <param name="indexKey">The key of the entry.</param>
    /// <param name="primaryKey">The row the entry named.</param>
    public void Removed(string indexName, byte[] indexKey, byte[] primaryKey)
    {
        m_changes.Add(new IndexChange(IndexChangeKind.Removed, indexName, indexKey, primaryKey));
    }

    /// <summary>
    /// Remembers that an index was created, dropped, emptied or built anew.
    /// </summary>
    /// <param name="indexName">The index.</param>
    public void Replaced(string indexName)
    {
        m_changes.Add(new IndexChange(IndexChangeKind.Replaced, indexName, [], []));
    }

    /// <summary>
    /// Gives the changes made since a position, the newest first, and forgets them.
    /// </summary>
    /// <param name="position">What <see cref="Count"/> was at the moment to return to.</param>
    /// <returns>The changes in the order in which they are to be undone.</returns>
    public IReadOnlyList<IndexChange> TakeSince(int position)
    {
        if (position >= m_changes.Count)
            return [];

        var changes = m_changes.GetRange(position, m_changes.Count - position);
        m_changes.RemoveRange(position, m_changes.Count - position);
        changes.Reverse();

        return changes;
    }

    /// <summary>
    /// Forgets everything: the changes are there to stay.
    /// </summary>
    public void Clear()
    {
        m_changes.Clear();
    }

    #endregion

    #region Properties

    /// <summary>
    /// The number of changes remembered, which is also the position of the next one.
    /// </summary>
    public int Count => m_changes.Count;

    #endregion
}
