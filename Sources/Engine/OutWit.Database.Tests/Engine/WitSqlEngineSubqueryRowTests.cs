namespace OutWit.Database.Tests;

/// <summary>
/// Which row a subquery reads when it names a table that is not its own: in every statement, and however
/// deep it stands. In 15.1.0 and before such a name was often taken for the subquery's own column, and the
/// condition held for every row.
/// </summary>
[TestFixture]
public sealed class WitSqlEngineSubqueryRowTests : WitSqlEngineTestsBase
{
    #region Update Tests

    [TestCase("INT PRIMARY KEY", "")]
    [TestCase("INT PRIMARY KEY", "WHERE A.Id IN (1, 2, 3)")]
    [TestCase("INTEGER PRIMARY KEY AUTOINCREMENT", "")]
    [TestCase("INTEGER PRIMARY KEY AUTOINCREMENT", "WHERE Id IN (1, 2, 3)")]
    [TestCase("INTEGER PRIMARY KEY AUTOINCREMENT", "WHERE EXISTS (SELECT 1 FROM A AS x WHERE x.Id = A.Id)")]
    public void AnUpdateTakesTheValueOfItsOwnRowTest(string key, string where)
    {
        MakeTables(key);

        m_engine.Execute($"UPDATE A SET N = (SELECT N FROM B WHERE B.Id = A.Id) {where}");

        Assert.That(Rows("SELECT Id, N FROM A ORDER BY Id"), Is.EqualTo("1,10 2,20 3,-"));
    }

    [Test]
    public void AnUpdateOfOneRowTakesTheValueOfThatRowTest()
    {
        MakeTables("INTEGER PRIMARY KEY AUTOINCREMENT");

        m_engine.Execute("UPDATE A SET N = (SELECT N FROM B WHERE B.Id = A.Id) WHERE Id = 2");
        m_engine.Execute("UPDATE A AS x SET N = (SELECT b.N FROM B AS b WHERE b.Id = x.Id) WHERE x.Id = 1");

        Assert.That(Rows("SELECT Id, N FROM A ORDER BY Id"), Is.EqualTo("1,10 2,20 3,3"));
    }

    [Test]
    public void AnUpsertTakesTheValueOfTheRowThatIsThereTest()
    {
        MakeTables("INT PRIMARY KEY");

        m_engine.Execute("INSERT INTO A VALUES (1, 100), (3, 100) ON CONFLICT (Id) DO UPDATE SET N = excluded.N + (SELECT COUNT(*) FROM B WHERE B.Id = A.Id)");
        m_engine.Execute("INSERT INTO A VALUES (1, 0), (2, 0), (3, 0) ON CONFLICT (Id) DO UPDATE SET N = 0 WHERE NOT EXISTS (SELECT 1 FROM B WHERE B.Id = A.Id)");

        Assert.That(Rows("SELECT Id, N FROM A ORDER BY Id"), Is.EqualTo("1,101 2,2 3,0"));
    }

    [Test]
    public void ATriggerAddsUpTheRowsOfItsParentTest()
    {
        MakeTables("INTEGER PRIMARY KEY AUTOINCREMENT");
        m_engine.Execute("CREATE TRIGGER Sums AFTER INSERT ON B FOR EACH ROW BEGIN UPDATE A SET N = (SELECT SUM(N) FROM B WHERE B.P = A.Id) WHERE Id = NEW.P; END");

        m_engine.Execute("INSERT INTO B VALUES (3, 3, 30), (4, 1, 40), (5, 3, 50)");

        Assert.That(Rows("SELECT Id, N FROM A ORDER BY Id"), Is.EqualTo("1,40 2,2 3,80"));
    }

    #endregion

    #region Delete Tests

    [TestCase("INT PRIMARY KEY")]
    [TestCase("INTEGER PRIMARY KEY AUTOINCREMENT")]
    public void ADeleteTakesTheRowsWithoutAPartnerTest(string key)
    {
        MakeTables(key);

        m_engine.Execute("DELETE FROM A WHERE NOT EXISTS (SELECT 1 FROM B WHERE B.Id = A.Id)");

        Assert.That(Rows("SELECT Id FROM A ORDER BY Id"), Is.EqualTo("1 2"));
    }

    // The condition compared B with itself, and the table was emptied
    [TestCase("DELETE FROM A WHERE EXISTS (SELECT 1 FROM B WHERE B.Id = A.Id)", "3")]
    [TestCase("DELETE FROM A AS x WHERE EXISTS (SELECT 1 FROM B AS y WHERE y.Id = x.Id)", "3")]
    [TestCase("DELETE FROM A WHERE EXISTS (SELECT 1 FROM B WHERE B.P = A.Id)", "1 3")]
    [TestCase("DELETE FROM A WHERE Id IN (SELECT B.Id FROM B WHERE B.Id = A.Id AND B.P = 2)", "3")]
    public void ADeleteLeavesTheRowsWithoutAPartnerTest(string sql, string expected)
    {
        MakeTables("INT PRIMARY KEY");

        m_engine.Execute(sql);

        Assert.That(Rows("SELECT Id FROM A ORDER BY Id"), Is.EqualTo(expected));
    }

