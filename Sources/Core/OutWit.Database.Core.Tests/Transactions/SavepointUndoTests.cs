using OutWit.Database.Core.Interfaces;
using OutWit.Database.Core.Stores;
using OutWit.Database.Core.Transactions;

namespace OutWit.Database.Core.Tests.Transactions;

/// <summary>
/// A return to a savepoint gives back exactly what the transaction had there, and a savepoint costs
/// what changes after it and not what the transaction had done before.
/// </summary>
/// <remarks>
/// In 15.1.0 and before a savepoint was a copy of the whole change set, so that one before every
/// statement would have made a long transaction quadratic.
/// </remarks>
[TestFixture(false)]
[TestFixture(true)]
public sealed class SavepointUndoTests
{
    #region Constants

    private const int KEYS = 12;

    #endregion

    #region Fields

    private readonly bool m_mvcc;
    private IDisposable m_store = null!;
    private ITransactionWithSavepoints m_transaction = null!;

    #endregion

    #region Constructors

    public SavepointUndoTests(bool mvcc)
    {
        m_mvcc = mvcc;
    }

    #endregion

    #region Setup

    [SetUp]
    public void Setup()
    {
        var inner = new StoreInMemory();

        if (m_mvcc)
        {
            var store = new MvccTransactionalStore(inner, ownsStore: true);
            Seed(store.BeginTransaction());
            m_store = store;
            m_transaction = (ITransactionWithSavepoints)store.BeginTransaction();
        }
        else
        {
            var store = new TransactionalStore(inner, ownsStore: true);
            Seed(store.BeginTransaction());
            m_store = store;
            m_transaction = (ITransactionWithSavepoints)store.BeginTransaction();
        }
    }

    [TearDown]
    public void TearDown()
    {
        m_transaction.Dispose();
        m_store.Dispose();
    }

    #endregion

    #region Return Tests

    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    [TestCase(4)]
    public void AnyOrderOfChangesAndReturnsGivesWhatWasThereTest(int seed)
    {
        var random = new Random(seed);
        var now = Enumerable.Range(0, KEYS).ToDictionary(key => key, key => key % 2 == 0 ? $"stored {key}" : null);
        var savepoints = new List<(string Name, Dictionary<int, string?> Then)>();
        var names = 0;

        for (var step = 0; step < 2000; step++)
        {
            var key = random.Next(KEYS);

            switch (random.Next(10))
            {
                case < 4:
                    now[key] = $"value {step}";
                    m_transaction.Put([(byte)key], System.Text.Encoding.UTF8.GetBytes(now[key]!));
                    break;

                case < 7:
                    m_transaction.Delete([(byte)key]);
                    now[key] = null;
                    break;

                case 7:
                    savepoints.Add(($"s{names++}", new Dictionary<int, string?>(now)));
                    m_transaction.CreateSavepoint(savepoints[^1].Name);
                    break;

                case 8 when savepoints.Count > 0:
                {
                    var index = random.Next(savepoints.Count);
                    m_transaction.RollbackToSavepoint(savepoints[index].Name);
                    now = new Dictionary<int, string?>(savepoints[index].Then);
                    savepoints.RemoveRange(index + 1, savepoints.Count - index - 1);
                    break;
                }

                case 9 when savepoints.Count > 0:
                {
                    var index = random.Next(savepoints.Count);
                    m_transaction.ReleaseSavepoint(savepoints[index].Name);
                    savepoints.RemoveRange(index, savepoints.Count - index);
                    break;
                }
            }

            Assert.That(ByKey(), Is.EqualTo(now), $"step {step}");
            Assert.That(ByScan(), Is.EqualTo(now.Where(pair => pair.Value != null)), $"scan at step {step}");
            Assert.That(m_transaction.Savepoints, Is.EqualTo(savepoints.Select(savepoint => savepoint.Name)));
        }
    }

    [Test]
    public void AReleasedSavepointLeavesItsPastToTheOneBeforeTest()
    {
        m_transaction.CreateSavepoint("outer");
        m_transaction.CreateSavepoint("inner");
        m_transaction.Put([0], [1]);
        m_transaction.Put([1], [1]);
        m_transaction.ReleaseSavepoint("inner");
        m_transaction.Put([0], [2]);

        m_transaction.RollbackToSavepoint("outer");

        Assert.Multiple(() =>
        {
            Assert.That(Read(0), Is.EqualTo("stored 0"));
            Assert.That(Read(1), Is.Null);
        });
    }

    #endregion

    #region Cost Tests

    [Test]
    public void ASavepointDoesNotCopyWhatWasDoneBeforeItTest()
    {
        for (var i = 0; i < 20_000; i++)
            m_transaction.Put(BitConverter.GetBytes(i), new byte[32]);

        var before = GC.GetAllocatedBytesForCurrentThread();

        m_transaction.CreateSavepoint("s");
        m_transaction.Put([1, 2, 3], [1]);
        m_transaction.RollbackToSavepoint("s");
        m_transaction.ReleaseSavepoint("s");

        // The copy was over two megabytes
        Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(20_000));
    }

    #endregion

    #region Conflict Tests

    [Test]
    public void AKeyGivenUpByTheReturnIsNoWriteAnyMoreTest()
    {
        if (m_transaction is not IMvccTransaction transaction)
        {
            Assert.Pass("Only a transaction with a write set has conflicts.");
            return;
        }

        transaction.Put([0], [1]);
        transaction.CreateSavepoint("s");
        transaction.Put([0], [2]);
        transaction.Put([1], [2]);
        transaction.Delete([2]);
        transaction.RollbackToSavepoint("s");

        Assert.That(transaction.WriteSet.Select(key => key[0]), Is.EqualTo(new byte[] { 0 }));
    }

    #endregion

    #region Tools

    private static void Seed(ITransaction transaction)
    {
        using (transaction)
        {
            for (var key = 0; key < KEYS; key += 2)
                transaction.Put([(byte)key], System.Text.Encoding.UTF8.GetBytes($"stored {key}"));

            transaction.Commit();
        }
    }

    private string? Read(int key)
    {
        var value = m_transaction.Get([(byte)key]);
        return value == null ? null : System.Text.Encoding.UTF8.GetString(value);
    }

    private Dictionary<int, string?> ByKey()
    {
        return Enumerable.Range(0, KEYS).ToDictionary(key => key, Read);
    }

    private IEnumerable<KeyValuePair<int, string?>> ByScan()
    {
        return m_transaction.Scan(null, null)
            .Select(pair => KeyValuePair.Create((int)pair.Key[0], (string?)System.Text.Encoding.UTF8.GetString(pair.Value)))
            .OrderBy(pair => pair.Key)
            .ToList();
    }

    #endregion
}
