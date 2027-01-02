namespace OutWit.Database.Tests;

/// <summary>
/// A primary key holds no NULL in a table made from now on, and a table made before stays as it is.
/// </summary>
/// <remarks>
/// In 15.1.0 and before every key took NULL, and as often as it was given, since no two are equal.
/// </remarks>
[TestFixture]
public sealed class WitSqlEngineKeyNullTests : WitSqlEngineTestsBase
{
    #region New Table Tests

    [TestCase("Id INT PRIMARY KEY, N INT", "INSERT INTO T (Id, N) VALUES (NULL, 1)")]
    [TestCase("Id INT PRIMARY KEY, N INT", "INSERT INTO T (N) VALUES (1)")]
    [TestCase("Id INT PRIMARY KEY, N INT", "INSERT INTO T SELECT NULL, 1")]
    [TestCase("Id VARCHAR(10) PRIMARY KEY, N INT", "INSERT INTO T VALUES (NULL, 1)")]
    [TestCase("Id INT, N INT, PRIMARY KEY (Id)", "INSERT INTO T VALUES (NULL, 1)")]
    [TestCase("Id INT, N INT, PRIMARY KEY (Id, N)", "INSERT INTO T VALUES (1, NULL)")]
    [TestCase("Id BIGINT, N INT, PRIMARY KEY (Id, N)", "INSERT INTO T VALUES (NULL, 1)")]
    [TestCase("Id INT, N INT, CONSTRAINT pk PRIMARY KEY (Id)", "INSERT INTO T (N) VALUES (1)")]
    [TestCase("Id INT PRIMARY KEY, N INT", "MERGE INTO T USING (SELECT 1 AS X) AS s ON T.N = s.X "
        + "WHEN NOT MATCHED THEN INSERT (N) VALUES (s.X)")]
    public void AKeyTakesNoNullTest(string columns, string insert)
    {
        m_engine.Execute($"CREATE TABLE T ({columns})");

        var refusal = Assert.Throws<InvalidOperationException>(() => m_engine.Execute(insert));

        Assert.Multiple(() =>
        {
            Assert.That(refusal!.Message, Does.StartWith("NOT NULL constraint failed: T."));
            Assert.That(m_engine.Query("SELECT COUNT(*) FROM T")[0][0].AsInt64(), Is.Zero);
        });
    }

    [Test]
    public void AKeyIsNotChangedToNullTest()
    {
        m_engine.Execute("CREATE TABLE T (Id INT PRIMARY KEY, N INT)");
        m_engine.Execute("INSERT INTO T VALUES (1, 1), (2, 2)");

        Assert.Multiple(() =>
        {
            Assert.Throws<InvalidOperationException>(() => m_engine.Execute("UPDATE T SET Id = NULL WHERE N = 1"));
            Assert.Throws<InvalidOperationException>(() => m_engine.Execute("UPDATE T SET Id = NULL"));
            Assert.That(Rows("SELECT Id, N FROM T ORDER BY Id"), Is.EqualTo("1,1 2,2"));
        });
    }

    [TestCase("CREATE TABLE T (Id INT NULL PRIMARY KEY)")]
    [TestCase("CREATE TABLE T (Id INT PRIMARY KEY NULL)")]
    [TestCase("CREATE TABLE T (Id INT NULL, N INT, PRIMARY KEY (N, Id))")]
    public void AKeyDeclaredNullIsRefusedTest(string sql)
    {
        var refusal = Assert.Throws<InvalidOperationException>(() => m_engine.Execute(sql));

        Assert.Multiple(() =>
        {
            Assert.That(refusal!.Message, Does.Contain("'Id'"));
            Assert.That(m_engine.GetAllTableNames(), Is.Empty);
        });
    }

