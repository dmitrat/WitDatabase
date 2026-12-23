using System.Buffers;
using System.Buffers.Binary;
using System.IO.Hashing;
using System.Security.Cryptography;
using OutWit.Database.Core.Interfaces;

namespace OutWit.Database.Core.Storage;

/// <summary>
/// The format of a page journal: whole pages of one commit, and a record that says they are all there.
/// </summary>
/// <remarks>
/// <para>
/// Layout. The file begins with the commit record or with nothing valid. From <see cref="FRAMES_OFFSET"/>
/// on lie the frames: a page number, the batch it belongs to, a hash of the page, and the page.
/// </para>
/// <para>
/// <b>One flush is enough for frames and record together</b>, in whatever order the device writes them.
/// The record carries a digest of the page numbers and hashes of its frames, and the reader hashes every
/// page again, so a record that reached the disk before its pages is recognised and is not a commit.
/// </para>
/// <para>
/// Every batch draws a random number of its own and puts it into each frame and into each hash. A frame
/// left behind by an earlier batch can therefore not be taken for one of the present batch.
/// </para>
/// </remarks>
internal sealed class PageJournal : IDisposable
{
    #region Constants

    /// <summary>
    /// How much of the header page the record keeps as it was before the commit.
    /// </summary>
    public const int IDENTITY_SIZE = 512;

    private const int IDENTITY_OFFSET = 64;

    private const int RECORD_SIZE = IDENTITY_OFFSET + IDENTITY_SIZE + 8;

    private const int FRAME_HEADER_SIZE = 24;

    private const long FRAMES_OFFSET = 4096;

    // What a journal keeps after a commit. A larger one is cut, so that one large commit does not leave
    // its size behind for the rest of the session.
    private const long LENGTH_TO_KEEP = 4L * 1024 * 1024;

    private static ReadOnlySpan<byte> MAGIC => "WitDbPJ1"u8;

    #endregion

    #region Fields

    private readonly IPageJournalFile m_file;

    private readonly int m_pageSize;

    private readonly List<(long PageNumber, ulong Hash)> m_frames = [];

    private ulong m_batch;

    private bool m_disposed;

    #endregion

    #region Constructors

    /// <summary>
    /// Creates a journal over a file.
    /// </summary>
    /// <param name="file">Where the journal is kept. Owned by the journal.</param>
    /// <param name="pageSize">Size of a page of the storage, in bytes.</param>
    public PageJournal(IPageJournalFile file, int pageSize)
    {
        ArgumentNullException.ThrowIfNull(file);

        m_file = file;
        m_pageSize = pageSize;
        m_batch = NewBatch();
    }

    #endregion

    #region Functions

    /// <summary>
    /// Adds a page to the batch.
    /// </summary>
    /// <param name="pageNumber">Number of the page in the storage.</param>
    /// <param name="page">The page.</param>
    /// <returns>The slot the page went to.</returns>
    public int Append(long pageNumber, ReadOnlySpan<byte> page)
    {
        m_frames.Add((pageNumber, 0));

        try
        {
            Write(m_frames.Count - 1, pageNumber, page);
        }
        catch
        {
            m_frames.RemoveAt(m_frames.Count - 1);
            throw;
        }

        return m_frames.Count - 1;
    }

    /// <summary>
    /// Writes a page of the batch again, in the slot it has.
    /// </summary>
    /// <param name="slot">The slot.</param>
    /// <param name="page">The new content of the page.</param>
    public void Replace(int slot, ReadOnlySpan<byte> page)
    {
        Write(slot, m_frames[slot].PageNumber, page);
    }

    /// <summary>
    /// Reads a page of the batch.
    /// </summary>
    /// <param name="slot">The slot.</param>
    /// <param name="page">Receives the page.</param>
    /// <exception cref="InvalidDataException">The journal does not hold what was written to it.</exception>
    public void Read(int slot, Span<byte> page)
    {
        page = page[..m_pageSize];

        if (m_file.Read(FrameOffset(slot) + FRAME_HEADER_SIZE, page) != m_pageSize || HashOf(page) != m_frames[slot].Hash)
        {
            throw new InvalidDataException(
                $"The page journal does not hold page {m_frames[slot].PageNumber} as it was written.");
        }
    }

    /// <summary>
    /// Writes the commit record and makes the batch durable. When this returns, the batch is committed.
    /// </summary>
    /// <param name="pageCount">Size of the storage after the batch, in pages.</param>
    /// <param name="before">
    /// The beginning of the header page as it is before the batch is applied, <see cref="IDENTITY_SIZE"/> bytes.
    /// </param>
    public void Commit(long pageCount, ReadOnlySpan<byte> before)
    {
        Span<byte> record = stackalloc byte[RECORD_SIZE];
        record.Clear();

        MAGIC.CopyTo(record);
        BinaryPrimitives.WriteInt32LittleEndian(record[8..], m_pageSize);
        BinaryPrimitives.WriteInt32LittleEndian(record[12..], m_frames.Count);
        BinaryPrimitives.WriteInt64LittleEndian(record[16..], pageCount);
        BinaryPrimitives.WriteUInt64LittleEndian(record[24..], m_batch);
        BinaryPrimitives.WriteUInt64LittleEndian(record[32..], Digest());
        before[..IDENTITY_SIZE].CopyTo(record[IDENTITY_OFFSET..]);
        BinaryPrimitives.WriteUInt64LittleEndian(record[^8..], XxHash3.HashToUInt64(record[..^8]));

        m_file.Write(0, record);
        m_file.Flush();
    }

