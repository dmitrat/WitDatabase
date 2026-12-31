using NUnit.Framework;
using OutWit.Database.Core.Builder;
using OutWit.Database.Engine;
using OutWit.Database.Tests.Performance;

namespace OutWit.Database.Tests.Optimizations;

/// <summary>
/// Tests for COUNT(*) metadata optimization.
/// Verifies that SELECT COUNT(*) FROM table (without WHERE) uses O(1) metadata lookup.
/// </summary>
[TestFixture]
public class CountStarOptimizationTests
{
    #region Fields

    private WitSqlEngine m_engine = null!;

    #endregion

    #region Setup/TearDown

    [SetUp]
    public void Setup()
    {
        var database = new WitDatabaseBuilder()
            .WithMemoryStorage()
            .Build();
        m_engine = new WitSqlEngine(database, ownsStore: true);
    }

    [TearDown]
    public void TearDown()
    {
        m_engine?.Dispose();
    }

    #endregion

    #region Row Count Tracking Tests

    [Test]
    public void RowCountStartsAtZeroForNewTableTest()
    {
        m_engine.Execute("CREATE TABLE T (Id INT)");
        
        var count = m_engine.GetTableRowCount("T");
        
        Assert.That(count, Is.EqualTo(0));
    }

    [Test]
    public void RowCountIncrementsOnInsertTest()
    {
        m_engine.Execute("CREATE TABLE T (Id INT)");
        m_engine.Execute("INSERT INTO T (Id) VALUES (1)");
        
        var count = m_engine.GetTableRowCount("T");
        
        Assert.That(count, Is.EqualTo(1));
    }

    [Test]
    public void RowCountIncrementsOnMultipleInsertsTest()
    {
        m_engine.Execute("CREATE TABLE T (Id INT)");
        
        for (int i = 0; i < 100; i++)
        {
            m_engine.Execute($"INSERT INTO T (Id) VALUES ({i})");
        }
        
        var count = m_engine.GetTableRowCount("T");
        
        Assert.That(count, Is.EqualTo(100));
    }

    [Test]
    public void RowCountDecrementsOnDeleteTest()
    {
        m_engine.Execute("CREATE TABLE T (Id INT)");
        m_engine.Execute("INSERT INTO T (Id) VALUES (1)");
        m_engine.Execute("INSERT INTO T (Id) VALUES (2)");
        m_engine.Execute("INSERT INTO T (Id) VALUES (3)");
        
        m_engine.Execute("DELETE FROM T WHERE Id = 2");
        
        var count = m_engine.GetTableRowCount("T");
        
        Assert.That(count, Is.EqualTo(2));
    }

    [Test]
    public void RowCountResetsOnTruncateTest()
    {
        m_engine.Execute("CREATE TABLE T (Id INT)");
        
        for (int i = 0; i < 50; i++)
        {
            m_engine.Execute($"INSERT INTO T (Id) VALUES ({i})");
        }
        
        m_engine.Execute("TRUNCATE TABLE T");
        
        var count = m_engine.GetTableRowCount("T");
        
        Assert.That(count, Is.EqualTo(0));
    }

    [Test]
    public void RowCountUnchangedOnUpdateTest()
    {
        m_engine.Execute("CREATE TABLE T (Id INT, Value INT)");
        m_engine.Execute("INSERT INTO T (Id, Value) VALUES (1, 100)");
        m_engine.Execute("INSERT INTO T (Id, Value) VALUES (2, 200)");
        
        m_engine.Execute("UPDATE T SET Value = 999 WHERE Id = 1");
        
        var count = m_engine.GetTableRowCount("T");
        
        Assert.That(count, Is.EqualTo(2));
    }

    [Test]
    public void RowCountReturnsMinusOneForNonExistentTableTest()
    {
        var count = m_engine.GetTableRowCount("NonExistent");
        
        Assert.That(count, Is.EqualTo(-1));
    }

    #endregion

    #region COUNT(*) Optimization Tests

    [Test]
    public void CountStarUsesMetadataForSimpleQueryTest()
    {
        m_engine.Execute("CREATE TABLE T (Id INT)");
        
        for (int i = 0; i < 100; i++)
        {
            m_engine.Execute($"INSERT INTO T (Id) VALUES ({i})");
        }
        
        var result = m_engine.ExecuteScalar("SELECT COUNT(*) FROM T");
        
        Assert.That(result.AsInt64(), Is.EqualTo(100));
    }

