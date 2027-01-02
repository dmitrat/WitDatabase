using NUnit.Framework;
using OutWit.Database.Core.Builder;
using OutWit.Database.Engine;
using OutWit.Database.Tests.Performance;

namespace OutWit.Database.Tests.Optimizations;

/// <summary>
/// Tests for MIN/MAX index optimization.
/// When an index exists on a column, MIN() should read the first entry
/// and MAX() should read the last entry, instead of scanning the entire table.
/// </summary>
[TestFixture]
public class MinMaxOptimizationTests
{
    #region Fields

    private WitSqlEngine m_engine = null!;

    #endregion

    #region Setup/Teardown

    [SetUp]
    public void Setup()
    {
        var db = new WitDatabaseBuilder()
            .WithMemoryStorage()
            .Build();
        m_engine = new WitSqlEngine(db, ownsStore: true);
    }

    [TearDown]
    public void TearDown()
    {
        m_engine.Dispose();
    }

    #endregion

    #region Helper Methods

    private void CreateTableWithIndex()
    {
        m_engine.Execute("CREATE TABLE Products (Id BIGINT PRIMARY KEY AUTOINCREMENT, Name VARCHAR(100), Price DOUBLE, Quantity INT)");
        m_engine.Execute("CREATE INDEX IX_Products_Price ON Products(Price)");
        m_engine.Execute("CREATE INDEX IX_Products_Quantity ON Products(Quantity)");
    }

    private void InsertTestData()
    {
        m_engine.Execute("INSERT INTO Products (Name, Price, Quantity) VALUES ('Apple', 1.50, 100)");
        m_engine.Execute("INSERT INTO Products (Name, Price, Quantity) VALUES ('Banana', 0.75, 200)");
        m_engine.Execute("INSERT INTO Products (Name, Price, Quantity) VALUES ('Cherry', 3.00, 50)");
        m_engine.Execute("INSERT INTO Products (Name, Price, Quantity) VALUES ('Date', 2.25, 150)");
        m_engine.Execute("INSERT INTO Products (Name, Price, Quantity) VALUES ('Elderberry', 4.50, 25)");
    }

    #endregion

    #region MIN Tests

    [Test]
    public void MinOnIndexedColumn_ReturnsCorrectValue_Test()
    {
        CreateTableWithIndex();
        InsertTestData();

        using var result = m_engine.Execute("SELECT MIN(Price) FROM Products");
        
        Assert.That(result.Read(), Is.True);
        var min = result.CurrentRow[0].AsDouble();
        Assert.That(min, Is.EqualTo(0.75)); // Banana
    }

    [Test]
    public void MinOnIntegerColumn_ReturnsCorrectValue_Test()
    {
        CreateTableWithIndex();
        InsertTestData();

        using var result = m_engine.Execute("SELECT MIN(Quantity) FROM Products");
        
        Assert.That(result.Read(), Is.True);
        var min = result.CurrentRow[0].AsInt64();
        Assert.That(min, Is.EqualTo(25)); // Elderberry
    }

    [Test]
    public void MinOnEmptyTable_ReturnsNull_Test()
    {
        CreateTableWithIndex();
        // No data inserted

        using var result = m_engine.Execute("SELECT MIN(Price) FROM Products");
        
        Assert.That(result.Read(), Is.True);
        Assert.That(result.CurrentRow[0].IsNull, Is.True);
    }

    [Test]
    public void MinWithAlias_UsesAlias_Test()
    {
        CreateTableWithIndex();
        InsertTestData();

        using var result = m_engine.Execute("SELECT MIN(Price) AS MinPrice FROM Products");
        
        Assert.That(result.Columns[0].Name, Is.EqualTo("MinPrice"));
        Assert.That(result.Read(), Is.True);
        Assert.That(result.CurrentRow[0].AsDouble(), Is.EqualTo(0.75));
    }

    #endregion

    #region MAX Tests

    [Test]
    public void MaxOnIndexedColumn_ReturnsCorrectValue_Test()
    {
        CreateTableWithIndex();
        InsertTestData();

        using var result = m_engine.Execute("SELECT MAX(Price) FROM Products");
        
        Assert.That(result.Read(), Is.True);
        var max = result.CurrentRow[0].AsDouble();
        Assert.That(max, Is.EqualTo(4.50)); // Elderberry
    }

    [Test]
    public void MaxOnIntegerColumn_ReturnsCorrectValue_Test()
    {
        CreateTableWithIndex();
        InsertTestData();

        using var result = m_engine.Execute("SELECT MAX(Quantity) FROM Products");
        
        Assert.That(result.Read(), Is.True);
        var max = result.CurrentRow[0].AsInt64();
        Assert.That(max, Is.EqualTo(200)); // Banana
    }

    [Test]
    public void MaxOnEmptyTable_ReturnsNull_Test()
    {
        CreateTableWithIndex();
        // No data inserted

        using var result = m_engine.Execute("SELECT MAX(Price) FROM Products");
        
        Assert.That(result.Read(), Is.True);
        Assert.That(result.CurrentRow[0].IsNull, Is.True);
    }

