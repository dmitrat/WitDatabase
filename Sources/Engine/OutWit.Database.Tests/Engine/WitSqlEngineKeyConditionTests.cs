namespace OutWit.Database.Tests.Engine;

/// <summary>
/// UPDATE and DELETE touch the rows their condition holds for, and no others, whichever way they find
/// them; MIN and MAX answer for the whole table.
/// </summary>
[TestFixture]
public sealed class WitSqlEngineKeyConditionTests : WitSqlEngineTestsBase
{
    #region Conditions On The Key

    [TestCase("BIGINT PRIMARY KEY", "5.5")]
    [TestCase("BIGINT PRIMARY KEY", "-0.5")]
    [TestCase("BIGINT PRIMARY KEY", "1e30")]
    [TestCase("BIGINT PRIMARY KEY", "'abc'")]
    [TestCase("BIGINT PRIMARY KEY AUTOINCREMENT", "5.5")]
    [TestCase("BIGINT PRIMARY KEY AUTOINCREMENT", "-0.5")]
    [TestCase("BIGINT PRIMARY KEY AUTOINCREMENT", "1e30")]
    [TestCase("BIGINT PRIMARY KEY AUTOINCREMENT", "'abc'")]
    public void AConditionNoKeyMeetsTouchesNoRowTest(string key, string value)
    {
        FillNumbers(key);

        m_engine.Execute($"UPDATE Numbers SET N = -1 WHERE Id = {value}");
        m_engine.Execute($"DELETE FROM Numbers WHERE Id = {value}");

        Assert.Multiple(() =>
        {
            Assert.That(Long("SELECT COUNT(*) FROM Numbers"), Is.EqualTo(101));
            Assert.That(Long("SELECT COUNT(*) FROM Numbers WHERE N = -1"), Is.Zero);
        });
    }

    [TestCase("BIGINT PRIMARY KEY", "5")]
    [TestCase("BIGINT PRIMARY KEY", "5.0")]
    [TestCase("BIGINT PRIMARY KEY", "'5'")]
    [TestCase("BIGINT PRIMARY KEY AUTOINCREMENT", "5")]
    [TestCase("BIGINT PRIMARY KEY AUTOINCREMENT", "5.0")]
    [TestCase("BIGINT PRIMARY KEY AUTOINCREMENT", "'5'")]
    public void AConditionOneKeyMeetsTouchesItsRowTest(string key, string value)
    {
        FillNumbers(key);

        m_engine.Execute($"UPDATE Numbers SET N = -1 WHERE Id = {value}");
        Assert.That(Long("SELECT Id FROM Numbers WHERE N = -1"), Is.EqualTo(5));

        m_engine.Execute($"DELETE FROM Numbers WHERE Id = {value}");
        Assert.That(Long("SELECT COUNT(*) FROM Numbers"), Is.EqualTo(100));
    }

    [TestCase("Id = 5.5", "")]
    [TestCase("Id = 'abc'", "")]
    [TestCase("Id IN (1, 1)", "1")]
    [TestCase("Id IN (1.5, 2, 'x', NULL)", "2")]
    [TestCase("Id IN ('3', 4.0)", "3 4")]
    public void AListOfKeysNamesEachRowOnceTest(string condition, string expected)
    {
        FillNumbers("BIGINT PRIMARY KEY");

        string Ids(string sql) => string.Join(" ", m_engine.Query(sql).Select(row => row[0].AsString()));

        Assert.That(Ids($"SELECT Id FROM Numbers WHERE {condition}"), Is.EqualTo(expected), "SELECT");

        m_engine.Execute($"UPDATE Numbers SET N = N + 1000 WHERE {condition}");
        Assert.That(Ids("SELECT Id FROM Numbers WHERE N >= 1000 ORDER BY Id"), Is.EqualTo(expected), "UPDATE");
        Assert.That(Long("SELECT COUNT(*) FROM Numbers WHERE N >= 2000"), Is.Zero, "UPDATE, once");

        m_engine.Execute($"DELETE FROM Numbers WHERE {condition}");
        Assert.That(Long("SELECT COUNT(*) FROM Numbers"),
            Is.EqualTo(101 - expected.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length), "DELETE");
    }

    [Test]
    public void AConditionOnEveryColumnOfAnIndexIsAnsweredTest()
    {
        m_engine.Execute("CREATE TABLE Cells (Id BIGINT PRIMARY KEY, A INT, B INT, N INT)");
        m_engine.Execute($"INSERT INTO Cells VALUES {string.Join(", ", Enumerable.Range(1, 200).Select(i => $"({i}, {i / 10}, {i % 10}, 0)"))}");
        m_engine.Execute("CREATE INDEX ix_cells ON Cells (A, B)");

        m_engine.Execute("UPDATE Cells SET N = 1 WHERE A = 4 AND B = 7");
        m_engine.Execute("DELETE FROM Cells WHERE B = 8 AND A = 4");

        Assert.Multiple(() =>
        {
            Assert.That(Long("SELECT Id FROM Cells WHERE N = 1"), Is.EqualTo(47));
            Assert.That(Long("SELECT COUNT(*) FROM Cells"), Is.EqualTo(199));
            Assert.That(Long("SELECT COUNT(*) FROM Cells WHERE Id = 48"), Is.Zero);
        });
    }

    #endregion

