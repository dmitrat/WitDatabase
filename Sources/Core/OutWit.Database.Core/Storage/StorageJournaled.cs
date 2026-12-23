using System.Buffers;
using OutWit.Database.Core.Interfaces;
using OutWit.Database.Core.Utils;

namespace OutWit.Database.Core.Storage;

/// <summary>
/// Gives another storage an atomic <see cref="Flush"/>: everything written since the last one reaches
/// the storage as a whole or not at all, whatever interrupts it.
/// </summary>
/// <remarks>
/// <para>
/// <b>Until a flush the storage underneath is not touched.</b> A page written goes to a page journal
/// beside it and is read back from there, so a page the cache has evicted in the middle of a transaction
/// does not replace the committed one.
/// </para>
/// <para>
/// A flush has three steps. The journal gets a commit record and is made durable: from here on the
/// commit exists. The pages are copied to their places, and the storage is made durable. The record is
/// made invalid. An interruption before the end of the first step leaves a storage nothing was written
/// to; one after it leaves a journal from which the next open repeats the second step, as often as it
/// takes, because the journal holds whole pages and not changes.
/// </para>
/// <para>
/// <b>It lies under the encryption</b>, so the journal holds the same encrypted pages as the database.
/// What the encryption writes for itself, the block of nonce numbers it reserves, goes past the journal
/// to the storage: a number once handed out must never be taken back, and this layer takes back whatever
/// was not committed.
/// </para>
/// <para>
/// <b>A journal belongs to one state of one database.</b> The record keeps the beginning of the header
/// page as it was before the commit, the batch holds it as it is afterwards, and the header changes with
/// every commit. A journal that does not fit is refused with an error: applying it would destroy the
/// database it does not belong to, and dropping it could lose a commit.
/// </para>
/// </remarks>
public sealed class StorageJournaled : IStorage, IAtomicFlushStorage
{
    #region Constants

    // A device writes a sector as a whole and a page in parts.
    private const int SECTOR_SIZE = 512;

    #endregion

    #region Fields

    private readonly IStorage m_storage;

    private readonly PageJournal m_journal;

    private readonly long m_headerPage;

    /// <summary>
    /// Held by a writer and by a whole flush. Taken before <see cref="m_lock"/>.
    /// </summary>
    private readonly Lock m_writeLock = new();

    /// <summary>
    /// Guards the index. A reader holds it while it reads a page from the journal, so that a slot is not
    /// used again under it.
    /// </summary>
    private readonly Lock m_lock = new();

    private readonly Dictionary<long, int> m_slots = [];

    private long? m_pageCount;

    private bool m_isCommitted;

    private bool m_disposed;

    #endregion

    #region Constructors

    /// <summary>
    /// Puts a journal in front of a storage, and first brings to its end a commit that an earlier session
    /// left unfinished.
    /// </summary>
    /// <param name="storage">The storage. Owned by this one.</param>
    /// <param name="journal">Where the journal is kept. Owned by this storage.</param>
    /// <param name="headerPage">Number of the page the database header is in: 0, or 1 behind a crypto preamble.</param>
    /// <exception cref="InvalidDataException">The journal belongs to another database or to another state of this one.</exception>
    public StorageJournaled(IStorage storage, IPageJournalFile journal, long headerPage = 0)
    {
        ArgumentNullException.ThrowIfNull(storage);
        ArgumentNullException.ThrowIfNull(journal);
        ArgumentOutOfRangeException.ThrowIfNegative(headerPage);

        m_storage = storage;
        m_journal = new PageJournal(journal, storage.PageSize);
        m_headerPage = headerPage;

        Recover();
    }

    #endregion

    #region Open