    [Test]
    public void MaxWithAlias_UsesAlias_Test()
    {
        CreateTableWithIndex();
        InsertTestData();

        using var result = m_engine.Execute("SELECT MAX(Price) AS MaxPrice FROM Products");
        
        Assert.That(result.Columns[0].Name, Is.EqualTo("MaxPrice"));
        Assert.That(result.Read(), Is.True);
        Assert.That(result.CurrentRow[0].AsDouble(), Is.EqualTo(4.50));
    }

    #endregion

    #region Non-Optimized Cases

    [Test]
    public void MinWithWhereClause_DoesNotUseOptimization_Test()
    {
        CreateTableWithIndex();
        InsertTestData();

        // With WHERE clause, should use streaming aggregate (not index optimization)
        using var result = m_engine.Execute("SELECT MIN(Price) FROM Products WHERE Quantity > 50");
        
        Assert.That(result.Read(), Is.True);
        // Apple (1.50, 100), Banana (0.75, 200), Date (2.25, 150) have Quantity > 50
        var min = result.CurrentRow[0].AsDouble();
        Assert.That(min, Is.EqualTo(0.75)); // Banana
    }

    [Test]
    public void MinWithGroupBy_DoesNotUseOptimization_Test()
    {
        m_engine.Execute("CREATE TABLE Sales (Id BIGINT PRIMARY KEY AUTOINCREMENT, Region VARCHAR(50), Amount DOUBLE)");
        m_engine.Execute("CREATE INDEX IX_Sales_Amount ON Sales(Amount)");
        m_engine.Execute("INSERT INTO Sales (Region, Amount) VALUES ('North', 100)");
        m_engine.Execute("INSERT INTO Sales (Region, Amount) VALUES ('North', 200)");
        m_engine.Execute("INSERT INTO Sales (Region, Amount) VALUES ('South', 150)");

        // GROUP BY cannot use index optimization
        using var result = m_engine.Execute("SELECT Region, MIN(Amount) FROM Sales GROUP BY Region ORDER BY Region");
        
        var rows = new List<(string Region, double Min)>();
        while (result.Read())
        {
            rows.Add((result.CurrentRow[0].AsString(), result.CurrentRow[1].AsDouble()));
        }
        
        Assert.That(rows.Count, Is.EqualTo(2));
        Assert.That(rows.Any(r => r.Region == "North" && r.Min == 100), Is.True);
        Assert.That(rows.Any(r => r.Region == "South" && r.Min == 150), Is.True);
    }

    [Test]
    public void MinOnNonIndexedColumn_DoesNotUseOptimization_Test()
    {
        CreateTableWithIndex();
        InsertTestData();

        // Name column is not indexed
        using var result = m_engine.Execute("SELECT MIN(Name) FROM Products");
        
        Assert.That(result.Read(), Is.True);
        // Should still work, just not optimized
        Assert.That(result.CurrentRow[0].AsString(), Is.EqualTo("Apple")); // Alphabetically first
    }

    [Test]
    public void MultipleAggregates_DoesNotUseOptimization_Test()
    {
        CreateTableWithIndex();
        InsertTestData();

        // Multiple aggregates cannot use index optimization
        using var result = m_engine.Execute("SELECT MIN(Price), MAX(Price) FROM Products");
        
        Assert.That(result.Read(), Is.True);
        Assert.That(result.CurrentRow[0].AsDouble(), Is.EqualTo(0.75)); // MIN
        Assert.That(result.CurrentRow[1].AsDouble(), Is.EqualTo(4.50)); // MAX
    }

    #endregion

    #region Edge Cases

    [Test]
    public void MinAfterInsert_ReturnsUpdatedValue_Test()
    {
        CreateTableWithIndex();
        InsertTestData();

        // Initial MIN
        using (var result = m_engine.Execute("SELECT MIN(Price) FROM Products"))
        {
            result.Read();
            Assert.That(result.CurrentRow[0].AsDouble(), Is.EqualTo(0.75));
        }

        // Insert a lower value
        m_engine.Execute("INSERT INTO Products (Name, Price, Quantity) VALUES ('Fig', 0.25, 300)");

        // MIN should update
        using (var result = m_engine.Execute("SELECT MIN(Price) FROM Products"))
        {
            result.Read();
            Assert.That(result.CurrentRow[0].AsDouble(), Is.EqualTo(0.25));
        }
    }

    [Test]
    public void MaxAfterDelete_ReturnsUpdatedValue_Test()
    {
        CreateTableWithIndex();
        InsertTestData();

        // Initial MAX
        using (var result = m_engine.Execute("SELECT MAX(Price) FROM Products"))
        {
            result.Read();
            Assert.That(result.CurrentRow[0].AsDouble(), Is.EqualTo(4.50)); // Elderberry
        }

        // Delete the max value
        m_engine.Execute("DELETE FROM Products WHERE Name = 'Elderberry'");

        // MAX should update
        using (var result = m_engine.Execute("SELECT MAX(Price) FROM Products"))
        {
            result.Read();
            Assert.That(result.CurrentRow[0].AsDouble(), Is.EqualTo(3.00)); // Cherry
        }
    }

