namespace OutWit.Database.Core.Interfaces;

/// <summary>
/// The place a page journal is kept in. A database in a file has one beside it; supply an
/// implementation together with a storage of your own to give that storage atomic commits.
/// </summary>
/// <remarks>
/// It has to outlive an interruption together with the storage: a journal kept in memory for a storage
/// on a disk protects nothing. Calls are never concurrent.
/// </remarks>
public interface IPageJournalFile : IDisposable
{
    /// <summary>
    /// Reads from an offset.
    /// </summary>
    /// <param name="offset">Where to start, in bytes.</param>
    /// <param name="buffer">Receives the data.</param>
    /// <returns>How many bytes were there to read; fewer than asked for at the end of the journal.</returns>
    int Read(long offset, Span<byte> buffer);

    /// <summary>
    /// Writes at an offset. The journal grows when the write ends behind its end.
    /// </summary>
    /// <param name="offset">Where to start, in bytes.</param>
    /// <param name="data">The data.</param>
    void Write(long offset, ReadOnlySpan<byte> data);

    /// <summary>
    /// Makes everything written so far durable. Returns only when it is.
    /// </summary>
    void Flush();

    /// <summary>
    /// Cuts the journal to a length.
    /// </summary>
    /// <param name="length">The new length, in bytes.</param>
    void SetLength(long length);

    /// <summary>
    /// Removes the journal. A later write begins a new one.
    /// </summary>
    void Delete();

    /// <summary>
    /// The length in bytes; zero when there is no journal.
    /// </summary>
    long Length { get; }
}