    [Test]
    public void CountStarWithWhereDoesNotUseOptimizationTest()
    {
        m_engine.Execute("CREATE TABLE T (Id INT)");
        
        for (int i = 0; i < 100; i++)
        {
            m_engine.Execute($"INSERT INTO T (Id) VALUES ({i})");
        }
        
        // WHERE clause should prevent optimization
        var result = m_engine.ExecuteScalar("SELECT COUNT(*) FROM T WHERE Id > 50");
        
        // Should still get correct result (just via scan)
        Assert.That(result.AsInt64(), Is.EqualTo(49)); // 51-99 = 49 rows
    }

    [Test]
    public void CountStarWithGroupByDoesNotUseOptimizationTest()
    {
        m_engine.Execute("CREATE TABLE T (Category VARCHAR(10), Value INT)");
        m_engine.Execute("INSERT INTO T (Category, Value) VALUES ('A', 1)");
        m_engine.Execute("INSERT INTO T (Category, Value) VALUES ('A', 2)");
        m_engine.Execute("INSERT INTO T (Category, Value) VALUES ('B', 3)");
        
        // GROUP BY should prevent optimization
        var rows = m_engine.Query("SELECT Category, COUNT(*) FROM T GROUP BY Category ORDER BY Category");
        
        Assert.That(rows.Count, Is.EqualTo(2));
        Assert.That(rows[0]["Category"].AsString(), Is.EqualTo("A"));
        Assert.That(rows[0][1].AsInt64(), Is.EqualTo(2));
        Assert.That(rows[1]["Category"].AsString(), Is.EqualTo("B"));
        Assert.That(rows[1][1].AsInt64(), Is.EqualTo(1));
    }

    [Test]
    public void CountStarWithAliasTest()
    {
        m_engine.Execute("CREATE TABLE T (Id INT)");
        m_engine.Execute("INSERT INTO T (Id) VALUES (1)");
        m_engine.Execute("INSERT INTO T (Id) VALUES (2)");
        
        var rows = m_engine.Query("SELECT COUNT(*) AS Total FROM T");
        
        Assert.That(rows.Count, Is.EqualTo(1));
        Assert.That(rows[0]["Total"].AsInt64(), Is.EqualTo(2));
    }

    [Test]
    public void CountStarOnEmptyTableTest()
    {
        m_engine.Execute("CREATE TABLE T (Id INT)");
        
        var result = m_engine.ExecuteScalar("SELECT COUNT(*) FROM T");
        
        Assert.That(result.AsInt64(), Is.EqualTo(0));
    }

    [Test]
    public void MultipleAggregatesDoNotUseCountStarOptimizationTest()
    {
        m_engine.Execute("CREATE TABLE T (Id INT, Value INT)");
        
        for (int i = 1; i <= 10; i++)
        {
            m_engine.Execute($"INSERT INTO T (Id, Value) VALUES ({i}, {i * 10})");
        }
        
        // Multiple aggregates should use streaming (not count metadata)
        var rows = m_engine.Query("SELECT COUNT(*), SUM(Value) FROM T");
        
        Assert.That(rows[0][0].AsInt64(), Is.EqualTo(10));
        Assert.That(rows[0][1].AsInt64(), Is.EqualTo(550)); // 10+20+...+100
    }

    [Test]
    public void CountStarWithJoinDoesNotUseOptimizationTest()
    {
        m_engine.Execute("CREATE TABLE A (Id INT)");
        m_engine.Execute("CREATE TABLE B (AId INT)");
        m_engine.Execute("INSERT INTO A (Id) VALUES (1)");
        m_engine.Execute("INSERT INTO A (Id) VALUES (2)");
        m_engine.Execute("INSERT INTO B (AId) VALUES (1)");
        m_engine.Execute("INSERT INTO B (AId) VALUES (1)");
        
        // JOIN should prevent optimization
        var result = m_engine.ExecuteScalar("SELECT COUNT(*) FROM A INNER JOIN B ON A.Id = B.AId");
        
        Assert.That(result.AsInt64(), Is.EqualTo(2));
    }

