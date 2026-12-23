using OutWit.Database.Core.Builder;
using Utf8 = System.Text.Encoding;

namespace OutWit.Database.Core.Tests.Durability.Interruption;

/// <summary>
/// The flush of one transaction makes everything durable that is in the store, so it must not find
/// another transaction in the middle of putting its versions there.
/// </summary>
[TestFixture]
[Category("Durability")]
public sealed class ConcurrentCommitInterruptionTests
{
    #region Constants

    private const int PAGE_SIZE = 4096;

    private const int WRITERS = 4;

    private const int COMMITS = 12;

    private const int KEYS = 120;

    #endregion

    #region Tests

    [Test]
    public void NoInterruptionLeavesPartOfAConcurrentTransactionTest([Values] bool isAsync)
    {
        var media = new InterruptedMedia(PAGE_SIZE);
        var database = Open(media);
        database.Flush();
        media.StartRecording();

        using var start = new Barrier(WRITERS);

        var writers = Enumerable.Range(0, WRITERS).Select(writer => Task.Factory.StartNew(async () =>
        {
            start.SignalAndWait();

            for (var commit = 0; commit < COMMITS; commit++)
            {
                using var transaction = database.BeginTransaction();

                for (var key = 0; key < KEYS; key++)
                    transaction.Put(Key(writer, commit, key), Utf8.UTF8.GetBytes($"value {key}"));

                if (isAsync)
                    await transaction.CommitAsync();
                else
                    transaction.Commit();
            }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap()).ToArray();

        Task.WaitAll(writers);

        var partly = new List<string>();
        var flushes = Enumerable.Range(1, media.Operations)
            .Where(i => media.Log[i - 1] is { Kind: MediaOperationKind.Flush, IsJournal: true })
            .ToArray();

        // What a commit is: the state after each flush of the journal.
        foreach (var operations in flushes)
        {
            using var interrupted = Open(media.Killed(operations));

            for (var writer = 0; writer < WRITERS; writer++)
            {
                for (var commit = 0; commit < COMMITS; commit++)
                {
                    var present = Enumerable.Range(0, KEYS).Count(key => interrupted.Get(Key(writer, commit, key)) != null);

                    if (present != 0 && present != KEYS)
                        partly.Add($"after {operations}: transaction {writer}/{commit} has {present} of {KEYS} keys");
                }
            }
        }

        TestContext.Out.WriteLine($"{flushes.Length} commits on the disk, {partly.Count} with part of a transaction");

        Assert.Multiple(() =>
        {
            Assert.That(flushes, Has.Length.GreaterThan(5));
            Assert.That(partly, Is.Empty);
        });
    }

    #endregion

    #region Tools

    private static WitDatabase Open(InterruptedMedia media)
    {
        return new WitDatabaseBuilder()
            .WithBTree()
            .WithStorage(media.OpenStorage(), media.OpenJournal())
            .WithMvcc()
            .Build();
    }

    private static byte[] Key(int writer, int commit, int key)
    {
        return Utf8.UTF8.GetBytes($"{key:D4}-{writer}-{commit:D3}");
    }

    #endregion
}