    #region Unique Values

    [TestCase("DECIMAL(10,4)", "1.5", "1.50")]
    [TestCase("DOUBLE", "0.0", "-0.0")]
    [TestCase("GUID", "'0F8FAD5B-D9CB-469F-A165-70867728950E'", "'0f8fad5b-d9cb-469f-a165-70867728950e'")]
    public void AUniqueColumnRefusesAnEqualValueInAnotherFormTest(string type, string first, string second)
    {
        m_engine.Execute($"CREATE TABLE Prices (Id BIGINT PRIMARY KEY, V {type} UNIQUE)");
        m_engine.Execute($"INSERT INTO Prices VALUES (1, {first})");

        Assert.Throws<InvalidOperationException>(() => m_engine.Execute($"INSERT INTO Prices VALUES (2, {second})"));
        Assert.That(Long("SELECT COUNT(*) FROM Prices"), Is.EqualTo(1));
    }

    [Test]
    public void AUniqueConstraintMayNameItsColumnsInAnyOrderTest()
    {
        m_engine.Execute("CREATE TABLE Seats (Id BIGINT PRIMARY KEY, Line INT, Place INT)");
        m_engine.Execute("CREATE UNIQUE INDEX ix_seats ON Seats (Place, Line)");
        m_engine.Execute("ALTER TABLE Seats ADD CONSTRAINT UQ_Seats UNIQUE (Line, Place)");
        m_engine.Execute("INSERT INTO Seats VALUES (1, 2, 3)");

        m_engine.Execute("INSERT INTO Seats VALUES (2, 3, 2)");

        Assert.Throws<InvalidOperationException>(() => m_engine.Execute("INSERT INTO Seats VALUES (3, 2, 3)"));
        Assert.That(Long("SELECT COUNT(*) FROM Seats"), Is.EqualTo(2));
    }

    #endregion

    #region Smallest And Largest

    [Test]
    public void APartialIndexDoesNotAnswerForTheWholeTableTest()
    {
        m_engine.Execute("CREATE TABLE Parts (Id BIGINT PRIMARY KEY, N INT, Live INT)");
        m_engine.Execute("INSERT INTO Parts VALUES (1, 1, 0), (2, 2, 1), (3, 3, 1), (4, 4, 0)");
        m_engine.Execute("CREATE INDEX ix_parts ON Parts (N) WHERE Live = 1");

        Assert.Multiple(() =>
        {
            Assert.That(Long("SELECT MIN(N) FROM Parts"), Is.EqualTo(1));
            Assert.That(Long("SELECT MAX(N) FROM Parts"), Is.EqualTo(4));
        });
    }

    [Test]
    public void AnIndexThatLeavesRowsOutDoesNotAnswerForTheWholeTableTest()
    {
        m_engine.Execute("CREATE TABLE Pairs (Id BIGINT PRIMARY KEY, A TEXT, B INT)");
        m_engine.Execute("INSERT INTO Pairs VALUES (1, 'a', NULL), (2, 'b', 1), (3, 'c', 2), (4, 'd', NULL)");
        m_engine.Execute("CREATE INDEX ix_pairs ON Pairs (A, B)");

        Assert.Multiple(() =>
        {
            Assert.That(Text("SELECT MIN(A) FROM Pairs"), Is.EqualTo("a"));
            Assert.That(Text("SELECT MAX(A) FROM Pairs"), Is.EqualTo("d"));
        });
    }

    [TestCase("TEXT", "''", "'b'")]
    [TestCase("TIME", "'05:00:00'", "'12:30:00'")]
    [TestCase("INTERVAL", "'-05:00:00'", "'01:00:00'")]
    [TestCase("DATETIMEOFFSET", "'2026-01-05T10:00:00+05:00'", "'2026-01-05T10:00:00+00:00'")]
    [TestCase("GUID", "'20000000-0000-0000-0000-000000000000'", "'80000000-0000-0000-0000-000000000000'")]
    public void TheSmallestAndTheLargestHaveTheTypeOfTheColumnTest(string type, string low, string high)
    {
        m_engine.Execute($"CREATE TABLE Ends (Id BIGINT PRIMARY KEY, V {type})");
        m_engine.Execute($"INSERT INTO Ends VALUES (1, {high}), (2, {low})");
        m_engine.Execute("CREATE INDEX ix_ends ON Ends (V)");

        Assert.Multiple(() =>
        {
            Assert.That(Text("SELECT MIN(V) FROM Ends"), Is.EqualTo(Text("SELECT V FROM Ends WHERE Id = 2")));
            Assert.That(Text("SELECT MAX(V) FROM Ends"), Is.EqualTo(Text("SELECT V FROM Ends WHERE Id = 1")));
        });
    }

    #endregion

    #region Tools

    private void FillNumbers(string key)
    {
        m_engine.Execute($"CREATE TABLE Numbers (Id {key}, N INT)");
        m_engine.Execute($"INSERT INTO Numbers (Id, N) VALUES {string.Join(", ", Enumerable.Range(0, 101).Select(i => $"({i}, {i})"))}");
    }

    private long Long(string sql)
    {
        return m_engine.Query(sql).Single()[0].AsInt64();
    }

    private string Text(string sql)
    {
        return m_engine.Query(sql).Single()[0].AsString();
    }

    #endregion
}
