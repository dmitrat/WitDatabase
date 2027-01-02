using OutWit.Database.Core.Builder;
using OutWit.Database.Engine;

namespace OutWit.Database.Tests;

/// <summary>
/// A statement inside a transaction happens completely or not at all, as one outside of it does.
/// </summary>
/// <remarks>
/// In 15.1.0 and before an INSERT that failed on its third row kept the first two when a transaction
/// was open, and the COMMIT of a caller who had handled the error made them permanent.
/// </remarks>
[TestFixture]
public sealed class WitSqlEngineWholeStatementTests : WitSqlEngineTestsBase
{
    #region Setup

    public override void Setup()
    {
        base.Setup();

        m_engine.Execute("CREATE TABLE Goods (Id BIGINT PRIMARY KEY, N INT, Code INT UNIQUE)");
        m_engine.Execute($"INSERT INTO Goods VALUES {string.Join(", ", Enumerable.Range(1, 60).Select(i => $"({i}, {i}, {i})"))}");
        m_engine.Execute("CREATE INDEX ix_goods ON Goods (N)");
    }

    #endregion

    #region Statement Tests

    [TestCase("INSERT INTO Goods VALUES (101, 101, 101), (102, 102, 102), (103, 103, 5)")]
    [TestCase("INSERT INTO Goods SELECT Id + 100, N + 100, CASE WHEN Id = 9 THEN 5 ELSE Code + 100 END FROM Goods")]
    [TestCase("UPDATE Goods SET N = N + 100, Code = CASE WHEN Id = 9 THEN 5 ELSE Code + 100 END WHERE Id BETWEEN 7 AND 12")]
    [TestCase("UPDATE Goods SET N = N + 100, Code = CASE WHEN N = 9 THEN 5 ELSE Code + 100 END WHERE N > 6")]
    [TestCase("MERGE INTO Goods USING (SELECT Id + 50 AS Id, Code FROM Goods) AS s ON Goods.Id = s.Id "
        + "WHEN MATCHED THEN UPDATE SET N = 0 "
        + "WHEN NOT MATCHED THEN INSERT (Id, N, Code) VALUES (s.Id, 0, CASE WHEN s.Id = 70 THEN 5 ELSE s.Code + 200 END)")]
    public void AStatementThatFailsLeavesNothingInTheTransactionTest(string sql)
    {
        m_engine.Execute("BEGIN TRANSACTION");
        m_engine.Execute("INSERT INTO Goods VALUES (90, 90, 90)");

        var before = Content();

        Assert.Throws<InvalidOperationException>(() => m_engine.Execute(sql));
        Assert.That(Content(), Is.EqualTo(before), "inside the transaction");

        m_engine.Execute("INSERT INTO Goods VALUES (91, 91, 91)");
        m_engine.Execute("COMMIT");

        Assert.Multiple(() =>
        {
            Assert.That(Count(), Is.EqualTo(62));
            Assert.That(Ids("Id > 60"), Is.EqualTo("90 91"));
            Assert.That(Ids("N > 60"), Is.EqualTo("90 91"), "by the index");
            Assert.That(Ids("N = 9"), Is.EqualTo("9"), "by the index");
            Assert.That(Ids("Code = 9"), Is.EqualTo("9"), "by the constraint's index");
            Assert.DoesNotThrow(() => m_engine.Execute("INSERT INTO Goods VALUES (101, 1, 101)"), "the value is free");
        });
    }

    [Test]
    public void ADeleteThatIsRefusedHalfWayDeletesNothingTest()
    {
        m_engine.Execute("CREATE TABLE Sales (Id BIGINT PRIMARY KEY, Goods BIGINT REFERENCES Goods(Id))");
        m_engine.Execute("INSERT INTO Sales VALUES (1, 30)");

        m_engine.Execute("BEGIN TRANSACTION");
        Assert.Throws<InvalidOperationException>(() => m_engine.Execute("DELETE FROM Goods WHERE N > 0"));
        m_engine.Execute("COMMIT");

        Assert.Multiple(() =>
        {
            Assert.That(Count(), Is.EqualTo(60));
            Assert.That(Ids("N = 1"), Is.EqualTo("1"));
        });
    }

    [Test]
    public void AProcedureThatFailsLeavesNoneOfItsStatementsTest()
    {
        m_engine.Execute("CREATE PROCEDURE FillGoods AS BEGIN "
            + "INSERT INTO Goods VALUES (101, 101, 101); INSERT INTO Goods VALUES (102, 102, 5); END");

        m_engine.Execute("BEGIN TRANSACTION");
        Assert.Catch(() => m_engine.Execute("CALL FillGoods()"));
        m_engine.Execute("COMMIT");

        Assert.That(Count(), Is.EqualTo(60));
    }

    [Test]
    public void APreparedStatementIsWholeInATransactionAsWellTest()
    {
        using var statement = m_engine.Prepare("INSERT INTO Goods VALUES (101, 101, 101), (102, 102, @code)");

        m_engine.Execute("BEGIN TRANSACTION");

        statement.SetParameter("code", 5);
        Assert.Throws<InvalidOperationException>(() => statement.Execute());
        Assert.That(Count(), Is.EqualTo(60));

        statement.SetParameter("code", 102);
        statement.Execute();
        m_engine.Execute("COMMIT");

        Assert.That(Ids("N > 60"), Is.EqualTo("101 102"));
    }

