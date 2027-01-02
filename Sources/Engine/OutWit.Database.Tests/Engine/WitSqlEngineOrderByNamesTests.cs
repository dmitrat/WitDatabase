namespace OutWit.Database.Tests;

/// <summary>
/// What an <c>ORDER BY</c> may name: a column of the result, and what the query does not give back.
/// </summary>
/// <remarks>
/// In 15.1.0 and before a name given by <c>AS</c> was "not found" in a query without groups or windows,
/// and a bare name that two tables of a join have was always the first table's, whatever was selected.
/// </remarks>
[TestFixture]
public sealed class WitSqlEngineOrderByNamesTests : WitSqlEngineTestsBase
{
    #region Setup

    public override void Setup()
    {
        base.Setup();

        m_engine.Execute("CREATE TABLE O (Id INT, N INT, S VARCHAR(10))");
        m_engine.Execute("INSERT INTO O VALUES (1, 30, 'b'), (2, 20, 'A'), (3, 10, 'c')");
    }

    #endregion

    #region Output Name Tests

    [TestCase("SELECT N AS A FROM O ORDER BY A", "10 20 30")]
    [TestCase("SELECT N AS A FROM O ORDER BY a DESC", "30 20 10")]
    [TestCase("SELECT 0 - N AS A, Id FROM O ORDER BY A", "-30,1 -20,2 -10,3")]
    [TestCase("SELECT N AS A FROM O ORDER BY A LIMIT 2", "10 20")]
    [TestCase("SELECT DISTINCT N AS A FROM O ORDER BY A", "10 20 30")]
    [TestCase("SELECT S AS A FROM O ORDER BY A COLLATE NOCASE", "A b c")]
    [TestCase("SELECT Id, (SELECT COUNT(*) FROM O i WHERE i.N < o.N) AS C FROM O o ORDER BY C", "3,0 2,1 1,2")]
    [TestCase("SELECT A FROM (SELECT N AS A FROM O ORDER BY A LIMIT 1) AS q", "10")]
    [TestCase("SELECT Id, 5 AS A FROM O WHERE Id = 2 ORDER BY A", "2,5")]
    public void ANameGivenByTheQuerySortsTest(string sql, string expected)
    {
        Assert.That(Rows(sql), Is.EqualTo(expected));
    }

    [TestCase("SELECT N AS Id FROM O ORDER BY Id", "10 20 30")]
    [TestCase("SELECT N AS Id FROM O ORDER BY O.Id", "30 20 10")]
    [TestCase("SELECT N AS Id FROM O ORDER BY Id + 0", "30 20 10")]
    [TestCase("SELECT b.N FROM O a JOIN O b ON b.Id = 4 - a.Id ORDER BY N", "10 20 30")]
    [TestCase("SELECT b.N FROM O a JOIN O b ON b.Id = 4 - a.Id ORDER BY a.N", "30 20 10")]
    [TestCase("SELECT Id AS N, N AS M FROM O ORDER BY 2", "3,10 2,20 1,30")]
    public void ABareNameIsAColumnOfTheResultFirstTest(string sql, string expected)
    {
        Assert.That(Rows(sql), Is.EqualTo(expected));
    }

    [TestCase("SELECT Id FROM O ORDER BY Nope")]
    [TestCase("SELECT Id FROM O WHERE N = 30 ORDER BY Nope")]
    public void AnUnknownNameIsRefusedForOneRowTooTest(string sql)
    {
        Assert.That(() => Rows(sql), Throws.InvalidOperationException.With.Message.EqualTo("ORDER BY: Column 'Nope' not found"));
    }

    #endregion

    #region Not Selected Tests

    [TestCase("SELECT N, ROW_NUMBER() OVER (ORDER BY N) AS R FROM O ORDER BY Id", "30,3 20,2 10,1")]
    [TestCase("SELECT ROW_NUMBER() OVER (ORDER BY N) AS R FROM O ORDER BY S COLLATE NOCASE DESC, R", "1 3 2")]
    [TestCase("SELECT a.N, ROW_NUMBER() OVER (ORDER BY a.Id) AS R FROM O a JOIN O b ON b.Id = 4 - a.Id ORDER BY b.N", "30,1 20,2 10,3")]
    [TestCase("SELECT Id, COUNT(*) OVER () AS C FROM O ORDER BY ROW_NUMBER() OVER (ORDER BY N)", "3,3 2,3 1,3")]
    [TestCase("SELECT Id, ROW_NUMBER() OVER (ORDER BY N) AS R FROM O ORDER BY 2", "3,1 2,2 1,3")]
    public void AQueryWithWindowsIsSortedByWhatItDoesNotGiveBackTest(string sql, string expected)
    {
        Assert.That(Rows(sql), Is.EqualTo(expected));
    }

    [Test]
    public void APositionCountsTheResultAloneTest()
    {
        Assert.That(() => Rows("SELECT N, ROW_NUMBER() OVER (ORDER BY N) AS R FROM O ORDER BY Id, 3"),
            Throws.InvalidOperationException.With.Message.Contains("position 3"));
    }

    [TestCase("SELECT S FROM O GROUP BY S ORDER BY SUM(N)", "c A b")]
    [TestCase("SELECT S FROM O GROUP BY S ORDER BY COALESCE(MAX(N), 0) DESC", "b A c")]
    [TestCase("SELECT S, SUM(N) AS T FROM O GROUP BY S ORDER BY SUM(N) + 1", "c,10 A,20 b,30")]
    [TestCase("SELECT COUNT(*) AS C FROM O ORDER BY SUM(N)", "3")]
    [TestCase("SELECT S FROM O GROUP BY S HAVING SUM(N) > 10 ORDER BY SUM(N)", "A b")]
    public void AGroupedQueryIsSortedByAnAggregateItDoesNotGiveBackTest(string sql, string expected)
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
