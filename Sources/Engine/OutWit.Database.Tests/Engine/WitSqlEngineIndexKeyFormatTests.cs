using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using MemoryPack;
using OutWit.Common.Utils;
using OutWit.Database.Core.Builder;
using OutWit.Database.Definitions;
using OutWit.Database.Engine;
using OutWit.Database.Parser;
using OutWit.Database.Parser.Expressions;

namespace OutWit.Database.Tests.Engine;

/// <summary>
/// A database whose indexes were written by 15.1.0 or before opens, and its indexes are written anew.
/// </summary>
/// <remarks>
/// The old state is made by hand: the entries are put into the physical index in the form 15.1.0 gave
/// them, and the definition is put back as that version stored it, without a key format.
/// </remarks>
[TestFixture]
public sealed partial class WitSqlEngineIndexKeyFormatTests
{
    #region Fields

    private WitDatabase m_database = null!;

    private WitSqlEngine m_engine = null!;

    #endregion

    #region Setup

    [SetUp]
    public void Setup()
    {
        m_database = WitDatabase.CreateInMemory();
        m_engine = new WitSqlEngine(m_database);
    }

    [TearDown]
    public void TearDown()
    {
        m_engine.Dispose();
        m_database.Dispose();
    }

    #endregion

    #region The Record

    /// <summary>
    /// <c>DefinitionIndex</c> as 15.1.0 declared it. <b>Do not add members here.</b>
    /// </summary>
    [MemoryPackable]
    private partial class DefinitionIndexAsWrittenBy15X
    {
        [MemoryPackOrder(0)] public required string Name { get; init; }
        [MemoryPackOrder(1)] public required string TableName { get; init; }
        [MemoryPackOrder(2)] public required IReadOnlyList<string> Columns { get; init; }
        [MemoryPackOrder(3)] public bool IsUnique { get; init; }
        [MemoryPackOrder(4)] public bool IsPrimaryKey { get; init; }
        [MemoryPackOrder(5)] public string? WhereExpression { get; init; }
        [MemoryPackOrder(6)] public IReadOnlyList<string?>? ExpressionColumns { get; init; }
        [MemoryPackOrder(7)] public IReadOnlyList<string>? IncludeColumns { get; init; }
        [MemoryPackOrder(8)] public IReadOnlyList<bool>? ColumnDescending { get; init; }
        [MemoryPackOrder(9)] public bool IsImplicit { get; init; }
        [MemoryPackOrder(10)] public WitSqlExpression? Where { get; init; }
        [MemoryPackOrder(11)] public IReadOnlyList<WitSqlExpression?>? ColumnExpressions { get; init; }
    }

    [Test]
    public void ARecordWithoutAKeyFormatReadsAsTheOldOneTest()
    {
        var old = MemoryPackSerializer.Serialize(new DefinitionIndexAsWrittenBy15X
        {
            Name = "ix",
            TableName = "T",
            Columns = ["V"],
            IsUnique = true
        });

        var index = MemoryPackSerializer.Deserialize<DefinitionIndex>(old)!;

        Assert.Multiple(() =>
        {
            Assert.That(index.Name, Is.EqualTo("ix"));
            Assert.That(index.IsUnique, Is.True);
            Assert.That(index.KeyFormat, Is.Zero, "the version that wrote it knew of no format");
            Assert.That(new DefinitionIndex { Name = "ix", TableName = "T", Columns = ["V"] }.KeyFormat,
                Is.EqualTo(DefinitionIndex.CURRENT_KEY_FORMAT), "an index made now has the current one");
        });
    }

    #endregion

    #region Opening

    [Test]
    public void AnOldIndexIsWrittenAnewWhenTheDatabaseOpensTest()
    {
        FillPrices("CREATE INDEX ix ON Prices (V)");
        MakeOld("ix", value => Encoding.UTF8.GetBytes(value.ToString(CultureInfo.InvariantCulture)));

        Reopen();

        Assert.Multiple(() =>
        {
            Assert.That(m_engine.GetIndex("ix")!.KeyFormat, Is.EqualTo(DefinitionIndex.CURRENT_KEY_FORMAT));
            Assert.That(Ids("V = 7.5"), Is.EqualTo("75"));
            Assert.That(Ids("V > 11.75"), Is.EqualTo("118 119 120"));
            Assert.That(Ids("V < 0.35"), Is.EqualTo("1 2 3"));
        });
    }

    [Test]
    public void TheWorkIsDoneOnceTest()
    {
        FillPrices("CREATE INDEX ix ON Prices (V)");
        MakeOld("ix", value => Encoding.UTF8.GetBytes(value.ToString(CultureInfo.InvariantCulture)));
        Reopen();

        // An entry that no rebuild would make: it stays if nobody writes the index again.
        m_database.GetIndex("ix")!.Add([1, 2, 3], RowKey(1));
        Reopen();

        Assert.That(m_database.GetIndex("ix")!.Contains(new byte[] { 1, 2, 3 }), Is.True);
    }