    [Test]
    public void TheNotNullOfAKeyIsNotDroppedTest()
    {
        m_engine.Execute("CREATE TABLE T (A INT, B INT NOT NULL, PRIMARY KEY (A))");

        Assert.Multiple(() =>
        {
            Assert.Throws<InvalidOperationException>(() => m_engine.Execute("ALTER TABLE T ALTER COLUMN A DROP NOT NULL"));
            Assert.DoesNotThrow(() => m_engine.Execute("ALTER TABLE T ALTER COLUMN B DROP NOT NULL"));
        });
    }

    #endregion

    #region Generated Key Tests

    [TestCase("INSERT INTO T (Id, N) VALUES (NULL, 7)")]
    [TestCase("INSERT INTO T VALUES (NULL, 7)")]
    [TestCase("INSERT INTO T (N) VALUES (7)")]
    [TestCase("INSERT INTO T SELECT NULL, 7")]
    [TestCase("INSERT INTO T (N) SELECT 7")]
    [TestCase("MERGE INTO T USING (SELECT 7 AS N) AS s ON T.N = s.N WHEN NOT MATCHED THEN INSERT (Id, N) VALUES (NULL, s.N)")]
    public void ANullForAGeneratedKeyIsTheNextNumberTest(string insert)
    {
        m_engine.Execute("CREATE TABLE T (Id BIGINT PRIMARY KEY, N INT)");
        m_engine.Execute("INSERT INTO T VALUES (5, 1)");
        m_engine.Execute(insert);

        Assert.Multiple(() =>
        {
            Assert.That(Rows("SELECT Id, N FROM T ORDER BY Id"), Is.EqualTo("5,1 6,7"));
            Assert.That(Rows("SELECT N FROM T WHERE Id = 6"), Is.EqualTo("7"));
        });
    }

    [TestCase("INSERT INTO T SELECT 50, 1")]
    [TestCase("INSERT INTO T (N, Id) SELECT 1, 50")]
    [TestCase("MERGE INTO T USING (SELECT 50 AS Id) AS s ON T.Id = s.Id WHEN NOT MATCHED THEN INSERT (Id, N) VALUES (s.Id, 1)")]
    public void TheCounterMovesBehindAKeyThatIsGivenTest(string insert)
    {
        m_engine.Execute("CREATE TABLE T (Id BIGINT PRIMARY KEY, N INT)");
        m_engine.Execute(insert);
        m_engine.Execute("INSERT INTO T (N) VALUES (2)");

        Assert.That(Rows("SELECT Id, N FROM T ORDER BY Id"), Is.EqualTo("50,1 51,2"));
    }

    [Test]
    public void TheLastKeyOfAnInsertFromAQueryIsKnownTest()
    {
        m_engine.Execute("CREATE TABLE T (Id BIGINT PRIMARY KEY, N INT)");
        m_engine.Execute("INSERT INTO T VALUES (1, 1), (2, 2)");
        m_engine.Execute("INSERT INTO T (N) SELECT N FROM T");

        Assert.That(m_engine.LastInsertRowId, Is.EqualTo(4));
    }

    [Test]
    public void AMergedRowGetsItsRowVersionTest()
    {
        m_engine.Execute("CREATE TABLE T (Id INT PRIMARY KEY, V ROWVERSION, N INT)");
        m_engine.Execute("CREATE TABLE S (Id INT)");
        m_engine.Execute("INSERT INTO S VALUES (1), (2)");
        m_engine.Execute("MERGE INTO T USING S ON T.Id = S.Id "
            + "WHEN NOT MATCHED THEN INSERT VALUES (S.Id, 7)");

        Assert.Multiple(() =>
        {
            Assert.That(Rows("SELECT Id, N FROM T ORDER BY Id"), Is.EqualTo("1,7 2,7"));
            Assert.That(Rows("SELECT COUNT(DISTINCT V) FROM T"), Is.EqualTo("2"));
        });
    }

    #endregion

    #region Old Table Tests