    [Test]
    public void CountStarWithSubqueryDoesNotUseOptimizationTest()
    {
        m_engine.Execute("CREATE TABLE T (Id INT)");
        m_engine.Execute("INSERT INTO T (Id) VALUES (1)");
        m_engine.Execute("INSERT INTO T (Id) VALUES (2)");
        
        // Subquery in FROM should prevent optimization
        var result = m_engine.ExecuteScalar("SELECT COUNT(*) FROM (SELECT * FROM T) AS Sub");
        
        Assert.That(result.AsInt64(), Is.EqualTo(2));
    }

    #endregion

    #region Transaction Tests

    [Test]
    public void RowCountCorrectAfterMultipleOperationsTest()
    {
        m_engine.Execute("CREATE TABLE T (Id INT)");
        m_engine.Execute("INSERT INTO T (Id) VALUES (1)");
        m_engine.Execute("INSERT INTO T (Id) VALUES (2)");
        m_engine.Execute("INSERT INTO T (Id) VALUES (3)");
        m_engine.Execute("DELETE FROM T WHERE Id = 2");
        
        // Count should be 2
        var count = m_engine.ExecuteScalar("SELECT COUNT(*) FROM T");
        Assert.That(count.AsInt64(), Is.EqualTo(2));
        
        // Verify with full scan
        var scanCount = m_engine.ExecuteScalar("SELECT COUNT(*) FROM T WHERE Id >= 0");
        Assert.That(scanCount.AsInt64(), Is.EqualTo(2));
    }

    [Test]
    public void RowCountMatchesActualDataTest()
    {
        m_engine.Execute("CREATE TABLE T (Id INT)");
        
        // Insert 50 rows
        for (int i = 0; i < 50; i++)
        {
            m_engine.Execute($"INSERT INTO T (Id) VALUES ({i})");
        }
        
        // Delete 10 rows
        m_engine.Execute("DELETE FROM T WHERE Id < 10");
        
        // Optimized count
        var optimizedCount = m_engine.ExecuteScalar("SELECT COUNT(*) FROM T");
        
        // Full scan count (verification)
        var fullScanCount = m_engine.ExecuteScalar("SELECT COUNT(*) FROM T WHERE Id >= 0");
        
        Assert.That(optimizedCount.AsInt64(), Is.EqualTo(40));
        Assert.That(fullScanCount.AsInt64(), Is.EqualTo(40));
    }

    #endregion

    #region Work Tests

    /// <summary>
    /// COUNT(*) without a condition is answered from what the engine keeps about the table, and does not
    /// read the table for it.
    /// </summary>
    /// <remarks>
    /// These were two clocks: less than 10 ms, and less than the same count with a condition. One pause
    /// of the machine was enough for either, 18 ms was seen. The second half is the control: the count
    /// with a condition reads the table, so the counter can see a scan.
    /// </remarks>
    [Test]
    public void CountStarDoesNotReadTheTableTest()
    {
        const int rows = 5000;
        const int fewPages = 5;

        using var database = new CountedDatabase();
        var engine = database.Engine;

        engine.Execute("CREATE TABLE BigTable (Id BIGINT PRIMARY KEY AUTOINCREMENT, Value INT, Data VARCHAR(100))");
        engine.Execute("BEGIN TRANSACTION");
        for (var i = 0; i < rows; i++)
            engine.Execute($"INSERT INTO BigTable (Value, Data) VALUES ({i}, 'Row {i}')");
        engine.Execute("COMMIT");

        var (kept, counted) = (0L, 0L);
        var withoutCondition = database.PagesReadBy(() => kept = engine.ExecuteScalar("SELECT COUNT(*) FROM BigTable").AsInt64());
        var withCondition = database.PagesReadBy(() => counted = engine.ExecuteScalar("SELECT COUNT(*) FROM BigTable WHERE Value >= 0").AsInt64());

        TestContext.Out.WriteLine($"COUNT(*) of {rows} rows: {withoutCondition.Table} pages read, with a condition {withCondition.Table}");

        Assert.That((kept, counted), Is.EqualTo(((long)rows, (long)rows)));

        Assert.That(withoutCondition.Table, Is.LessThan(fewPages),
            "COUNT(*) without a condition read the table");

        Assert.That(withCondition.Table, Is.GreaterThan(fewPages * 10),
            "a scan of the table read almost nothing, so this counter cannot see one and the case proves nothing");
    }

    #endregion
}
