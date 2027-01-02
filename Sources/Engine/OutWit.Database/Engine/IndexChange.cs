namespace OutWit.Database.Engine;

/// <summary>
/// One change made to a secondary index, with what is needed to take it back.
/// </summary>
/// <param name="Kind">What was done.</param>
/// <param name="IndexName">The index it was done to.</param>
/// <param name="IndexKey">The key of the entry; empty for <see cref="IndexChangeKind.Replaced"/>.</param>
/// <param name="PrimaryKey">The row the entry names; empty for <see cref="IndexChangeKind.Replaced"/>.</param>
internal readonly record struct IndexChange(IndexChangeKind Kind, string IndexName, byte[] IndexKey, byte[] PrimaryKey);

/// <summary>
/// What can happen to a secondary index inside a transaction.
/// </summary>
internal enum IndexChangeKind
{
    /// <summary>An entry was added.</summary>
    Added,

    /// <summary>An entry that was there was removed.</summary>
    Removed,

    /// <summary>The index was created, dropped, emptied or built anew: there is no entry to put back.</summary>
    Replaced
}
