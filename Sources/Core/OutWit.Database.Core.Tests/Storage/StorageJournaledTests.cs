using OutWit.Database.Core.Builder;
using OutWit.Database.Core.Storage;
using OutWit.Database.Core.Tests.Durability.Interruption;
using OutWit.Database.Core.Utils;

namespace OutWit.Database.Core.Tests.Storage;

/// <summary>
/// The page journal beside a database file: when it is there, whose it is, and what becomes of it.
/// </summary>
/// <remarks>
/// That a commit is whole or absent after an interruption is asked in
/// <see cref="CommitInterruptionTests"/>.
/// </remarks>
[TestFixture]
public sealed class StorageJournaledTests
{
    #region Constants

    private const int PAGE_SIZE = 4096;

    #endregion

    #region Fields

    private string m_directory = null!;

    private string m_path = null!;

    #endregion

    #region Setup

    [SetUp]
    public void Setup()
    {
        m_directory = Path.Combine(Path.GetTempPath(), $"pagejournal_{Guid.NewGuid():N}");
        Directory.CreateDirectory(m_directory);
        m_path = Path.Combine(m_directory, "test.witdb");
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(m_directory))
            Directory.Delete(m_directory, recursive: true);
    }

    #endregion

    #region Flush Tests

    [Test]
    public void AWriteReachesTheStorageOnlyWithTheFlushTest()
    {
        var media = new InterruptedMedia(PAGE_SIZE);
        using var storage = new StorageJournaled(media.OpenStorage(), media.OpenJournal());

        storage.SetSize(3);
        storage.WritePage(1, Page(7));

        Assert.Multiple(() =>
        {
            Assert.That(media.StorageImage.Length, Is.Zero, "nothing may reach the storage before the flush");
            Assert.That(storage.PageCount, Is.EqualTo(3));
            Assert.That(ReadPage(storage, 1), Is.EqualTo(Page(7)));
            Assert.That(ReadPage(storage, 2), Is.EqualTo(Page(0)), "allocated and not written");
        });

        storage.Flush();

        Assert.Multiple(() =>
        {
            Assert.That(media.StorageImage.Length, Is.EqualTo(3 * PAGE_SIZE));
            Assert.That(ReadPage(storage, 1), Is.EqualTo(Page(7)));
            Assert.That(storage.HasUnflushedWrites, Is.False);
        });
    }

    [Test]
    public void AFlushWithNothingToWriteTouchesNothingTest()
    {
        var media = new InterruptedMedia(PAGE_SIZE);
        using var storage = new StorageJournaled(media.OpenStorage(), media.OpenJournal());
        storage.WritePage(0, Page(1));
        storage.Flush();
        media.StartRecording();

        storage.Flush();

        Assert.That(media.Operations, Is.Zero);
    }

    [Test]
    public void WhatWasNotFlushedIsDroppedByTheCloseTest()
    {
        using (var storage = StorageJournaled.Open(m_path))
        {
            storage.WritePage(0, Page(1));
            storage.Flush();
            storage.WritePage(0, Page(2));
        }

        using var reopened = StorageJournaled.Open(m_path);
        Assert.That(ReadPage(reopened, 0), Is.EqualTo(Page(1)));
    }

    #endregion

    #region File Tests

    [Test]
    public void ACleanCloseLeavesNoJournalTest()
    {
        using (var database = WitDatabase.Create(m_path))
        {
            database.Put("key"u8.ToArray(), "value"u8.ToArray());
            database.Flush();

            Assert.That(File.Exists(JournalPath), Is.True, "the control: the database was written through the journal");
        }

        Assert.That(File.Exists(JournalPath), Is.False);
    }

    [Test]
    public void WithoutAtomicCommitThereIsNoJournalTest()
    {
        using var database = new WitDatabaseBuilder().WithFilePath(m_path).WithBTree().WithoutAtomicCommit().Build();
        database.Put("key"u8.ToArray(), "value"u8.ToArray());
        database.Flush();

        Assert.That(File.Exists(JournalPath), Is.False);
    }

    [Test]
    public void AnInterruptedCommitOnTheDiskIsBroughtToItsEndTest()
    {
        Interrupted(first: 1, second: 2).SaveTo(m_path);

        using (var storage = StorageJournaled.Open(m_path))
            Assert.That(ReadPage(storage, 1), Is.EqualTo(Page(2)));

        Assert.That(File.Exists(JournalPath), Is.False);
    }

    [Test]
    public void AJournalWithoutItsDatabaseIsRemovedTest()
    {
        Interrupted(first: 1, second: 2).SaveTo(m_path);
        File.Delete(m_path);

        using var storage = StorageJournaled.Open(m_path);

        // A new file has one page, and it is empty.
        Assert.Multiple(() =>
        {
            Assert.That(storage.PageCount, Is.EqualTo(1), "a deleted database may not come back out of its journal");
            Assert.That(ReadPage(storage, 0), Is.EqualTo(Page(0)));
            Assert.That(File.Exists(JournalPath), Is.False);
        });
    }

    [Test]
    public void DeletingADatabaseDeletesItsJournalTest()
    {
        Interrupted(first: 1, second: 2).SaveTo(m_path);

        DatabaseFiles.Delete(m_path);

        Assert.That(File.Exists(JournalPath), Is.False);
    }

    #endregion

    #region Refusal Tests

    [Test]
    public void TheJournalOfAnotherDatabaseIsRefusedAndNothingIsChangedTest()
    {
        var other = new InterruptedMedia(PAGE_SIZE);
        using (var storage = new StorageJournaled(other.OpenStorage(), other.OpenJournal()))
        {
            storage.WritePage(0, Page(50));
            storage.WritePage(1, Page(51));
            storage.Flush();
        }

        Interrupted(first: 1, second: 2).SaveTo(m_path);
        File.WriteAllBytes(m_path, other.StorageImage.ToArray());
        var journal = File.ReadAllBytes(JournalPath);

        Assert.Throws<InvalidDataException>(() => StorageJournaled.Open(m_path));

        Assert.Multiple(() =>
        {
            Assert.That(File.ReadAllBytes(m_path), Is.EqualTo(other.StorageImage.ToArray()));
            Assert.That(File.ReadAllBytes(JournalPath), Is.EqualTo(journal), "it may hold a commit, so it is not dropped either");
        });
    }

    [Test]
    public void AJournalWithPagesOfAnotherSizeIsRefusedTest()
    {
        Interrupted(first: 1, second: 2).SaveTo(m_path);

        Assert.Throws<InvalidDataException>(() => StorageJournaled.Open(m_path, pageSize: 8192));
    }

    [Test]
    public void AReadOnlyDatabaseIsReadThroughTheJournalTest()
    {
        var media = Interrupted(first: 1, second: 2);
        media.SaveTo(m_path);

        using (var storage = new StorageJournaled(
                   new StorageFile(m_path, PAGE_SIZE, readOnly: true), new PageJournalFileDisk(JournalPath, readOnly: true)))
        {
            Assert.That(ReadPage(storage, 1), Is.EqualTo(Page(2)));
        }

        Assert.Multiple(() =>
        {
            Assert.That(File.ReadAllBytes(m_path), Is.EqualTo(media.StorageImage.ToArray()));
            Assert.That(File.ReadAllBytes(JournalPath), Is.EqualTo(media.JournalImage.ToArray()));
        });
    }

    #endregion

    #region Tools

    /// <summary>
    /// A storage whose second commit is in the journal and in none of its pages.
    /// </summary>
    private static InterruptedMedia Interrupted(byte first, byte second)
    {
        var media = new InterruptedMedia(PAGE_SIZE);
        var storage = new StorageJournaled(media.OpenStorage(), media.OpenJournal());

        foreach (var value in new[] { first, second })
        {
            media.StartRecording();
            storage.WritePage(0, Page((byte)(100 + value)));
            storage.WritePage(1, Page(value));
            storage.Flush();
        }

        var journaled = media.Log.TakeWhile(operation => operation is not { IsJournal: true, Kind: MediaOperationKind.Flush }).Count() + 1;
        return media.Killed(journaled);
    }

    private static byte[] Page(byte value)
    {
        var page = new byte[PAGE_SIZE];
        page.AsSpan().Fill(value);
        return page;
    }

    private static byte[] ReadPage(StorageJournaled storage, long pageNumber)
    {
        var page = new byte[PAGE_SIZE];
        storage.ReadPage(pageNumber, page);
        return page;
    }

    #endregion

    #region Properties

    private string JournalPath => DatabaseFiles.GetPageJournalPath(m_path)!;

    #endregion
}
