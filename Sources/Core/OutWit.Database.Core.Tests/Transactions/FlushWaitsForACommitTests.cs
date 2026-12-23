using System.Runtime.CompilerServices;
using OutWit.Database.Core.Interfaces;
using OutWit.Database.Core.Stores;
using OutWit.Database.Core.Transactions;
using Utf8 = System.Text.Encoding;

namespace OutWit.Database.Core.Tests.Transactions;

/// <summary>
/// A flush makes everything durable that is in the store. One that arrives while a transaction is putting
/// its versions there, from the commit of another transaction or from a checkpoint, would make half of it
/// durable, and an interruption right after it would leave that half.
/// </summary>
[TestFixture]
public sealed class FlushWaitsForACommitTests
{
    #region Constants

    private const int KEYS = 10;

    private static readonly TimeSpan TIMEOUT = TimeSpan.FromSeconds(20);

    #endregion

    #region Tests

    [Test]
    public void AFlushDoesNotFindHalfOfATransactionTest([Values] FlushKind flush, [Values] bool isAsyncCommit)
    {
        using var inner = new ParkedStore();
        using var store = new MvccTransactionalStore(inner, ownsStore: false);

        var transaction = store.BeginTransaction();
        for (var i = 0; i < KEYS; i++)
            transaction.Put(Utf8.UTF8.GetBytes($"key-{i}"), "value"u8);

        inner.ParkAtPut(KEYS / 2);

        var commit = Task.Run(async () =>
        {
            if (isAsyncCommit)
                await transaction.CommitAsync();
            else
                transaction.Commit();
        });

        Assert.That(inner.Parked.Wait(TIMEOUT), Is.True, "the control: the commit was stopped half way");

        var flushing = Task.Run(async () =>
        {
            switch (flush)
            {
                case FlushKind.Flush:
                    store.Flush();
                    break;
                case FlushKind.FlushAsync:
                    await store.FlushAsync();
                    break;
                case FlushKind.Checkpoint:
                    store.Checkpoint();
                    break;
            }
        });

        // Long enough for a flush that does not wait to arrive.
        inner.Flushed.Wait(TimeSpan.FromMilliseconds(300));
        inner.Continue.Set();

        Assert.That(Task.WaitAll([commit, flushing], TIMEOUT), Is.True);
        transaction.Dispose();

        Assert.Multiple(() =>
        {
            Assert.That(inner.Flushes, Is.GreaterThan(0));
            Assert.That(inner.FlushesInsideATransaction, Is.Zero);
        });
    }

    #endregion

    #region Models

    public enum FlushKind
    {
        Flush,
        FlushAsync,
        Checkpoint
    }

    /// <summary>
    /// A store that stops one of its writes until it is told to go on.
    /// </summary>
    private sealed class ParkedStore : IKeyValueStore
    {
        #region Fields

        private readonly StoreInMemory m_store = new();

        private int m_putsToGo = -1;

        private volatile bool m_isParked;

        #endregion

        #region Functions

        public void ParkAtPut(int number) => m_putsToGo = number;

        private void CountFlush()
        {
            Flushes++;

            if (m_isParked)
                FlushesInsideATransaction++;

            Flushed.Set();
        }

        #endregion

        #region IKeyValueStore

        public byte[]? Get(ReadOnlySpan<byte> key) => m_store.Get(key);

        public ValueTask<byte[]?> GetAsync(byte[] key, CancellationToken cancellationToken = default) => m_store.GetAsync(key, cancellationToken);

        public void Put(ReadOnlySpan<byte> key, ReadOnlySpan<byte> value)
        {
            if (Interlocked.Decrement(ref m_putsToGo) == 0)
            {
                m_isParked = true;
                Parked.Set();
                Continue.Wait(TIMEOUT);
                m_isParked = false;
            }

            m_store.Put(key, value);
        }

        public ValueTask PutAsync(byte[] key, byte[] value, CancellationToken cancellationToken = default)
        {
            Put(key, value);
            return ValueTask.CompletedTask;
        }

        public bool Delete(ReadOnlySpan<byte> key) => m_store.Delete(key);

        public ValueTask<bool> DeleteAsync(byte[] key, CancellationToken cancellationToken = default) => m_store.DeleteAsync(key, cancellationToken);

        public IEnumerable<(byte[] Key, byte[] Value)> Scan(byte[]? startKey, byte[]? endKey) => m_store.Scan(startKey, endKey);

        public async IAsyncEnumerable<(byte[] Key, byte[] Value)> ScanAsync(
            byte[]? startKey, byte[]? endKey, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await foreach (var entry in m_store.ScanAsync(startKey, endKey, cancellationToken))
                yield return entry;
        }

        public void Flush() => CountFlush();

        public ValueTask FlushAsync(CancellationToken cancellationToken = default)
        {
            CountFlush();
            return ValueTask.CompletedTask;
        }

        public void Dispose() => m_store.Dispose();

        public string ProviderKey => m_store.ProviderKey;

        #endregion

        #region Properties

        public ManualResetEventSlim Parked { get; } = new();

        public ManualResetEventSlim Continue { get; } = new();

        public ManualResetEventSlim Flushed { get; } = new();

        public int Flushes { get; private set; }

        public int FlushesInsideATransaction { get; private set; }

        #endregion
    }

    #endregion
}