    /// <summary>
    /// Opens or creates a database file with its page journal beside it.
    /// </summary>
    /// <param name="path">Path of the database file.</param>
    /// <param name="pageSize">Page size in bytes.</param>
    /// <returns>The storage.</returns>
    public static StorageJournaled Open(string path, int pageSize = DatabaseConstants.DEFAULT_PAGE_SIZE)
    {
        var journal = OpenJournal(path);
        StorageFile? storage = null;

        try
        {
            storage = new StorageFile(path, pageSize);
            return new StorageJournaled(storage, journal);
        }
        catch
        {
            storage?.Dispose();
            journal.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Opens the page journal of a database file. Call it before the file is opened: a journal without
    /// its database is a leftover of one that was deleted, and it is removed here.
    /// </summary>
    /// <param name="path">Path of the database file.</param>
    /// <returns>The journal.</returns>
    public static IPageJournalFile OpenJournal(string path)
    {
        var journalPath = DatabaseFiles.GetPageJournalPath(path)!;
        var database = new FileInfo(path);

        if ((!database.Exists || database.Length == 0) && File.Exists(journalPath))
            File.Delete(journalPath);

        return new PageJournalFileDisk(journalPath);
    }

    #endregion

    #region Read

    /// <inheritdoc/>
    public void ReadPage(long pageNumber, Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);

        if (!TryReadJournaled(pageNumber, buffer))
            m_storage.ReadPage(pageNumber, buffer);
    }

    /// <inheritdoc/>
    public ValueTask ReadPageAsync(long pageNumber, Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();

        return TryReadJournaled(pageNumber, buffer.Span)
            ? ValueTask.CompletedTask
            : m_storage.ReadPageAsync(pageNumber, buffer, cancellationToken);
    }

    private bool TryReadJournaled(long pageNumber, Span<byte> buffer)
    {
        lock (m_lock)
        {
            if (m_slots.TryGetValue(pageNumber, out var slot))
            {
                m_journal.Read(slot, buffer);
                return true;
            }

            // Behind the end of the storage and in front of the end this batch gives it: a page that has
            // been allocated and not written yet.
            if (pageNumber >= m_storage.PageCount && pageNumber < m_pageCount)
            {
                buffer[..PageSize].Clear();
                return true;
            }

            return false;
        }
    }

    #endregion

    #region Write

    /// <inheritdoc/>
    public void WritePage(long pageNumber, ReadOnlySpan<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        ArgumentOutOfRangeException.ThrowIfNegative(pageNumber);

        lock (m_writeLock)
        {
            // The slots of a commit that is not in the storage yet must not be written over.
            CompleteCommit();

            lock (m_lock)
            {
                if (m_slots.TryGetValue(pageNumber, out var slot))
                    m_journal.Replace(slot, buffer);
                else
                    m_slots[pageNumber] = m_journal.Append(pageNumber, buffer);
            }
        }
    }

    /// <inheritdoc/>
    public ValueTask WritePageAsync(long pageNumber, ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        WritePage(pageNumber, buffer.Span);
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc/>
    public void SetSize(long pageCount)
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        ArgumentOutOfRangeException.ThrowIfNegative(pageCount);

        lock (m_writeLock)
        {
            CompleteCommit();

            lock (m_lock)
                m_pageCount = pageCount;
        }
    }

    #endregion

    #region Flush

    /// <inheritdoc/>
    public void Flush()
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);

