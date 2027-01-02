namespace OutWit.Database.Tests;

/// <summary>
/// <c>DISTINCT</c> inside an aggregate, and window functions inside an expression.
/// </summary>
/// <remarks>
/// In 15.1.0 and before every aggregate but <c>COUNT</c> took each value as often as it came, and a window
/// function was known only as a whole item of the select list.
/// </remarks>
[TestFixture]
public sealed class WitSqlEngineDistinctAggregateTests : WitSqlEngineTestsBase
{
    #region Setup

    public override void Setup()
    {
        base.Setup();

        m_engine.Execute("CREATE TABLE D (Id INT PRIMARY KEY, K INT, V INT, S VARCHAR(5))");
        m_engine.Execute("INSERT INTO D VALUES (1, 1, 5, 'a'), (2, 1, 5, 'a'), (3, 1, 2, 'b'), (4, 2, 5, NULL), (5, 2, NULL, NULL)");
    }

    #endregion

    #region Distinct Tests

    [TestCase("SUM(DISTINCT V)", "7")]
    [TestCase("AVG(DISTINCT V)", "3.5")]
    [TestCase("COUNT(DISTINCT V)", "2")]
    [TestCase("MIN(DISTINCT V)", "2")]
    [TestCase("MAX(DISTINCT V)", "5")]
    [TestCase("GROUP_CONCAT(DISTINCT S)", "a,b")]
    [TestCase("SUM(V)", "17")]
    [TestCase("COUNT(V)", "4")]
    [TestCase("SUM(DISTINCT V) + 0", "7")]
    [TestCase("AVG(DISTINCT V) + 0", "3.5")]
    [TestCase("COUNT(DISTINCT V) + 0", "2")]
    [TestCase("COUNT(V) + 0", "4")]
    [TestCase("COUNT(*) + 0", "5")]
    [TestCase("MIN(DISTINCT V) + MAX(V)", "7")]
    [TestCase("COALESCE(GROUP_CONCAT(DISTINCT S), '')", "a,b")]
    [TestCase("SUM(DISTINCT V % 3)", "2")]
    public void EachValueIsTakenOnceTest(string aggregate, string expected)
    {
        Assert.That(Rows($"SELECT {aggregate} AS A FROM D"), Is.EqualTo(expected));
    }

    [TestCase("SELECT K, SUM(DISTINCT V) AS A, SUM(V) AS B FROM D GROUP BY K ORDER BY K", "1,7,12 2,5,5")]
    [TestCase("SELECT K FROM D GROUP BY K HAVING SUM(DISTINCT V) = 7", "1")]
    [TestCase("SELECT K FROM D GROUP BY K ORDER BY SUM(DISTINCT V)", "2 1")]
    [TestCase("SELECT K, COUNT(DISTINCT S) AS A FROM D GROUP BY K ORDER BY K", "1,2 2,0")]
    [TestCase("SELECT SUM(DISTINCT V) AS A FROM D WHERE Id > 4", "-")]
    [TestCase("SELECT COUNT(DISTINCT V) AS A FROM D WHERE Id > 4", "0")]
    public void EachGroupHasItsOwnTest(string sql, string expected)
    {
        Assert.That(Rows(sql), Is.EqualTo(expected));
    }

    [TestCase("SELECT MAX(V) BETWEEN 1 AND 9 AS A FROM D WHERE Id = 1", "true")]
    [TestCase("SELECT CAST(SUM(V) AS TEXT) AS A FROM D WHERE Id = 1", "5")]
    [TestCase("SELECT CASE COUNT(*) WHEN 1 THEN 'one' ELSE 'more' END AS A FROM D WHERE Id = 1", "one")]
    [TestCase("SELECT COALESCE(SUM(OVERT), 0) AS A FROM (SELECT V AS OVERT FROM D WHERE Id = 5) AS q", "0")]
    public void AnAggregateOverOneRowOfAKeyIsOneTest(string sql, string expected)
    {
        Assert.That(Rows(sql), Is.EqualTo(expected));
    }

    #endregion

    #region Window Tests

    [TestCase("SELECT Id, V - LAG(V) OVER (ORDER BY Id) AS A FROM D ORDER BY Id", "1,- 2,0 3,-3 4,3 5,-")]
    [TestCase("SELECT Id, COALESCE(LAG(V) OVER (ORDER BY Id), 0) AS A FROM D ORDER BY Id", "1,0 2,5 3,5 4,2 5,5")]
    [TestCase("SELECT Id, CASE WHEN ROW_NUMBER() OVER (ORDER BY Id) % 2 = 1 THEN 'x' ELSE 'y' END AS A FROM D ORDER BY Id", "1,x 2,y 3,x 4,y 5,x")]
    [TestCase("SELECT Id, SUM(V) OVER (PARTITION BY K) - SUM(V) OVER (PARTITION BY V) AS A FROM D ORDER BY Id", "1,-3 2,-3 3,10 4,-10 5,-")]
    [TestCase("SELECT Id, ROW_NUMBER() OVER (ORDER BY Id DESC) BETWEEN 1 AND 2 AS A FROM D ORDER BY Id", "1,false 2,false 3,false 4,true 5,true")]
    [TestCase("SELECT ROW_NUMBER() OVER (ORDER BY Id) + 1 AS A FROM D WHERE Id = 3", "2")]
    [TestCase("SELECT COALESCE(LAG(V) OVER (ORDER BY Id), 9) AS A FROM D WHERE Id = 3", "9")]
    public void AWindowFunctionIsPartOfAnExpressionTest(string sql, string expected)
    {
        Assert.That(Rows(sql), Is.EqualTo(expected));
    }

    #endregion

    #region Type Tests

    [TestCase("SELECT NULLIF(V, 5) AS A FROM D UNION SELECT Id FROM D WHERE Id = 1 ORDER BY A", "- 1 2")]
    [TestCase("SELECT LAG(V) OVER (ORDER BY Id) AS A FROM D WHERE Id < 3 UNION ALL SELECT Id FROM D WHERE Id = 1", "- 5 1")]
    public void TheTypeIsThatOfTheValuesTest(string sql, string expected)
    {
        Assert.That(Rows(sql), Is.EqualTo(expected));
    }

    #endregion

    #region Tools

    private string Rows(string sql)
    {
        return string.Join(" ", m_engine.Query(sql)
            .Select(row => string.Join(",", row.Values.Select(value => value.IsNull ? "-" : value.AsString()))));
    }

    #endregion
}