    // Both shortcuts of a key, and the one of an index, worked the value out once for all rows
    [TestCase("INT PRIMARY KEY", "Id = (SELECT MAX(q.Id) FROM T AS q WHERE q.G = T.G)")]
    [TestCase("INT PRIMARY KEY", "N = (SELECT MAX(q.N) FROM T AS q WHERE q.G = T.G)")]
    [TestCase("INT PRIMARY KEY", "G >= 0 AND Id = (SELECT MAX(q.Id) FROM T AS q WHERE q.G = T.G)")]
    [TestCase("INTEGER PRIMARY KEY AUTOINCREMENT", "Id = (SELECT MAX(q.Id) FROM T AS q WHERE q.G = T.G)")]
    [TestCase("INTEGER PRIMARY KEY AUTOINCREMENT", "(SELECT MAX(q.Id) FROM T AS q WHERE q.G = T.G) = Id")]
    [TestCase("INTEGER PRIMARY KEY AUTOINCREMENT", "Id IN ((SELECT MAX(q.Id) FROM T AS q WHERE q.G = T.G), 0)")]
    public void TheLastRowOfEveryGroupIsFoundTest(string key, string condition)
    {
        m_engine.Execute($"CREATE TABLE T (Id {key}, G INT, N INT)");
        m_engine.Execute("CREATE INDEX IxN ON T (N)");
        m_engine.Execute("INSERT INTO T VALUES " + string.Join(", ", Enumerable.Range(1, 60).Select(i => $"({i}, {i % 3}, {i})")));

        Assert.That(Rows($"SELECT Id FROM T WHERE {condition}"), Is.EqualTo("58 59 60"));
        Assert.That(m_engine.Execute($"UPDATE T SET G = G WHERE {condition}").RowsAffected, Is.EqualTo(3));
        Assert.That(m_engine.Execute($"DELETE FROM T WHERE {condition}").RowsAffected, Is.EqualTo(3));
        Assert.That(Rows("SELECT MAX(Id) FROM T"), Is.EqualTo("57"));
    }

    [Test]
    public void ASubqueryThatNamesItsOwnTableIsWorkedOutOnceTest()
    {
        MakeTables("INTEGER PRIMARY KEY AUTOINCREMENT");

        m_engine.Execute("DELETE FROM A WHERE Id = (SELECT MAX(A.Id) FROM A)");

        Assert.That(Rows("SELECT Id FROM A ORDER BY Id"), Is.EqualTo("1 2"));
    }

    #endregion

    #region Returning Tests

    [TestCase("UPDATE A SET N = 0 WHERE Id = 2")]
    [TestCase("UPDATE A SET N = 0 WHERE Id IN (2, 9)")]
    [TestCase("DELETE FROM A WHERE Id = 2")]
    [TestCase("DELETE FROM A WHERE Id IN (2, 9)")]
    public void WhatComesBackIsOfTheRowTest(string sql)
    {
        MakeTables("INTEGER PRIMARY KEY AUTOINCREMENT");

        Assert.That(Rows($"{sql} RETURNING Id, (SELECT N FROM B WHERE B.Id = A.Id)"), Is.EqualTo("2,20"));
    }

    #endregion

    #region Depth Tests

    [TestCase("SELECT x.Id FROM A AS x WHERE EXISTS (SELECT 1 FROM B AS y WHERE y.Id = 1 AND EXISTS (SELECT 1 FROM B AS z WHERE z.Id = x.Id))", "1 2")]
    [TestCase("SELECT x.Id, (SELECT COUNT(*) FROM B AS y WHERE y.Id IN (SELECT z.Id FROM B AS z WHERE z.Id = x.Id)) AS K FROM A AS x ORDER BY x.Id", "1,1 2,1 3,0")]
    [TestCase("SELECT x.Id FROM A AS x WHERE EXISTS (SELECT 1 FROM B AS y WHERE EXISTS (SELECT 1 FROM B AS z WHERE z.Id > y.Id AND EXISTS (SELECT 1 FROM A AS w WHERE w.Id = x.Id AND w.Id = y.Id)))", "1")]
    [TestCase("SELECT x.Id FROM A AS x WHERE x.Id = (SELECT MAX(q.M) FROM (SELECT z.Id AS M FROM B AS z WHERE z.Id = x.Id) AS q) ORDER BY x.Id", "1 2")]
    public void ASubqueryInASubqueryReadsTheOutermostRowTest(string sql, string expected)
    {
        MakeTables("INT PRIMARY KEY");

        Assert.That(Rows(sql), Is.EqualTo(expected));
    }

