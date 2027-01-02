namespace OutWit.Database.Tests.Engine;

/// <summary>
/// A rollback gives back the table as it was, and the indexes over it as well.
/// </summary>
/// <remarks>
/// The indexes are stores of their own, which a transaction does not reach. In 15.1.0 and before a
/// rolled-back UPDATE or DELETE left its rows out of every index, a rolled-back INSERT left its value
/// taken, and a UNIQUE column then accepted a duplicate.
/// </remarks>
[TestFixture]
public sealed class WitSqlEngineRollbackTests : WitSqlEngineTestsBase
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

    #region Rows

    [Test]
    public void ARolledBackChangeLeavesTheIndexesAsTheyWereTest()
    {
        m_engine.Execute("BEGIN TRANSACTION");
        m_engine.Execute("UPDATE Goods SET N = 99, Code = 99 WHERE Id = 5");
        m_engine.Execute("UPDATE Goods SET N = 98 WHERE Id = 5");
        m_engine.Execute("DELETE FROM Goods WHERE Id = 6");
        m_engine.Execute("INSERT INTO Goods VALUES (100, 200, 200)");
        m_engine.Execute("ROLLBACK");

        Assert.Multiple(() =>
        {
            Assert.That(Ids("N = 5"), Is.EqualTo("5"));
            Assert.That(Ids("N = 6"), Is.EqualTo("6"));
            Assert.That(Ids("Code = 5"), Is.EqualTo("5"));
            Assert.That(Ids("N IN (98, 99, 200)"), Is.Empty);
            Assert.That(Ids("N > 58"), Is.EqualTo("59 60"));
        });
    }

    [Test]
    public void AUniqueValueIsTakenOrFreeAsBeforeTheTransactionTest()
    {
        m_engine.Execute("BEGIN TRANSACTION");
        m_engine.Execute("UPDATE Goods SET Code = 99 WHERE Id = 5");
        m_engine.Execute("INSERT INTO Goods VALUES (100, 200, 200)");
        m_engine.Execute("ROLLBACK");

        Assert.Throws<InvalidOperationException>(() => m_engine.Execute("INSERT INTO Goods VALUES (101, 1, 5)"));
        Assert.DoesNotThrow(() => m_engine.Execute("INSERT INTO Goods VALUES (102, 1, 200)"));
        Assert.DoesNotThrow(() => m_engine.Execute("INSERT INTO Goods VALUES (103, 1, 99)"));
    }

    [Test]
    public void ATransactionLeftOpenIsUndoneWhenItsHandleIsDisposedTest()
    {
        using (m_engine.BeginTransaction())
            m_engine.Execute("DELETE FROM Goods WHERE Id < 50");

        Assert.Multiple(() =>
        {
            Assert.That(Ids("N = 7"), Is.EqualTo("7"));
            Assert.That(m_engine.Query("SELECT COUNT(*) FROM Goods")[0][0].AsInt64(), Is.EqualTo(60));
        });
    }

    [Test]
    public void ATruncatedTableComesBackWithItsIndexesTest()
    {
        m_engine.Execute("BEGIN TRANSACTION");
        m_engine.Execute("TRUNCATE TABLE Goods");
        m_engine.Execute("INSERT INTO Goods VALUES (7, 1, 1)");
        m_engine.Execute("ROLLBACK");

        Assert.Multiple(() =>
        {
            Assert.That(Ids("N = 7"), Is.EqualTo("7"));
            Assert.That(Ids("Code = 1"), Is.EqualTo("1"));
        });
    }

    [Test]
    public void ARefusedUpdateLeavesNoTraceInTheIndexesBeforeTheOneThatRefusedTest()
    {
        // Partial, so that only the index itself can refuse: the constraint check reads the table.
        m_engine.Execute("CREATE UNIQUE INDEX ix_late ON Goods (N) WHERE Id > 0");

        Assert.Throws<InvalidOperationException>(() => m_engine.Execute("UPDATE Goods SET N = 8 WHERE Id = 9"));

        Assert.Multiple(() =>
        {
            Assert.That(Ids("N = 8"), Is.EqualTo("8"));
            Assert.That(Ids("N = 9"), Is.EqualTo("9"));
        });
    }

    #endregion

    #region Savepoints

    [Test]
    public void AReturnToASavepointUndoesOnlyWhatCameAfterItTest()
    {
        m_engine.Execute("BEGIN TRANSACTION");
        m_engine.Execute("UPDATE Goods SET N = 1000 WHERE Id = 7");
        m_engine.Execute("SAVEPOINT s");
        m_engine.Execute("UPDATE Goods SET N = 2000 WHERE Id = 8");
        m_engine.Execute("ROLLBACK TO SAVEPOINT s");
        m_engine.Execute("COMMIT");

        Assert.Multiple(() =>
        {
            Assert.That(Ids("N = 8"), Is.EqualTo("8"));
            Assert.That(Ids("N = 1000"), Is.EqualTo("7"));
            Assert.That(Ids("N IN (7, 2000)"), Is.Empty);
        });
    }

    [Test]
    public void TheRowCountFollowsAReturnOverSeveralSavepointsTest()
    {
        m_engine.Execute("BEGIN TRANSACTION");
        m_engine.Execute("SAVEPOINT a");
        m_engine.Execute("INSERT INTO Goods VALUES (101, 1, 101)");
        m_engine.Execute("SAVEPOINT b");
        m_engine.Execute("INSERT INTO Goods VALUES (102, 1, 102)");
        m_engine.Execute("SAVEPOINT c");
        m_engine.Execute("RELEASE SAVEPOINT c");
        m_engine.Execute("INSERT INTO Goods VALUES (103, 1, 103)");
        m_engine.Execute("ROLLBACK TO SAVEPOINT b");
        Assert.That(Count(), Is.EqualTo(61));

        m_engine.Execute("ROLLBACK TO SAVEPOINT a");
        Assert.That(Count(), Is.EqualTo(60));

        m_engine.Execute("INSERT INTO Goods VALUES (104, 1, 104)");
        m_engine.Execute("ROLLBACK TO SAVEPOINT a");
        m_engine.Execute("COMMIT");

        Assert.That(Count(), Is.EqualTo(60));
    }

    [Test]
    public void ATableCreatedAfterASavepointGoesWithTheReturnTest()
    {
        m_engine.Execute("BEGIN TRANSACTION");
        m_engine.Execute("SAVEPOINT s");
        m_engine.Execute("CREATE TABLE Late (Id BIGINT PRIMARY KEY, C INT UNIQUE)");
        m_engine.Execute("INSERT INTO Late VALUES (1, 1)");
        m_engine.Execute("ROLLBACK TO SAVEPOINT s");
        m_engine.Execute("COMMIT");

        Assert.Throws<InvalidOperationException>(() => m_engine.Query("SELECT * FROM Late"));

        m_engine.Execute("CREATE TABLE Late (Id BIGINT PRIMARY KEY, C INT UNIQUE)");
        Assert.DoesNotThrow(() => m_engine.Execute("INSERT INTO Late VALUES (1, 1)"));
    }

    #endregion

    #region Schema

    [Test]
    public void AnIndexDroppedOrCreatedInARolledBackTransactionIsAsBeforeTest()
    {
        m_engine.Execute("BEGIN TRANSACTION");
        m_engine.Execute("DROP INDEX ix_goods");
        m_engine.Execute("CREATE INDEX ix_code ON Goods (Code, N)");
        m_engine.Execute("ROLLBACK");

        Assert.Multiple(() =>
        {
            Assert.That(m_engine.GetPhysicalIndex("ix_code"), Is.Null);
            Assert.That(m_engine.GetPhysicalIndex("ix_goods")!.Count, Is.EqualTo(60));
            Assert.That(Ids("N = 5"), Is.EqualTo("5"));
            Assert.DoesNotThrow(() => m_engine.Execute("CREATE INDEX ix_code ON Goods (Code, N)"));
        });
    }

    [Test]
    public void ADroppedTableComesBackWithItsRowsAndIndexesTest()
    {
        m_engine.Execute("BEGIN TRANSACTION");
        m_engine.Execute("DROP TABLE Goods");
        m_engine.Execute("ROLLBACK");

        Assert.Multiple(() =>
        {
            Assert.That(Count(), Is.EqualTo(60));
            Assert.That(Ids("N = 5"), Is.EqualTo("5"));
            Assert.Throws<InvalidOperationException>(() => m_engine.Execute("INSERT INTO Goods VALUES (101, 1, 5)"));
        });
    }

    [Test]
    public async Task ATransactionBegunByAnAsyncCallCoversItsSchemaChangesTest()
    {
        // The catalogue finds the transaction through the execution flow, and what an async method puts
        // there is gone when it returns.
        await BeginAsync();
        m_engine.Execute("CREATE TABLE Passing (Id BIGINT PRIMARY KEY)");
        m_engine.Execute("DROP TABLE Goods");
        m_engine.Execute("ROLLBACK");

        Assert.Multiple(() =>
        {
            Assert.That(m_engine.GetAllTableNames(), Does.Not.Contain("Passing"));
            Assert.That(Count(), Is.EqualTo(60));
        });
    }

    [Test]
    public async Task ATransactionEndedByAnAsyncCallIsNotWrittenToAnyMoreTest()
    {
        m_engine.Execute("BEGIN TRANSACTION");
        m_engine.Execute("CREATE TABLE First (Id BIGINT PRIMARY KEY)");
        await CommitAsync();

        Assert.DoesNotThrow(() => m_engine.Execute("CREATE TABLE Second (Id BIGINT PRIMARY KEY)"));
        Assert.That(m_engine.GetAllTableNames(), Is.SupersetOf(new[] { "First", "Second" }));
    }

    #endregion

    #region Column Types

    [Test]
    public void AnIndexFollowsTheTypeOfItsColumnTest()
    {
        m_engine.Execute("ALTER TABLE Goods ALTER COLUMN N TYPE DECIMAL(10,2)");

        Assert.Multiple(() =>
        {
            Assert.That(Ids("N = 5"), Is.EqualTo("5"));
            Assert.That(Ids("N < 3.5"), Is.EqualTo("1 2 3"));
        });
    }

    [Test]
    public void AChangeOfTypeThatMakesTwoUniqueValuesOneIsRefusedTest()
    {
        m_engine.Execute("CREATE TABLE Codes (Id BIGINT PRIMARY KEY, C TEXT UNIQUE)");
        m_engine.Execute("INSERT INTO Codes VALUES (1, '1'), (2, '01')");

        Assert.Throws<InvalidOperationException>(() => m_engine.Execute("ALTER TABLE Codes ALTER COLUMN C TYPE INT"));
        Assert.That(m_engine.Query("SELECT Id FROM Codes WHERE C = '01'").Single()[0].AsInt64(), Is.EqualTo(2));
    }

    #endregion

    #region Tools

    private async Task BeginAsync()
    {
        await Task.Yield();
        m_engine.Execute("BEGIN TRANSACTION");
    }

    private async Task CommitAsync()
    {
        await Task.Yield();
        m_engine.Execute("COMMIT");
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