    [Test]
    public void MinOnStringColumn_WithIndex_ReturnsCorrectValue_Test()
    {
        m_engine.Execute("CREATE TABLE Items (Id BIGINT PRIMARY KEY AUTOINCREMENT, Code VARCHAR(10))");
        m_engine.Execute("CREATE INDEX IX_Items_Code ON Items(Code)");
        m_engine.Execute("INSERT INTO Items (Code) VALUES ('ZZZ')");
        m_engine.Execute("INSERT INTO Items (Code) VALUES ('AAA')");
        m_engine.Execute("INSERT INTO Items (Code) VALUES ('MMM')");

        using var result = m_engine.Execute("SELECT MIN(Code) FROM Items");
        
        Assert.That(result.Read(), Is.True);
        Assert.That(result.CurrentRow[0].AsString(), Is.EqualTo("AAA"));
    }

    [Test]
    public void MaxOnStringColumn_WithIndex_ReturnsCorrectValue_Test()
    {
        m_engine.Execute("CREATE TABLE Items (Id BIGINT PRIMARY KEY AUTOINCREMENT, Code VARCHAR(10))");
        m_engine.Execute("CREATE INDEX IX_Items_Code ON Items(Code)");
        m_engine.Execute("INSERT INTO Items (Code) VALUES ('ZZZ')");
        m_engine.Execute("INSERT INTO Items (Code) VALUES ('AAA')");
        m_engine.Execute("INSERT INTO Items (Code) VALUES ('MMM')");

        using var result = m_engine.Execute("SELECT MAX(Code) FROM Items");
        
        Assert.That(result.Read(), Is.True);
        Assert.That(result.CurrentRow[0].AsString(), Is.EqualTo("ZZZ"));
    }

    #endregion

    #region Work Tests

    /// <summary>
    /// MIN and MAX of an indexed column are answered from the ends of the index, without the table.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This used to be a clock: 200 queries in less than a second. A busy machine can miss such a bound
    /// with the index, and a fast one can meet it without. The pages say what is meant, on every
    /// machine alike.
    /// </para>
    /// <para>
    /// The second half is the control: the same question about a column without an index reads the
    /// table, so the counter can see a scan.
    /// </para>
    /// </remarks>
    [Test]
    public void MinAndMaxOnIndexedColumn_DoNotReadTheTable_Test()
    {
        const int rows = 4000;
        const int fewPages = 10;

        using var database = new CountedDatabase();
        var engine = database.Engine;

        engine.Execute("CREATE TABLE Products (Id BIGINT PRIMARY KEY AUTOINCREMENT, Name VARCHAR(100), Price DOUBLE, Weight DOUBLE)");
        engine.Execute("CREATE INDEX IX_Products_Price ON Products(Price)");

        engine.Execute("BEGIN TRANSACTION");
        for (var i = 0; i < rows; i++)
        {
            // As parameters: a number written into the text follows the machine's habits, and where the
            // decimal mark is a comma the statement is no SQL any more.
            engine.Execute(
                "INSERT INTO Products (Name, Price, Weight) VALUES (@name, @price, @weight)",
                new Dictionary<string, object?>
                {
                    { "@name", $"Product{i}" },
                    { "@price", i * 0.01 },
                    { "@weight", i * 0.01 }
                });
        }
        engine.Execute("COMMIT");

        foreach (var (function, expected) in new[] { ("MIN", 0.0), ("MAX", (rows - 1) * 0.01) })
        {
            var (indexed, plain) = (double.NaN, double.NaN);
            var throughIndex = database.PagesReadBy(() => indexed = engine.ExecuteScalar($"SELECT {function}(Price) FROM Products").AsDouble());
            var throughTable = database.PagesReadBy(() => plain = engine.ExecuteScalar($"SELECT {function}(Weight) FROM Products").AsDouble());

            TestContext.Out.WriteLine($"{function}: indexed column {throughIndex}, plain column {throughTable} pages read");

            Assert.That((indexed, plain), Is.EqualTo((expected, expected)));

            // Not none: the index says which row it is, and the value is read from that row.
            Assert.That(throughIndex.Table, Is.LessThan(fewPages),
                $"{function} of an indexed column read the table, so it was not answered from the index");

            Assert.That(throughIndex.Indexes, Is.LessThan(fewPages),
                $"{function} of an indexed column read more of the index than its end");

            Assert.That(throughTable.Table, Is.GreaterThan(fewPages),
                "a scan of the table read almost nothing, so this counter cannot see one and the case proves nothing");
        }
    }

    #endregion
}
