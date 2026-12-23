namespace OutWit.Database.Core.Storage;

/// <summary>
/// What the commit record of a page journal says about the storage it belongs to.
/// </summary>
/// <param name="PageCount">Size of the storage after the commit, in pages.</param>
/// <param name="Before">The beginning of the header page as it was before the commit was applied.</param>
internal readonly record struct PageJournalCommit(long PageCount, byte[] Before);