    #endregion

    #region Group Tests

    [TestCase("SELECT x.N, COUNT(*) FROM F AS x GROUP BY x.N HAVING COUNT(*) = (SELECT COUNT(*) FROM F AS r WHERE r.N = x.N AND r.Id > 1)", "6,1")]
    [TestCase("SELECT COUNT(*) FROM F GROUP BY N HAVING EXISTS (SELECT 1 FROM F AS r WHERE r.Id = F.N - 4)", "2 1")]
    [TestCase("SELECT N FROM F GROUP BY N HAVING EXISTS (SELECT 1 FROM F AS r WHERE r.Id = F.N - 5)", "6")]
    [TestCase("SELECT x.N AS G FROM F AS x GROUP BY x.N ORDER BY (SELECT COUNT(*) FROM F AS r WHERE r.N < x.N) DESC", "6 5")]
    [TestCase("SELECT x.Id, RANK() OVER (ORDER BY x.N) AS R FROM F AS x ORDER BY (SELECT COUNT(*) FROM F AS r WHERE r.Id > x.Id)", "3,1 2,3 1,1")]
    public void ASubqueryReadsTheKeyOfTheGroupTest(string sql, string expected)
    {
        m_engine.Execute("CREATE TABLE F (Id INT, N INT)");
        m_engine.Execute("INSERT INTO F VALUES (1, 5), (2, 6), (3, 5)");

        Assert.That(Rows(sql), Is.EqualTo(expected));
    }

    #endregion

    #region With Tests

    [TestCase("SELECT x.Id FROM A AS x WHERE x.Id IN (WITH q AS (SELECT Id FROM B) SELECT Id FROM q) ORDER BY x.Id", "1 2")]
    [TestCase("SELECT x.Id, (WITH q AS (SELECT N FROM B WHERE B.Id = x.Id) SELECT SUM(q.N) FROM q) AS S FROM A AS x ORDER BY x.Id", "1,10 2,20 3,-")]
    [TestCase("WITH q AS (SELECT 2 AS N) SELECT x.Id, (WITH q AS (SELECT 7 AS N) SELECT N FROM q) AS I, (SELECT N FROM q) AS O FROM A AS x ORDER BY x.Id", "1,7,2 2,7,2 3,7,2")]
    public void AWithOfASubqueryHoldsForOneEvaluationTest(string sql, string expected)
    {
        MakeTables("INT PRIMARY KEY");

        Assert.That(Rows(sql), Is.EqualTo(expected));
    }

    [Test]
    public void TwoNamesOfOneWithAreStillRefusedTest()
    {
        MakeTables("INT PRIMARY KEY");

        Assert.Throws<InvalidOperationException>(() => Rows("WITH q AS (SELECT 1 AS N), q AS (SELECT 2 AS N) SELECT N FROM q"));
        Assert.Throws<InvalidOperationException>(() => Rows("SELECT Id FROM A WHERE Id IN (WITH q AS (SELECT 1 AS N), q AS (SELECT 2 AS N) SELECT N FROM q)"));
    }

    [Test]
    public void AWithOfAnInsertEndsWithItTest()
    {
        MakeTables("INT PRIMARY KEY");
        m_engine.Execute("CREATE TRIGGER Copies AFTER DELETE ON B FOR EACH ROW BEGIN INSERT INTO A SELECT d.Id, 0 FROM (WITH q AS (SELECT OLD.Id + 10 AS Id) SELECT Id FROM q) AS d; END");

        m_engine.Execute("INSERT INTO A SELECT d.Id, 0 FROM (WITH q AS (SELECT 4 AS Id) SELECT Id FROM q) AS d; INSERT INTO A SELECT d.Id, 0 FROM (WITH q AS (SELECT 5 AS Id) SELECT Id FROM q) AS d");
        m_engine.Execute("DELETE FROM B");

        Assert.That(Rows("SELECT Id FROM A ORDER BY Id"), Is.EqualTo("1 2 3 4 5 11 12"));
    }

    #endregion

    #region Tools

    private void MakeTables(string key)
    {
        m_engine.Execute($"CREATE TABLE A (Id {key}, N INT)");
        m_engine.Execute("CREATE TABLE B (Id INT PRIMARY KEY, P INT, N INT)");
        m_engine.Execute("INSERT INTO A VALUES (1, 1), (2, 2), (3, 3)");
        m_engine.Execute("INSERT INTO B VALUES (1, 2, 10), (2, 2, 20)");
    }

    private string Rows(string sql) =>
        string.Join(" ", m_engine.Query(sql).Select(row =>
            string.Join(",", Enumerable.Range(0, row.ColumnCount).Select(i => row[i].IsNull ? "-" : row[i].AsString()))));

    #endregion
}
