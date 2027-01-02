namespace OutWit.Database.Tests;

/// <summary>
/// Where the names of a <c>WITH</c> hold: in the query it stands in and in everything inside of it, and
/// nowhere else.
/// </summary>
/// <remarks>
/// In 15.1.0 and before all names of a statement were in one list. A view with a <c>WITH</c> could not be
/// read twice, a view over a table read the query of that name instead, and a query that read the table it
/// was named after ended the process with a stack overflow.
/// </remarks>
[TestFixture]
public sealed class WitSqlEngineCteScopeTests : WitSqlEngineTestsBase
{
    #region Setup

    [SetUp]
    public void MakeTables()
    {
        m_engine.Execute("CREATE TABLE T (Id INT, N INT)");
        m_engine.Execute("INSERT INTO T VALUES (1, 5), (2, 6), (3, 7)");
        m_engine.Execute("CREATE VIEW Plain AS SELECT Id, N FROM T");
        m_engine.Execute("CREATE VIEW Own AS WITH q AS (SELECT MAX(N) AS M FROM T) SELECT Id, N FROM T WHERE N = (SELECT M FROM q)");
    }

    #endregion

    #region View Tests

    [TestCase("SELECT a.Id FROM Own AS a JOIN Own AS b ON a.Id = b.Id", "3")]
    [TestCase("SELECT T.Id FROM T WHERE T.N = (SELECT MAX(N) FROM Own)", "3")]
    [TestCase("WITH q AS (SELECT 3 AS Id) SELECT Own.N, q.Id FROM Own JOIN q ON q.Id = Own.Id", "7,3")]
    [TestCase("WITH q AS (SELECT 1 AS M) SELECT Own.Id, (SELECT M FROM q) AS M FROM Own", "3,1")]
    public void AViewWithAWithIsReadAnywhereTest(string sql, string expected)
    {
        Assert.That(Rows(sql), Is.EqualTo(expected));
    }

    [Test]
    public void AViewReadsItsTableWhateverTheQueryCallsItsOwnTest()
    {
        Assert.That(Rows("WITH T AS (SELECT 9 AS Id, 9 AS N) SELECT Id FROM Plain ORDER BY Id"), Is.EqualTo("1 2 3"));
        Assert.That(Rows("WITH T AS (SELECT 9 AS Id, 9 AS N) SELECT Id FROM Own"), Is.EqualTo("3"));
    }

    #endregion

    #region Name Tests

    [TestCase("WITH T AS (SELECT 9 AS Id) SELECT Id FROM T", "9")]
    [TestCase("WITH T AS (SELECT 9 AS Id) SELECT COUNT(*) FROM T", "1")]
    [TestCase("WITH T AS (SELECT 9 AS Id) SELECT (SELECT COUNT(*) FROM T) AS K", "1")]
    [TestCase("WITH T AS (SELECT 9 AS Id) SELECT d.M FROM (SELECT MAX(Id) AS M FROM T) AS d", "9")]
    public void AQueryOfAWithHidesTheTableOfItsNameTest(string sql, string expected)
    {
        m_engine.Execute("CREATE INDEX IxId ON T (Id)");

        Assert.That(Rows(sql), Is.EqualTo(expected));
    }

    [Test]
    public void AQueryNamedAfterTheTableItReadsReadsTheTableTest()
    {
        Assert.That(Rows("WITH T AS (SELECT Id FROM T WHERE Id > 1) SELECT Id FROM T ORDER BY Id"), Is.EqualTo("2 3"));
    }

    [Test]
    public void TwoQueriesThatWaitForEachOtherAreRefusedTest()
    {
        Assert.Throws<InvalidOperationException>(() => Rows("WITH a AS (SELECT N FROM b), b AS (SELECT N FROM a) SELECT N FROM a"));
        Assert.Throws<InvalidOperationException>(() => Rows("WITH RECURSIVE a AS (SELECT N FROM b UNION ALL SELECT 1), b AS (SELECT N FROM a UNION ALL SELECT 1) SELECT N FROM a"));
    }

    [TestCase("SELECT d.Id, e.Id AS I FROM (WITH q AS (SELECT 1 AS Id) SELECT Id FROM q) AS d, (WITH q AS (SELECT 2 AS Id) SELECT Id FROM q) AS e", "1,2")]
    [TestCase("WITH r AS (SELECT 1 AS N), q AS (SELECT N FROM r) SELECT (WITH r AS (SELECT 5 AS N) SELECT q.N FROM q) AS K", "1")]
    [TestCase("WITH r AS (SELECT 1 AS N), q AS (SELECT N FROM r) SELECT (WITH r AS (SELECT 5 AS N) SELECT q.N + r.N FROM q, r) AS K", "6")]
    [TestCase("SELECT T.Id, (WITH q AS (SELECT T.N AS M) SELECT COUNT(*) FROM T AS x WHERE x.N <= (SELECT M FROM q)) AS K FROM T ORDER BY T.Id", "1,1 2,2 3,3")]
    public void AQueryIsReadWhereItsWithStandsTest(string sql, string expected)
    {
        Assert.That(Rows(sql), Is.EqualTo(expected));
    }

    #endregion

    #region Recursive Tests