    [Test]
    public void AnIndexWhoseKeysHaveNotChangedIsLeftAloneTest()
    {
        FillPrices("CREATE INDEX ix ON Prices (N)");
        var index = m_engine.GetIndex("ix")!;
        m_engine.Catalog.ReplaceIndexes([index.With(x => x.KeyFormat, 0)]);
        m_database.GetIndex("ix")!.Add([1, 2, 3], RowKey(1));

        Reopen();

        Assert.Multiple(() =>
        {
            Assert.That(m_engine.GetIndex("ix")!.KeyFormat, Is.Zero, "and the catalogue is not written either");
            Assert.That(m_database.GetIndex("ix")!.Contains(new byte[] { 1, 2, 3 }), Is.True);
        });
    }

    [Test]
    public void EqualNumbersAnOldUniqueIndexLetInDoNotStopTheOpeningTest()
    {
        m_engine.Execute("CREATE TABLE Prices (Id BIGINT PRIMARY KEY, N INT, V DECIMAL(10,4))");
        m_engine.Execute("INSERT INTO Prices VALUES (1, 1, 1.5), (2, 2, 1.50), (3, 3, 2)");

        // As the old version did it: a unique index in which 1.5 and 1.50 are two keys.
        m_database.CreateIndex("ix", isUnique: true);
        m_engine.Catalog.CreateIndex(new DefinitionIndex
        {
            Name = "ix", TableName = "Prices", Columns = ["V"], IsUnique = true, KeyFormat = 0
        });
        m_database.GetIndex("ix")!.Add("1.5"u8, RowKey(1));
        m_database.GetIndex("ix")!.Add("1.50"u8, RowKey(2));
        m_database.GetIndex("ix")!.Add("2"u8, RowKey(3));

        Reopen();

        Assert.Multiple(() =>
        {
            Assert.That(Ids("V = 1.5"), Is.EqualTo("1 2"), "both rows are there and both are found");
            Assert.Throws<InvalidOperationException>(() => m_engine.Execute("INSERT INTO Prices VALUES (4, 4, 1.500)"));
            Assert.Throws<InvalidOperationException>(() => m_engine.Execute("INSERT INTO Prices VALUES (4, 4, 2.0)"));
            Assert.Throws<InvalidOperationException>(() => m_engine.Execute("UPDATE Prices SET V = 1.5 WHERE Id = 3"));
            Assert.DoesNotThrow(() => m_engine.Execute("INSERT INTO Prices VALUES (4, 4, 3)"));
        });

        m_engine.Execute("DELETE FROM Prices WHERE Id IN (1, 2)");
        Assert.DoesNotThrow(() => m_engine.Execute("INSERT INTO Prices VALUES (5, 5, 1.5)"));
    }

    [Test]
    public void AUniqueIndexWhoseContentIsGoneIsBuiltOverEqualRowsTest()
    {
        m_engine.Execute("CREATE TABLE Prices (Id BIGINT PRIMARY KEY, N INT, V DECIMAL(10,4))");
        m_engine.Execute("INSERT INTO Prices VALUES (1, 1, 1.5), (2, 2, 1.50)");
        m_engine.Catalog.CreateIndex(new DefinitionIndex
        {
            Name = "ix", TableName = "Prices", Columns = ["V"], IsUnique = true
        });

        Assert.DoesNotThrow(Reopen);
        Assert.That(Ids("V = 1.5"), Is.EqualTo("1 2"));
    }

    #endregion

    #region Tools

    private void FillPrices(string createIndex)
    {
        m_engine.Execute("CREATE TABLE Prices (Id BIGINT PRIMARY KEY, N INT, V DECIMAL(10,4))");
        m_engine.Execute($"INSERT INTO Prices VALUES {string.Join(", ",
            Enumerable.Range(1, 120).Select(i => string.Create(CultureInfo.InvariantCulture, $"({i}, {i}, {i / 10m})")))}");
        m_engine.Execute(createIndex);
    }

    private void MakeOld(string name, Func<decimal, byte[]> key)
    {
        var index = m_database.GetIndex(name)!;
        index.Clear();

        foreach (var row in m_engine.Query("SELECT Id, V FROM Prices"))
            index.Add(key(row[1].AsDecimal()), RowKey(row[0].AsInt64()));

        m_engine.Catalog.ReplaceIndexes([m_engine.GetIndex(name)!.With(x => x.KeyFormat, 0)]);
    }

    private void Reopen()
    {
        m_engine.Dispose();
        m_engine = new WitSqlEngine(m_database);
    }

    private string Ids(string condition)
    {
        return string.Join(" ", m_engine.Query($"SELECT Id FROM Prices WHERE {condition} ORDER BY Id").Select(row => row[0].AsString()));
    }

    private static byte[] RowKey(long rowId)
    {
        var key = new byte[8];
        BinaryPrimitives.WriteInt64BigEndian(key, rowId);
        return key;
    }

    #endregion
}