        lock (m_writeLock)
        {
            CompleteCommit();

            if (m_slots.Count == 0)
            {
                ApplySize();
                return;
            }

            var pageCount = Math.Max(PageCount, m_slots.Keys.Max() + 1);

            m_journal.Commit(pageCount, StoredIdentity());

            m_pageCount = pageCount;
            m_isCommitted = true;

            CompleteCommit();
        }
    }

    /// <inheritdoc/>
    public ValueTask FlushAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Flush();
        return ValueTask.CompletedTask;
    }

    #endregion

    #region Tools

    /// <summary>
    /// Copies a committed batch to its places. Can be repeated: whatever part of it is in the storage
    /// already is written again with the same content.
    /// </summary>
    private void CompleteCommit()
    {
        if (!m_isCommitted)
            return;

        if (m_pageCount > m_storage.PageCount)
            m_storage.SetSize(m_pageCount.Value);

        var buffer = ArrayPool<byte>.Shared.Rent(PageSize);

        try
        {
            var page = buffer.AsSpan(0, PageSize);

            foreach (var (pageNumber, slot) in m_slots.OrderBy(entry => entry.Key))
            {
                m_journal.Read(slot, page);
                m_storage.WritePage(pageNumber, page);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }

        m_storage.Flush();

        lock (m_lock)
        {
            m_slots.Clear();
            m_pageCount = null;
            m_isCommitted = false;
            m_journal.Reset();
        }
    }

    private void ApplySize()
    {
        if (m_pageCount > m_storage.PageCount)
        {
            m_storage.SetSize(m_pageCount.Value);
            m_storage.Flush();
        }

        lock (m_lock)
            m_pageCount = null;
    }

    private void Recover()
    {
        if (!m_journal.TryRecover(out var commit))
        {
            if (!IsReadOnly)
                m_journal.Reset();

            return;
        }

        for (var slot = 0; slot < m_journal.Frames.Count; slot++)
            m_slots[m_journal.Frames[slot].PageNumber] = slot;

        if (!IsStorageOf(commit))
        {
            throw new InvalidDataException(
                "The page journal beside this database holds a commit that belongs to another database or to " +
                "another state of this one, so it was not applied and nothing was changed. If the database file " +
                "was put here by hand, for example from a backup, delete the journal that lies beside it.");
        }

        m_pageCount = commit.PageCount;
        m_isCommitted = true;

        // A storage that may not be written is read through the journal instead.
        if (!IsReadOnly)
            CompleteCommit();
    }

    /// <summary>
    /// Whether the storage is in the state the commit was made for, or on the way from it to the state
    /// after the commit.
    /// </summary>
    /// <remarks>
    /// The two are compared by the sectors of the device and not as a whole. Behind a crypto preamble the
    /// header page does not begin where a sector does, so a power failure while it was being written can
    /// leave the old and the new state side by side, and that is exactly a storage to be recovered.
    /// </remarks>
    private bool IsStorageOf(PageJournalCommit commit)
    {
        ReadOnlySpan<byte> stored = StoredIdentity();
        ReadOnlySpan<byte> before = commit.Before;
        ReadOnlySpan<byte> after = JournaledIdentity() ?? commit.Before;

        var pageOffset = m_headerPage * PageSize;

        for (var start = 0; start < stored.Length;)
        {
            var length = Math.Min(SECTOR_SIZE - (int)((pageOffset + start) % SECTOR_SIZE), stored.Length - start);
            var sector = stored.Slice(start, length);

            if (!sector.SequenceEqual(before.Slice(start, length)) && !sector.SequenceEqual(after.Slice(start, length)))
                return false;

            start += length;
        }

        return true;
    }

    private byte[] StoredIdentity()
    {
        var page = new byte[Math.Max(PageSize, PageJournal.IDENTITY_SIZE)];

        if (m_headerPage < m_storage.PageCount)
            m_storage.ReadPage(m_headerPage, page.AsSpan(0, PageSize));

        return page[..PageJournal.IDENTITY_SIZE];
    }

    private byte[]? JournaledIdentity()
    {
        if (!m_slots.TryGetValue(m_headerPage, out var slot))
            return null;

        var page = new byte[Math.Max(PageSize, PageJournal.IDENTITY_SIZE)];
        m_journal.Read(slot, page.AsSpan(0, PageSize));

        return page[..PageJournal.IDENTITY_SIZE];
    }

    #endregion

    #region IDisposable

    /// <summary>
    /// Closes the storage. What was written and not flushed is dropped, as an interruption would drop it.
    /// </summary>
    public void Dispose()
    {
        lock (m_writeLock)
        {
            if (m_disposed)
                return;

            m_disposed = true;

            try
            {
                // A commit that could not be copied to its places stays in the journal for the next open.
                if (!m_isCommitted && !IsReadOnly)
                    m_journal.Delete();
            }
            finally
            {
                m_journal.Dispose();
                m_storage.Dispose();
            }
        }
    }

    #endregion

    #region Properties

    /// <inheritdoc/>
    public bool IsFlushAtomic => true;

    /// <inheritdoc/>
    public bool HasUnflushedWrites
    {
        get
        {
            lock (m_lock)
                return m_slots.Count > 0;
        }
    }

    /// <inheritdoc/>
    public int PageSize => m_storage.PageSize;

    /// <inheritdoc/>
    public long PageCount
    {
        get
        {
            lock (m_lock)
                return m_pageCount ?? m_storage.PageCount;
        }
    }

    /// <inheritdoc/>
    public bool IsReadOnly => m_storage.IsReadOnly;

    /// <summary>
    /// The key of the storage underneath. The journal is a way to write to it and not another kind of
    /// storage, so a database is the same with it and without it.
    /// </summary>
    public string ProviderKey => m_storage.ProviderKey;

    #endregion
}