    [TestCase("WITH RECURSIVE r AS (SELECT 1 AS N UNION ALL SELECT N + 1 FROM r WHERE N < 3) SELECT N FROM r", "1 2 3")]
    [TestCase("WITH RECURSIVE r AS (SELECT Id, N FROM T WHERE Id = 1 UNION ALL SELECT T.Id, T.N + r.N FROM T JOIN r ON T.Id = r.Id + 1) SELECT r.N FROM r", "5 11 18")]
    public void TheColumnsAreCalledAsInTheFirstQueryTest(string sql, string expected)
    {
        Assert.That(Rows(sql), Is.EqualTo(expected));
    }

    [TestCase("WITH RECURSIVE r(N) AS (SELECT 1 UNION ALL SELECT N + 1 FROM r WHERE N < 4 LIMIT 2) SELECT N FROM r", "1 2")]
    [TestCase("WITH RECURSIVE r(N) AS (SELECT 1 UNION ALL SELECT N + 1 FROM r LIMIT 3 OFFSET 2) SELECT N FROM r", "3 4 5")]
    [TestCase("WITH RECURSIVE r(N) AS (SELECT 1 UNION ALL SELECT N + 1 FROM r WHERE N < 4 ORDER BY 1 DESC LIMIT 2) SELECT N FROM r", "4 3")]
    [TestCase("WITH RECURSIVE r(N) AS (SELECT 1 UNION ALL SELECT N + 1 FROM r WHERE N < 4 LIMIT 0) SELECT COUNT(*) FROM r", "0")]
    public void TheLimitOfADefinitionIsReadTest(string sql, string expected)
    {
        Assert.That(Rows(sql), Is.EqualTo(expected));
    }

    [TestCase("WITH RECURSIVE r(N) AS (SELECT 1 UNION ALL SELECT 10 UNION ALL SELECT N + 1 FROM r WHERE N < 3) SELECT N FROM r ORDER BY N", "1 2 3 10")]
    [TestCase("WITH RECURSIVE r(N) AS (SELECT 1 UNION ALL SELECT N + 1 FROM r WHERE N < 2 UNION ALL SELECT N + 10 FROM r WHERE N < 3) SELECT N FROM r ORDER BY N", "1 2 11 12")]
    [TestCase("WITH RECURSIVE r(N) AS (SELECT 1 UNION SELECT (N * 2) % 7 FROM r) SELECT N FROM r ORDER BY N", "1 2 4")]
    [TestCase("WITH RECURSIVE r(N) AS (WITH s AS (SELECT 1 AS Z) SELECT Z FROM s UNION ALL SELECT r.N + s.Z FROM r, s WHERE N < 3) SELECT N FROM r", "1 2 3")]
    [TestCase("WITH RECURSIVE q AS (WITH q AS (SELECT Id FROM T) SELECT Id FROM q WHERE Id > 1) SELECT Id FROM q", "2 3")]
    [TestCase("WITH RECURSIVE q AS (SELECT Id FROM T), r(N) AS (SELECT 1 UNION ALL SELECT N + 1 FROM r WHERE N < 2) SELECT COUNT(*) FROM q JOIN r ON q.Id = r.N", "2")]
    public void EveryQueryOfADefinitionIsReadTest(string sql, string expected)
    {
        Assert.That(Rows(sql), Is.EqualTo(expected));
    }

    [Test]
    public void ARecursiveQueryOfASubqueryIsReadForEveryRowTest()
    {
        Assert.That(Rows("SELECT Id, (WITH RECURSIVE r AS (SELECT 1 AS N UNION ALL SELECT N + 1 FROM r WHERE N < T.Id) SELECT SUM(N) FROM r) AS K FROM T ORDER BY Id"),
            Is.EqualTo("1,1 2,3 3,6"));
    }

    [TestCase("WITH RECURSIVE r AS (SELECT N FROM r UNION ALL SELECT 1) SELECT N FROM r")]
    [TestCase("WITH RECURSIVE r AS (SELECT 1 AS N EXCEPT SELECT N FROM r) SELECT N FROM r")]
    [TestCase("WITH RECURSIVE r AS (SELECT 1 AS N UNION ALL SELECT N FROM r UNION ALL SELECT 2) SELECT N FROM r")]
    [TestCase("WITH RECURSIVE r AS (SELECT 1 AS N UNION ALL SELECT N FROM r UNION SELECT N FROM r) SELECT N FROM r")]
    [TestCase("WITH RECURSIVE r AS (SELECT 1 AS N UNION ALL SELECT N, 2 FROM r) SELECT N FROM r")]
    public void ADefinitionThatCannotBeReadStepByStepIsRefusedTest(string sql)
    {
        Assert.Throws<InvalidOperationException>(() => Rows(sql));
    }

    [Test]
    public void AThousandStepsAreTakenAndNotOneMoreTest()
    {
        Assert.That(Rows("WITH RECURSIVE r(N) AS (SELECT 1 UNION ALL SELECT N + 1 FROM r WHERE N < 1000) SELECT MAX(N) FROM r"), Is.EqualTo("1000"));
        Assert.Throws<InvalidOperationException>(() => Rows("WITH RECURSIVE r(N) AS (SELECT 1 UNION ALL SELECT N + 1 FROM r WHERE N < 1002) SELECT MAX(N) FROM r"));
    }

    #endregion

    #region Tools

    private string Rows(string sql) =>
        string.Join(" ", m_engine.Query(sql).Select(row =>
            string.Join(",", Enumerable.Range(0, row.ColumnCount).Select(i => row[i].IsNull ? "-" : row[i].AsString()))));

    #endregion
}
