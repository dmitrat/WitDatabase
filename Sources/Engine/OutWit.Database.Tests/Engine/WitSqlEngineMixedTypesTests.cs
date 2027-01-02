namespace OutWit.Database.Tests.Engine;

/// <summary>
/// Values that are equal are equal for a join, for DISTINCT, for the set operations and for GROUP BY,
/// whatever types their columns have.
/// </summary>
[TestFixture]
public sealed class WitSqlEngineMixedTypesTests : WitSqlEngineTestsBase
{
    #region Joins

    [TestCase("INT", "5", "DECIMAL(10,2)", "5.00")]
    [TestCase("INT", "5", "DOUBLE", "5.0")]
    [TestCase("DECIMAL(10,4)", "1.5", "DECIMAL(10,4)", "1.50")]
    [TestCase("DECIMAL(10,2)", "1.5", "DOUBLE", "1.5")]
    [TestCase("TEXT", "'5'", "INT", "5")]
    [TestCase("TEXT", "'2026-01-05'", "DATE", "'2026-01-05'")]
    [TestCase("TEXT", "'2026-01-05 10:00:00'", "DATETIME", "'2026-01-05 10:00:00'")]
    [TestCase("DATE", "'2026-01-05'", "DATETIME", "'2026-01-05 00:00:00'")]
    [TestCase("TEXT", "'0f8fad5b-d9cb-469f-a165-70867728950e'", "GUID", "'0F8FAD5B-D9CB-469F-A165-70867728950E'")]
    public void AJoinMatchesEqualValuesOfTwoTypesTest(string leftType, string left, string rightType, string right)
    {
        m_engine.Execute($"CREATE TABLE L (Id INT PRIMARY KEY, V {leftType})");
        m_engine.Execute($"CREATE TABLE R (Id INT PRIMARY KEY, V {rightType})");
        m_engine.Execute($"INSERT INTO L VALUES (1, {left}), (2, NULL)");
        m_engine.Execute($"INSERT INTO R VALUES (1, {right}), (2, NULL)");

        Assert.Multiple(() =>
        {
            Assert.That(Count("SELECT COUNT(*) FROM L JOIN R ON L.V = R.V"), Is.EqualTo(1), "INNER JOIN");
            Assert.That(Count("SELECT COUNT(*) FROM R JOIN L ON L.V = R.V"), Is.EqualTo(1), "INNER JOIN, turned round");
            Assert.That(Count("SELECT COUNT(R.Id) FROM L LEFT JOIN R ON L.V = R.V"), Is.EqualTo(1), "LEFT JOIN");
            Assert.That(Count("SELECT COUNT(*) FROM L JOIN R ON L.V = R.V AND L.Id = R.Id"), Is.EqualTo(1), "two keys");
        });
    }

    #endregion

    #region Sets

    [TestCase("1", "1.0")]
    [TestCase("1.5", "1.50")]
    [TestCase("X'0102'", "X'0102'")]
    [TestCase("CAST('2026-01-05' AS DATE)", "CAST('2026-01-05 00:00:00' AS DATETIME)")]
    public void EqualValuesAreOneInASetTest(string left, string right)
    {
        Assert.Multiple(() =>
        {
            Assert.That(m_engine.Query($"SELECT {left} AS V UNION SELECT {right}"), Has.Count.EqualTo(1), "UNION");
            Assert.That(m_engine.Query($"SELECT {left} AS V INTERSECT SELECT {right}"), Has.Count.EqualTo(1), "INTERSECT");
            Assert.That(m_engine.Query($"SELECT {left} AS V EXCEPT SELECT {right}"), Is.Empty, "EXCEPT");
        });
    }

    [Test]
    public void EqualBlobsAreOneGroupTest()
    {
        m_engine.Execute("CREATE TABLE Files (Id INT PRIMARY KEY, Hash BLOB)");
        m_engine.Execute("INSERT INTO Files VALUES (1, X'0102'), (2, X'0102'), (3, X'0201')");

        Assert.Multiple(() =>
        {
            Assert.That(Count("SELECT COUNT(DISTINCT Hash) FROM Files"), Is.EqualTo(2));
            Assert.That(m_engine.Query("SELECT DISTINCT Hash FROM Files"), Has.Count.EqualTo(2));
            Assert.That(m_engine.Query("SELECT Hash, COUNT(*) FROM Files GROUP BY Hash"), Has.Count.EqualTo(2));
        });
    }

    [Test]
    public void RowVersionsAreTheirOwnValuesTest()
    {
        m_engine.Execute("CREATE TABLE Notes (Id INT PRIMARY KEY, Body TEXT, V ROWVERSION)");
        m_engine.Execute("INSERT INTO Notes (Id, Body) VALUES (1, 'a'), (2, 'b'), (3, 'c')");
        m_engine.Execute("UPDATE Notes SET Body = 'd' WHERE Id = 1");

        Assert.Multiple(() =>
        {
            Assert.That(Count("SELECT COUNT(DISTINCT V) FROM Notes"), Is.EqualTo(3));
            Assert.That(Count("SELECT COUNT(*) FROM Notes A JOIN Notes B ON A.V = B.V"), Is.EqualTo(3));
            Assert.That(m_engine.Query("SELECT Id FROM Notes ORDER BY V").Select(row => row[0].AsInt64()),
                Is.EqualTo(new long[] { 2, 3, 1 }));
        });
    }

    #endregion

    #region Comparison

    [TestCase("CAST('2026-01-05' AS DATE) = CAST('2026-01-05 00:00:00' AS DATETIME)", true)]
    [TestCase("CAST('2026-01-05' AS DATE) < CAST('2026-01-05 10:00:00' AS DATETIME)", true)]
    [TestCase("CAST('2026-01-06' AS DATE) > CAST('2026-01-05 10:00:00' AS DATETIME)", true)]
    [TestCase("9007199254740993 = CAST(9007199254740992 AS DECIMAL(20,0))", false)]
    [TestCase("9007199254740993 > CAST(9007199254740992 AS DECIMAL(20,0))", true)]
    public void ValuesOfTwoTypesAreComparedExactlyTest(string condition, bool expected)
    {
        Assert.That(m_engine.Query($"SELECT 1 WHERE {condition}"), Has.Count.EqualTo(expected ? 1 : 0));
    }

    #endregion

    #region Tools

    private long Count(string sql)
    {
        return m_engine.Query(sql).Single()[0].AsInt64();
    }

    #endregion
}