    /// <summary>
    /// Forgets the batch. The commit record is made invalid without waiting for the device: a record that
    /// comes back after a power failure only repeats what the storage already holds.
    /// </summary>
    public void Reset()
    {
        m_frames.Clear();
        m_batch = NewBatch();

        var length = m_file.Length;
        if (length == 0)
            return;

        Span<byte> record = stackalloc byte[RECORD_SIZE];
        record.Clear();
        m_file.Write(0, record);

        if (length > LENGTH_TO_KEEP)
            m_file.SetLength(FRAMES_OFFSET);
    }

    /// <summary>
    /// Reads the committed batch an interrupted session left behind.
    /// </summary>
    /// <param name="commit">What its record says.</param>
    /// <returns>True when there is a commit and every page of it is intact. The batch is then the present one.</returns>
    public bool TryRecover(out PageJournalCommit commit)
    {
        commit = default;

        Span<byte> record = stackalloc byte[RECORD_SIZE];

        if (m_file.Read(0, record) != RECORD_SIZE || !record[..8].SequenceEqual(MAGIC))
            return false;

        if (BinaryPrimitives.ReadUInt64LittleEndian(record[^8..]) != XxHash3.HashToUInt64(record[..^8]))
            return false;

        var pageSize = BinaryPrimitives.ReadInt32LittleEndian(record[8..]);
        var frameCount = BinaryPrimitives.ReadInt32LittleEndian(record[12..]);

        if (pageSize != m_pageSize)
        {
            throw new InvalidDataException(
                $"The page journal holds a commit with pages of {pageSize} bytes, and the database is being " +
                $"opened with {m_pageSize}. Open it with the page size and the encryption it was written with.");
        }

        m_batch = BinaryPrimitives.ReadUInt64LittleEndian(record[24..]);
        m_frames.Clear();

        if (!TryReadFrames(frameCount) || Digest() != BinaryPrimitives.ReadUInt64LittleEndian(record[32..]))
        {
            m_frames.Clear();
            m_batch = NewBatch();
            return false;
        }

        commit = new PageJournalCommit(
            BinaryPrimitives.ReadInt64LittleEndian(record[16..]),
            record.Slice(IDENTITY_OFFSET, IDENTITY_SIZE).ToArray());

        return true;
    }

    /// <summary>
    /// Removes the journal from the disk.
    /// </summary>
    public void Delete()
    {
        m_frames.Clear();
        m_file.Delete();
    }

    #endregion

    #region Tools

    private bool TryReadFrames(int frameCount)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(FrameSize);

        try
        {
            var frame = buffer.AsSpan(0, FrameSize);

            for (var slot = 0; slot < frameCount; slot++)
            {
                if (m_file.Read(FrameOffset(slot), frame) != FrameSize)
                    return false;

                var pageNumber = BinaryPrimitives.ReadInt64LittleEndian(frame);
                var batch = BinaryPrimitives.ReadUInt64LittleEndian(frame[8..]);
                var hash = BinaryPrimitives.ReadUInt64LittleEndian(frame[16..]);

                if (batch != m_batch || hash != HashOf(frame[FRAME_HEADER_SIZE..]))
                    return false;

                m_frames.Add((pageNumber, hash));
            }

            return true;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }

    private void Write(int slot, long pageNumber, ReadOnlySpan<byte> page)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(FrameSize);

        try
        {
            page = page[..m_pageSize];

            var frame = buffer.AsSpan(0, FrameSize);
            var hash = HashOf(page);

            BinaryPrimitives.WriteInt64LittleEndian(frame, pageNumber);
            BinaryPrimitives.WriteUInt64LittleEndian(frame[8..], m_batch);
            BinaryPrimitives.WriteUInt64LittleEndian(frame[16..], hash);
            page.CopyTo(frame[FRAME_HEADER_SIZE..]);

            m_file.Write(FrameOffset(slot), frame);
            m_frames[slot] = (pageNumber, hash);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }

    private ulong Digest()
    {
        var digest = new XxHash3((long)m_batch);
        Span<byte> entry = stackalloc byte[16];

        foreach (var (pageNumber, hash) in m_frames)
        {
            BinaryPrimitives.WriteInt64LittleEndian(entry, pageNumber);
            BinaryPrimitives.WriteUInt64LittleEndian(entry[8..], hash);
            digest.Append(entry);
        }

        return digest.GetCurrentHashAsUInt64();
    }

    private ulong HashOf(ReadOnlySpan<byte> page)
    {
        return XxHash3.HashToUInt64(page, (long)m_batch);
    }

    private long FrameOffset(int slot)
    {
        return FRAMES_OFFSET + (long)slot * FrameSize;
    }

    private static ulong NewBatch()
    {
        Span<byte> bytes = stackalloc byte[8];
        RandomNumberGenerator.Fill(bytes);
        return BinaryPrimitives.ReadUInt64LittleEndian(bytes);
    }

    #endregion

    #region IDisposable

    /// <inheritdoc/>
    public void Dispose()
    {
        if (m_disposed)
            return;

        m_disposed = true;
        m_file.Dispose();
    }

    #endregion

    #region Properties

    /// <summary>
    /// The page numbers of the batch, by slot.
    /// </summary>
    public IReadOnlyList<(long PageNumber, ulong Hash)> Frames => m_frames;

    private int FrameSize => FRAME_HEADER_SIZE + m_pageSize;

    #endregion
}
