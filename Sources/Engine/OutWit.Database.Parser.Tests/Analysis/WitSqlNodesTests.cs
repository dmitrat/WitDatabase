using OutWit.Database.Parser.Analysis;
using OutWit.Database.Parser.Statements;

namespace OutWit.Database.Parser.Tests.Analysis;

/// <summary>
/// Where a walk over a parsed query stops: a query inside of it is a query of its own.
/// </summary>
[TestFixture]
public class WitSqlNodesTests
{
    #region Nested Statements Tests

    [TestCase("SELECT Id FROM T WHERE Id > 1", 0)]
    [TestCase("SELECT (SELECT 1), Id FROM T WHERE Id IN (SELECT 2) ORDER BY (SELECT 3)", 3)]
    [TestCase("SELECT Id FROM T WHERE NOT (1 = 1 AND EXISTS (SELECT 1))", 1)]
    [TestCase("SELECT d.Id FROM (SELECT Id FROM T) AS d", 1)]
    [TestCase("WITH q AS (SELECT 1) SELECT * FROM q UNION SELECT 2", 2)]
    public void TheNearestQueriesAreFoundTest(string sql, int expected)
    {
        Assert.That(WitSqlNodes.NestedStatements(Parse(sql)).Count(), Is.EqualTo(expected));
    }

    [Test]
    public void AQueryInsideANestedOneIsFoundFromThatOneTest()
    {
        var outer = Parse("SELECT Id FROM T WHERE Id IN (SELECT Id FROM U WHERE EXISTS (SELECT 1 FROM V))");

        var nested = WitSqlNodes.NestedStatements(outer).Single();

        Assert.That(WitSqlNodes.NestedStatements(nested).Count(), Is.EqualTo(1));
    }

    [Test]
    public void NothingHoldsNoQueriesTest()
    {
        Assert.That(WitSqlNodes.NestedStatements(null), Is.Empty);
    }

    #endregion

    #region Tools

    private static WitSqlStatement Parse(string sql) => WitSql.Parse(sql).Single();

    #endregion
}
