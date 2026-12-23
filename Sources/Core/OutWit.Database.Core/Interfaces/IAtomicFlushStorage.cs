namespace OutWit.Database.Core.Interfaces;

/// <summary>
/// A storage whose <see cref="IStorage.Flush"/> makes everything written since the last one durable
/// as a whole: after an interruption at any point the storage holds either all of it or none of it.
/// </summary>
/// <remarks>
/// A storage that wraps another one passes the answer of the inner storage on. The page manager asks,
/// because an ordinary storage needs the pages made durable before the header is written, while here
/// that extra flush would split one commit into two.
/// </remarks>
public interface IAtomicFlushStorage
{
    /// <summary>
    /// Whether a flush is atomic.
    /// </summary>
    bool IsFlushAtomic { get; }

    /// <summary>
    /// Whether anything has been written since the last flush.
    /// </summary>
    bool HasUnflushedWrites { get; }
}
