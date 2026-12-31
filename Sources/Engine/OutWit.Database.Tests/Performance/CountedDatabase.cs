using OutWit.Database.Core.Builder;
using OutWit.Database.Core.Indexes;
using OutWit.Database.Core.Storage;
using OutWit.Database.Core.Stores;
using OutWit.Database.Engine;

namespace OutWit.Database.Tests.Performance;

/// <summary>
/// An engine in memory whose pages are counted, those of the table and those of the indexes apart.
/// </summary>
/// <remarks>
/// <para>
/// The indexes need a counter of their own because they live in stores of their own: over a custom
/// storage the builder gives them a plain sorted map, whose work leaves no page behind. Here each
/// index is a B+Tree, as it is over a file.
/// </para>
/// <para>
/// <b>Both caches are deliberately smaller than what is put behind them.</b> A scan that the cache
/// answers costs no page, and a counter that cannot see a scan proves nothing.
/// </para>
/// </remarks>
internal sealed class CountedDatabase : IDisposable
{
    #region Constants

    /// <summary>
    /// Large enough that a statement does not run out of unpinned slots, which it does at eight.
    /// </summary>
    private const int CACHE_PAGES = 16;

    #endregion

    #region Fields

    private readonly CountingStorage m_table = new(new StorageMemory());

    private readonly List<CountingStorage> m_indexes = [];

    #endregion

    #region Constructors

    public CountedDatabase()
    {
        var database = new WitDatabaseBuilder()
            .WithStorage(m_table)
            .WithBTree()
            .WithTransactions()
            .WithCacheSize(CACHE_PAGES)
            .WithSecondaryIndexFactory(new SecondaryIndexFactoryKeyValueStore(_ => CreateIndexStore()))
            .Build();

        Engine = new WitSqlEngine(database, ownsStore: true);
    }

    #endregion

    #region Functions

    /// <summary>Runs the work and tells how many pages it read.</summary>
    /// <param name="work">What is measured.</param>
    /// <returns>The pages read of the table, and of all the indexes together.</returns>
    public (int Table, int Indexes) PagesReadBy(Action work)
    {
        m_table.Reset();
        m_indexes.ForEach(index => index.Reset());

        work();

        return (m_table.PagesRead, m_indexes.Sum(index => index.PagesRead));
    }

    private StoreBTree CreateIndexStore()
    {
        var storage = new CountingStorage(new StorageMemory());
        m_indexes.Add(storage);
        return new StoreBTree(storage, CACHE_PAGES, ownsStorage: true);
    }

    #endregion

    #region IDisposable

    public void Dispose() => Engine.Dispose();

    #endregion

    #region Properties

    public WitSqlEngine Engine { get; }

    #endregion
}
