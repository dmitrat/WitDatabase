using OutWit.Database.Core.Builder;
using Utf8 = System.Text.Encoding;

namespace OutWit.Database.Core.Tests.Durability.Interruption;

/// <summary>
/// A commit interrupted at every single operation on the disk leaves the whole transaction or none of it.
/// </summary>
/// <remarks>
/// <see cref="WithoutTheJournalAnInterruptionIsSeenTest"/> is the control of this fixture: the same
/// interruptions without the page journal have to find damage, or the model finds nothing at all.
/// </remarks>
[TestFixture]
[Category("Durability")]
public sealed class CommitInterruptionTests
{
    #region Constants

    private const int PAGE_SIZE = 4096;

    private const int ENCRYPTION_OVERHEAD = 28;

    private const int UNTOUCHED_ROWS = 60;

    private static readonly byte[] KEY = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();

    #endregion

    #region Fields

    private int m_checks;

    #endregion

    #region Commit Tests

    [Test]
    public void KilledAtEveryOperationTest(
        [Values] bool mvcc, [Values] bool encrypted, [Values] Rows rows, [Values(1000, 8)] int cacheSize)
    {
        var scenario = new Scenario(mvcc, encrypted, rows, cacheSize);
        var (media, returnedAt) = RecordCommit(scenario);
        var damage = new List<string>();

        foreach (var operations in Moments(media))
        {
            Check(scenario, media.Killed(operations), operations >= returnedAt, $"killed after {operations}", damage);
            Check(scenario, media.Killed(operations, torn: true), operations >= returnedAt, $"killed inside {operations}", damage);
        }

        Report(media, damage);
        Assert.That(damage, Is.Empty);
    }

    [Test]
    public void PowerLostAtEveryOperationTest(
        [Values] bool mvcc, [Values] bool encrypted, [Values] Rows rows, [Values(1000, 8)] int cacheSize)
    {
        var scenario = new Scenario(mvcc, encrypted, rows, cacheSize);
        var (media, returnedAt) = RecordCommit(scenario);
        var damage = new List<string>();
        var random = new Random(20261223);

        foreach (var operations in Moments(media))
        {
            for (var attempt = 0; attempt < (scenario.Rows == Rows.Large ? 2 : 4); attempt++)
                Check(scenario, media.PowerLost(operations, random), operations >= returnedAt, $"power lost after {operations}", damage);
        }

        Report(media, damage);
        Assert.That(damage, Is.Empty);
    }

    [Test]
    public void WithoutTheJournalAnInterruptionIsSeenTest([Values] bool mvcc, [Values] bool encrypted, [Values] Rows rows)
    {
        var scenario = new Scenario(mvcc, encrypted, rows, 1000, HasJournal: false);
        var (media, returnedAt) = RecordCommit(scenario);
        var damage = new List<string>();

        for (var operations = 0; operations <= media.Operations; operations++)
            Check(scenario, media.Killed(operations), operations >= returnedAt, $"killed after {operations}", damage);

        Report(media, damage);
        Assert.That(damage, Is.Not.Empty);
    }

    #endregion

    #region Recovery Tests

    [Test]
    public void RecoveryInterruptedAtEveryOperationTest([Values] bool mvcc, [Values] bool encrypted, [Values] Rows rows)
    {
        var scenario = new Scenario(mvcc, encrypted, rows, 1000);
        var (media, returnedAt) = RecordCommit(scenario);
        var damage = new List<string>();
        var random = new Random(20261223);
        var recoveries = new List<(int Operations, InterruptedMedia Media)>();

        for (var operations = 0; operations <= media.Operations; operations++)
        {
            var interrupted = media.Killed(operations);
            interrupted.StartRecording();

            // Opened and killed again before anything is written by the caller.
            Open(scenario, interrupted);

            if (interrupted.Operations >= 5)
                recoveries.Add((operations, interrupted));
        }

        // They differ only in how many pages had been copied before the first interruption: the first
        // one, the last one and one between them say as much as all of them.
        foreach (var index in new[] { 0, recoveries.Count / 2, recoveries.Count - 1 }.Distinct())
        {
            var (operations, interrupted) = recoveries[index];

            for (var again = 0; again <= interrupted.Operations; again++)
            {
                // The commit was in the journal, so from here on it may not disappear.
                Check(scenario, interrupted.Killed(again, torn: true), true, $"{operations}, then killed inside {again}", damage);
                Check(scenario, interrupted.PowerLost(again, random), true, $"{operations}, then power lost after {again}", damage);
            }
        }

        TestContext.Out.WriteLine($"{recoveries.Count} interruptions left something to recover");
        Report(media, damage);

        Assert.Multiple(() =>
        {
            Assert.That(recoveries, Has.Count.GreaterThan(3));
            Assert.That(damage, Is.Empty);
        });
    }

    #endregion

    #region Tools

    /// <summary>
    /// Every operation, except that of the pages going into the journal before the commit only every fifth
    /// one is a moment to interrupt: until the commit record they all leave the same database behind.
    /// </summary>
    private static IEnumerable<int> Moments(InterruptedMedia media)
    {
        var commit = media.Log.TakeWhile(operation => operation.Kind != MediaOperationKind.Flush).Count();

        return Enumerable.Range(0, media.Operations + 1).Where(i => i % 5 == 0 || i > commit - 5);
    }