    [Test]
    public void ATableFromBeforeKeepsItsNullsUntilItIsAskedNotToTest()
    {
        MakeTableOfBefore();
        m_engine.Execute("INSERT INTO T VALUES (NULL, 1), (NULL, 2), (3, 3)");
        m_engine.Execute("UPDATE T SET Id = NULL WHERE N = 3");

        Assert.Throws<InvalidOperationException>(() => m_engine.Execute("ALTER TABLE T ALTER COLUMN Id SET NOT NULL"));

        m_engine.Execute("UPDATE T SET Id = N");
        m_engine.Execute("ALTER TABLE T ALTER COLUMN Id SET NOT NULL");

        Assert.Multiple(() =>
        {
            Assert.Throws<InvalidOperationException>(() => m_engine.Execute("INSERT INTO T VALUES (NULL, 4)"));
            Assert.That(Rows("SELECT Id, N FROM T ORDER BY Id"), Is.EqualTo("1,1 2,2 3,3"));
        });
    }

    #endregion

    #region Foreign Key Tests

    [TestCase("ON DELETE SET NULL", "DELETE FROM Parent WHERE Id = 1")]
    [TestCase("ON UPDATE SET NULL", "UPDATE Parent SET Id = 9 WHERE Id = 1")]
    [TestCase("ON DELETE SET DEFAULT", "DELETE FROM Parent WHERE Id = 1")]
    public void AForeignKeyDoesNotWriteNullWhereNoneMayBeTest(string action, string sql)
    {
        m_engine.Execute("CREATE TABLE Parent (Id INT PRIMARY KEY)");
        m_engine.Execute($"CREATE TABLE Child (Id INT PRIMARY KEY, P INT NOT NULL REFERENCES Parent(Id) {action})");
        m_engine.Execute("INSERT INTO Parent VALUES (1)");
        m_engine.Execute("INSERT INTO Child VALUES (1, 1)");

        Assert.Throws<InvalidOperationException>(() => m_engine.Execute(sql));

        Assert.Multiple(() =>
        {
            Assert.That(Rows("SELECT Id FROM Parent"), Is.EqualTo("1"));
            Assert.That(Rows("SELECT Id, P FROM Child"), Is.EqualTo("1,1"));
        });
    }

    #endregion

    #region Schema Tests

    [TestCase("SELECT P.Id, C.Id FROM P LEFT JOIN C ON C.Id = P.Id", "False True")]
    [TestCase("SELECT P.Id, C.Id FROM P RIGHT JOIN C ON C.Id = P.Id", "True False")]
    [TestCase("SELECT P.Id, C.Id FROM P FULL JOIN C ON C.Id = P.Id", "True True")]
    [TestCase("SELECT P.Id, C.Id FROM P JOIN C ON C.Id = P.Id", "False False")]
    [TestCase("SELECT P.Id, C.Id FROM P LEFT JOIN C ON C.Id > P.Id", "False True")]
    [TestCase("SELECT Id, Id FROM P UNION ALL SELECT Id, NULL FROM C", "False True")]
    public void AColumnSaysThatItMayBeNullWhereARowMayBeMissingTest(string sql, string expected)
    {
        m_engine.Execute("CREATE TABLE P (Id INT PRIMARY KEY)");
        m_engine.Execute("CREATE TABLE C (Id INT PRIMARY KEY)");
        m_engine.Execute("INSERT INTO P VALUES (1), (2)");
        m_engine.Execute("INSERT INTO C VALUES (2), (3)");

        using var result = m_engine.Execute(sql);

        Assert.That(string.Join(" ", result.Columns.Select(column => column.IsNullable)), Is.EqualTo(expected));
    }

    #endregion

    #region Tools

    /// <summary>
    /// A table whose definition is as 15.1.0 and before wrote it: the key is not marked NOT NULL.
    /// </summary>
    private void MakeTableOfBefore()
    {
        m_engine.Execute("CREATE TABLE T (Id INT PRIMARY KEY, N INT)");
        m_engine.Catalog.SetColumnNotNull("T", "Id", notNull: false);
    }

    private string Rows(string sql)
    {
        return string.Join(" ", m_engine.Query(sql)
            .Select(row => string.Join(",", row.Values.Select(value => value.IsNull ? "-" : value.AsString()))));
    }

    #endregion
}
