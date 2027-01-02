namespace OutWit.Database.Tests;

/// <summary>
/// A statement that changes a table reads it as it was before the first change. In 15.1.0 and before a row
/// saw those the same statement had written before it.
/// </summary>
[TestFixture]
public sealed class WitSqlEngineStatementStartTests : WitSqlEngineTestsBase
{
    #region Setup

    [SetUp]
    public void MakeTable()
    {
        m_engine.Execute("CREATE TABLE A (Id INTEGER PRIMARY KEY AUTOINCREMENT, N INT, M INT)");
        m_engine.Execute("INSERT INTO A VALUES (1, 1, 0), (2, 2, 0), (3, 3, 0)");
    }

    #endregion

    #region Update Tests

    [TestCase("UPDATE A SET N = (SELECT MAX(N) FROM A) + 1", "1,4,0 2,4,0 3,4,0")]
    [TestCase("UPDATE A SET N = (SELECT MAX(N) FROM A) + 1 WHERE Id IN (1, 2, 3)", "1,4,0 2,4,0 3,4,0")]
    [TestCase("UPDATE A SET M = (SELECT SUM(q.N) FROM A AS q WHERE q.Id <= A.Id), N = N * 10", "1,10,1 2,20,3 3,30,6")]
    [TestCase("UPDATE A SET M = 1 WHERE NOT EXISTS (SELECT 1 FROM A AS q WHERE q.M = 1)", "1,1,1 2,2,1 3,3,1")]
    public void EveryRowIsChangedByWhatWasThereTest(string sql, string expected)
    {
        m_engine.Execute(sql);

        Assert.That(Rows("SELECT Id, N, M FROM A ORDER BY Id"), Is.EqualTo(expected));
    }

    [Test]
    public void WhatATriggerWritesIntoALaterRowStaysTest()
    {
        m_engine.Execute("CREATE TRIGGER Marks AFTER UPDATE OF N ON A FOR EACH ROW WHEN (NEW.Id = 1) BEGIN UPDATE A SET M = 9 WHERE Id = 3; END");

        m_engine.Execute("UPDATE A SET N = (SELECT MAX(N) FROM A)");

        Assert.That(Rows("SELECT Id, N, M FROM A ORDER BY Id"), Is.EqualTo("1,3,0 2,3,0 3,3,9"));
    }

    #endregion

    #region Insert Tests

    [TestCase("INSERT INTO A SELECT Id + 10, (SELECT COUNT(*) FROM A), 1 FROM A", "11,3 12,3 13,3")]
    [TestCase("INSERT INTO A SELECT Id + 10, N, 1 FROM A WHERE NOT EXISTS (SELECT 1 FROM A AS q WHERE q.M = 1)", "11,1 12,2 13,3")]
    [TestCase("INSERT INTO A VALUES (11, (SELECT COUNT(*) FROM A), 1), (12, (SELECT COUNT(*) FROM A), 1)", "11,3 12,3")]
    public void AnInsertDoesNotReadItsOwnRowsTest(string sql, string expected)
    {
        m_engine.Execute(sql);

        Assert.That(Rows("SELECT Id, N FROM A WHERE M = 1 ORDER BY Id"), Is.EqualTo(expected));
    }

    [Test]
    public void AnInsertDoesNotReadThemThroughAViewOrATriggerTest()
    {
        m_engine.Execute("CREATE VIEW V AS SELECT Id, M FROM A");
        m_engine.Execute("CREATE TABLE B (Id INT)");
        m_engine.Execute("CREATE TABLE L (Id INT)");
        m_engine.Execute("CREATE TRIGGER Logs AFTER INSERT ON B FOR EACH ROW BEGIN INSERT INTO L VALUES (NEW.Id); END");

        m_engine.Execute("INSERT INTO A (Id, M) SELECT Id + 10, 1 FROM A WHERE NOT EXISTS (SELECT 1 FROM V WHERE V.M = 1)");
        m_engine.Execute("INSERT INTO B SELECT Id FROM A WHERE Id < 10 AND NOT EXISTS (SELECT 1 FROM L)");

        Assert.That(Rows("SELECT COUNT(*) FROM A"), Is.EqualTo("6"));
        Assert.That(Rows("SELECT Id FROM B ORDER BY Id"), Is.EqualTo("1 2 3"));
    }

    [Test]
    public void AMergeReadsItsQueryFirstTest()
    {
        m_engine.Execute("MERGE INTO A USING (SELECT Id + 1 AS Id, N FROM A) AS s ON A.Id = s.Id WHEN MATCHED THEN UPDATE SET N = s.N WHEN NOT MATCHED THEN INSERT (Id, N, M) VALUES (s.Id, s.N, 0)");

        Assert.That(Rows("SELECT Id, N FROM A ORDER BY Id"), Is.EqualTo("1,1 2,1 3,2 4,3"));
    }

    #endregion

    #region Conflict Tests

    [TestCase("INSERT OR IGNORE INTO A SELECT Id, N, M FROM B", "1,1 2,2 3,3 4,40", 1)]
    [TestCase("INSERT OR REPLACE INTO A SELECT Id, N, M FROM B", "1,1 2,2 3,30 4,40", 2)]
    [TestCase("INSERT INTO A SELECT Id, N, M FROM B ON CONFLICT (Id) DO NOTHING", "1,1 2,2 3,3 4,40", 1)]
    [TestCase("INSERT INTO A SELECT Id, N, M FROM B ON CONFLICT (Id) DO UPDATE SET N = A.N + excluded.N", "1,1 2,2 3,33 4,40", 2)]
    public void AConflictIsResolvedForTheRowsOfAQueryTest(string sql, string expected, int affected)
    {
        m_engine.Execute("CREATE TABLE B (Id INT, N INT, M INT)");
        m_engine.Execute("INSERT INTO B VALUES (3, 30, 0), (4, 40, 0)");

        Assert.That(m_engine.Execute(sql).RowsAffected, Is.EqualTo(affected));
        Assert.That(Rows("SELECT Id, N FROM A ORDER BY Id"), Is.EqualTo(expected));
    }

    #endregion

    #region Empty Table Tests

    [TestCase("COALESCE(SUM(N), 0)", "0")]
    [TestCase("'x' || COUNT(*)", "x0")]
    [TestCase("CASE WHEN MAX(N) IS NULL THEN 'none' ELSE 'some' END", "none")]
    [TestCase("CAST(COUNT(*) AS VARCHAR(5))", "0")]
    [TestCase("-COUNT(*)", "0")]
    [TestCase("COUNT(*) + 1", "1")]
    [TestCase("MAX(N) + 1", "-")]
    [TestCase("1, COUNT(*), SUM(N) IS NULL", "1,0,true")]
    public void WhatIsMadeOfAnAggregateIsWorkedOutOverNoRowsTest(string expression, string expected)
    {
        Assert.That(Rows($"SELECT {expression} FROM A WHERE Id > 100"), Is.EqualTo(expected));
        Assert.That(Rows($"SELECT {expression} FROM A WHERE Id > 100 GROUP BY M"), Is.Empty);
    }

    #endregion

    #region Tools

    private string Rows(string sql) =>
        string.Join(" ", m_engine.Query(sql).Select(row =>
            string.Join(",", Enumerable.Range(0, row.ColumnCount).Select(i => row[i].IsNull ? "-" : row[i].AsString()))));

    #endregion
}