    private static (InterruptedMedia Media, int ReturnedAt) RecordCommit(Scenario scenario)
    {
        var media = new InterruptedMedia(PAGE_SIZE + (scenario.IsEncrypted ? ENCRYPTION_OVERHEAD : 0));

        using (var database = Open(scenario, media))
            Write(database, scenario, generation: 1, UNTOUCHED_ROWS);

        var second = Open(scenario, media);
        media.StartRecording();

        Write(second, scenario, generation: 2, untouched: 0);

        return (media, media.Operations);
    }

    private static WitDatabase Open(Scenario scenario, InterruptedMedia media)
    {
        var builder = new WitDatabaseBuilder().WithBTree().WithCacheSize(scenario.CacheSize);

        builder = scenario.HasJournal
            ? builder.WithStorage(media.OpenStorage(), media.OpenJournal())
            : builder.WithStorage(media.OpenStorage());

        if (scenario.IsEncrypted)
            builder = builder.WithAesEncryption(KEY);

        builder = builder.WithTransactions();
        builder.Options.TransactionParameters.Set("mvcc", scenario.IsMvcc);

        return builder.Build();
    }

    private static void Write(WitDatabase database, Scenario scenario, int generation, int untouched)
    {
        using var transaction = database.BeginTransaction();

        for (var i = 0; i < untouched; i++)
            transaction.Put(Utf8.UTF8.GetBytes($"still-{i:D4}"), Utf8.UTF8.GetBytes($"still value {i}"));

        for (var i = 0; i < scenario.Count; i++)
            transaction.Put(Utf8.UTF8.GetBytes($"row-{i:D4}"), Value(scenario, i, generation));

        // Rows the second transaction adds, so that the tree grows and splits inside the commit.
        for (var i = 0; generation > 1 && i < scenario.Count; i++)
            transaction.Put(Utf8.UTF8.GetBytes($"new-{generation}-{i:D4}"), Value(scenario, i, generation));

        transaction.Commit();
    }

    private static byte[] Value(Scenario scenario, int row, int generation)
    {
        var length = scenario.Rows == Rows.Large
            ? 20_000 + row * 1_000 + generation * 300
            : 100 + (row * 7 + generation) % 40;

        var value = new byte[length];
        new Random(row * 31 + generation).NextBytes(value);
        value[0] = (byte)generation;

        return value;
    }

    private void Check(Scenario scenario, InterruptedMedia media, bool returned, string moment, List<string> damage)
    {
        try
        {
            using (var database = Open(scenario, media))
            {
                var generation = GenerationOf(database, scenario);

                if (generation == 0)
                {
                    damage.Add($"{moment}: part of the transaction");
                    return;
                }

                if (returned && generation != 2)
                {
                    damage.Add($"{moment}: the commit had returned and is gone");
                    return;
                }

                // That the database can go on is asked of every fourth one: it costs more than the rest.
                if (++m_checks % 4 != 0)
                    return;

                Write(database, scenario, generation: 3, untouched: 0);
            }

            using (var database = Open(scenario, media))
            {
                if (GenerationOf(database, scenario) != 3)
                    damage.Add($"{moment}: the next commit is damaged");
            }
        }
        catch (Exception exception)
        {
            damage.Add($"{moment}: {exception.GetType().Name}: {exception.Message}");
        }
    }

    /// <summary>
    /// Which transaction the database holds, or 0 when it holds parts of two.
    /// </summary>
    private static int GenerationOf(WitDatabase database, Scenario scenario)
    {
        for (var i = 0; i < UNTOUCHED_ROWS; i++)
        {
            var value = database.Get(Utf8.UTF8.GetBytes($"still-{i:D4}"));
            if (value == null || Utf8.UTF8.GetString(value) != $"still value {i}")
                return 0;
        }

        var first = database.Get("row-0000"u8.ToArray());
        if (first == null || first[0] is < 1 or > 3)
            return 0;

        int generation = first[0];

        for (var i = 0; i < scenario.Count; i++)
        {
            if (!Value(scenario, i, generation).AsSpan().SequenceEqual(database.Get(Utf8.UTF8.GetBytes($"row-{i:D4}"))))
                return 0;

            var added = database.Get(Utf8.UTF8.GetBytes($"new-2-{i:D4}"));

            if (generation == 1 && added != null)
                return 0;

            if (generation == 2 && !Value(scenario, i, 2).AsSpan().SequenceEqual(added))
                return 0;
        }

        return generation;
    }

    private static void Report(InterruptedMedia media, List<string> damage)
    {
        TestContext.Out.WriteLine(
            $"{media.Operations} operations, {media.Log.Count(o => o.Kind == MediaOperationKind.Flush)} flushes, {damage.Count} damaged");

        foreach (var line in damage.Take(5))
            TestContext.Out.WriteLine("  " + line);
    }

    #endregion

    #region Models

    public enum Rows
    {
        Large,
        Small
    }

    private sealed record Scenario(bool IsMvcc, bool IsEncrypted, Rows Rows, int CacheSize, bool HasJournal = true)
    {
        public int Count => Rows == Rows.Large ? 8 : 200;
    }

    #endregion
}
