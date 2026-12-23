using OutWit.Database.Core.Interfaces;
using OutWit.Database.Core.Utils;

namespace OutWit.Database.Core.Tests.Durability.Interruption;

/// <summary>
/// A storage and a page journal that write down every operation, so that the state of both can be made
/// again as it was at any moment - and as a power failure at that moment would have left it.
/// </summary>
/// <remarks>
/// <see cref="PowerCutStorage"/> asks whether a commit reached the disk at all. It moves everything at
/// once when it is flushed, so a commit has no middle there. This model has nothing but middles.
/// </remarks>
internal sealed class InterruptedMedia
{
    #region Constants

    public const int SECTOR = 512;

    #endregion

    #region Fields

    private readonly List<MediaOperation> m_log = [];

    private readonly int m_pageSize;

    private MediaImage m_storageStart;

    private MediaImage m_journalStart;

    #endregion

    #region Constructors

    public InterruptedMedia(int pageSize)
        : this(pageSize, new MediaImage(), new MediaImage())
    {
    }

    private InterruptedMedia(int pageSize, MediaImage storage, MediaImage journal)
    {
        m_pageSize = pageSize;
        StorageImage = storage;
        JournalImage = journal;
        m_storageStart = storage.Clone();
        m_journalStart = journal.Clone();
    }

    #endregion

    #region Functions

    /// <summary>
    /// What the database opens. Disposing them changes nothing here: a process that was killed does not
    /// close its files.
    /// </summary>
    public IStorage OpenStorage() => new InterruptedStorage(this, m_pageSize);

    public IPageJournalFile OpenJournal() => new InterruptedJournalFile(this);

    /// <summary>
    /// Forgets the operations so far: the interruptions are counted from here.
    /// </summary>
    public void StartRecording()
    {
        m_log.Clear();
        m_storageStart = StorageImage.Clone();
        m_journalStart = JournalImage.Clone();
    }

    public void Record(MediaOperation operation)
    {
        m_log.Add(operation);
        operation.ApplyTo(ImageOf(operation.IsJournal));
    }

    /// <summary>
    /// The process was killed after a number of operations. With <paramref name="torn"/>, in the middle of
    /// the next one.
    /// </summary>
    public InterruptedMedia Killed(int operations, bool torn = false)
    {
        var storage = m_storageStart.Clone();
        var journal = m_journalStart.Clone();

        for (var i = 0; i < operations; i++)
            m_log[i].ApplyTo(m_log[i].IsJournal ? journal : storage);

        if (torn && operations < m_log.Count)
        {
            var next = m_log[operations];
            next.ApplyFirstHalfTo(next.IsJournal ? journal : storage);
        }

        return new InterruptedMedia(m_pageSize, storage, journal);
    }

    /// <summary>
    /// The power went after a number of operations: of what each file got after its last flush, any part
    /// is there, by sectors and in any order.
    /// </summary>
    public InterruptedMedia PowerLost(int operations, Random random)
    {
        var storage = m_storageStart.Clone();
        var journal = m_journalStart.Clone();

        foreach (var isJournal in new[] { false, true })
        {
            var image = isJournal ? journal : storage;
            var durable = -1;

            for (var i = 0; i < operations; i++)
            {
                if (m_log[i].IsJournal == isJournal && m_log[i].Kind == MediaOperationKind.Flush)
                    durable = i;
            }

            // Everything, nothing or a part: a plain coin for each sector would almost never leave the
            // rare states in which one file is complete and the other is not.
            var share = random.Next(4) switch { 0 => 0.0, 1 => 1.0, 2 => 0.9, _ => 0.5 };

            for (var i = 0; i < operations; i++)
            {
                if (m_log[i].IsJournal != isJournal)
                    continue;

                if (i <= durable)
                    m_log[i].ApplyTo(image);
                else
                    m_log[i].ApplySectorsTo(image, () => random.NextDouble() < share);
            }
        }

        return new InterruptedMedia(m_pageSize, storage, journal);
    }

    /// <summary>
    /// Puts both files on the disk, as an interruption would have left them there.
    /// </summary>
    public void SaveTo(string path)
    {
        File.WriteAllBytes(path, StorageImage.ToArray());
        File.WriteAllBytes(DatabaseFiles.GetPageJournalPath(path)!, JournalImage.ToArray());
    }

    #endregion

    #region Tools

    private MediaImage ImageOf(bool isJournal) => isJournal ? JournalImage : StorageImage;

    #endregion

    #region Properties

    public int Operations => m_log.Count;

    public IReadOnlyList<MediaOperation> Log => m_log;

    public MediaImage StorageImage { get; }

    public MediaImage JournalImage { get; }

    #endregion
}