    [Test]
    public void TheSavepointsOfTheCallerStayTheirsTest()
    {
        m_engine.Execute("BEGIN TRANSACTION");
        m_engine.Execute("INSERT INTO Goods VALUES (101, 101, 101)");
        m_engine.Execute("SAVEPOINT s");
        m_engine.Execute("INSERT INTO Goods VALUES (102, 102, 102)");
        Assert.Throws<InvalidOperationException>(() => m_engine.Execute("UPDATE Goods SET Code = 1 WHERE Id > 50"));
        Assert.That(Count(), Is.EqualTo(62));

        m_engine.Execute("ROLLBACK TO SAVEPOINT s");
        Assert.That(Count(), Is.EqualTo(61));
        Assert.Throws<InvalidOperationException>(() => m_engine.Execute("INSERT INTO Goods VALUES (103, 1, 103), (104, 1, 1)"));

        m_engine.Execute("RELEASE SAVEPOINT s");
        m_engine.Execute("COMMIT");

        Assert.Multiple(() =>
        {
            Assert.That(Count(), Is.EqualTo(61));
            Assert.That(Ids("N > 60"), Is.EqualTo("101"));
        });
    }

    [Test]
    public void AReturnToASavepointGoesOverTheStatementsSinceTest()
    {
        m_engine.Execute("BEGIN TRANSACTION");
        m_engine.Execute("SAVEPOINT s");
        m_engine.Execute("UPDATE Goods SET N = 100 WHERE Id = 5");
        m_engine.Execute("UPDATE Goods SET N = 200 WHERE Id = 5");
        m_engine.Execute("DELETE FROM Goods WHERE Id = 6");
        m_engine.Execute("ROLLBACK TO SAVEPOINT s");
        m_engine.Execute("COMMIT");

        Assert.That(Ids("N BETWEEN 4 AND 7"), Is.EqualTo("4 5 6 7"));
    }

    #endregion

    #region Key Counter Tests

    [Test]
    public void AKeyGivenOutByAFailedStatementIsNotGivenOutAgainTest()
    {
        var folder = Directory.CreateTempSubdirectory("witdb_counter_").FullName;
        var path = Path.Combine(folder, "parts.witdb");

        try
        {
            using (var engine = Open(path))
            {
                engine.Execute("CREATE TABLE Parts (Id BIGINT PRIMARY KEY, Code INT UNIQUE)");
                engine.Execute("BEGIN TRANSACTION");
                engine.Execute("INSERT INTO Parts VALUES (1, 1)");
                Assert.Throws<InvalidOperationException>(() => engine.Execute("INSERT INTO Parts VALUES (10, 10), (11, 1)"));

                // Below the counter, so that nothing writes it
                engine.Execute("INSERT INTO Parts VALUES (9, 9)");
                engine.Execute("COMMIT");
            }

            using (var engine = Open(path))
            {
                for (var code = 20; code < 30; code++)
                    Assert.DoesNotThrow(() => engine.Execute($"INSERT INTO Parts (Code) VALUES ({code})"));
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Test]
    public void ATableTruncatedAndBroughtBackTakesNewRowsTest()
    {
        m_engine.Execute("BEGIN TRANSACTION");
        m_engine.Execute("SAVEPOINT s");
        m_engine.Execute("TRUNCATE TABLE Goods");
        m_engine.Execute("INSERT INTO Goods (N) VALUES (1)");
        m_engine.Execute("ROLLBACK TO SAVEPOINT s");
        m_engine.Execute("INSERT INTO Goods (N) VALUES (1000)");
        m_engine.Execute("COMMIT");

        Assert.Multiple(() =>
        {
            Assert.That(Count(), Is.EqualTo(61));
            Assert.That(Ids("N = 1000"), Is.EqualTo("61"));
        });
    }

    #endregion

    #region Session Tests

    [Test]
    public void AReturnDoesNotForgetATableThatAnotherSessionMadeTest()
    {
        using var database = new WitDatabaseBuilder().WithMemoryStorage().WithBTree().WithMvcc().Build();
        using var first = new WitSqlEngine(database);
        using var second = new WitSqlEngine(database, first.Catalog);

        first.Execute("CREATE TABLE Parts (Id BIGINT PRIMARY KEY, Code INT UNIQUE)");

        first.Execute("BEGIN TRANSACTION");
        first.Execute("SAVEPOINT s");
        second.Execute("CREATE TABLE Theirs (Id BIGINT PRIMARY KEY)");
        first.Execute("INSERT INTO Parts VALUES (1, 1)");
        first.Execute("ROLLBACK TO SAVEPOINT s");

        Assert.That(second.GetAllTableNames(), Does.Contain("Theirs"));
    }

    #endregion

    #region Tools

    private static WitSqlEngine Open(string path)
    {
        return new WitSqlEngine(
            new WitDatabaseBuilder().WithFilePath(path).WithBTree().WithTransactions().Build(), ownsStore: true);
    }

    private string Content()
    {
        return string.Join("; ", m_engine.Query("SELECT Id, N, Code FROM Goods ORDER BY Id")
            .Select(row => $"{row[0].AsInt64()} {row[1].AsInt64()} {row[2].AsInt64()}"));
    }

    private string Ids(string condition)
    {
        return string.Join(" ", m_engine.Query($"SELECT Id FROM Goods WHERE {condition} ORDER BY Id").Select(row => row[0].AsString()));
    }

    private long Count()
    {
        return m_engine.Query("SELECT COUNT(*) FROM Goods")[0][0].AsInt64();
    }

    #endregion
}
