namespace OutWit.Database.Tests;

/// <summary>
/// <c>HAVING</c> in a query without a <c>GROUP BY</c>: the whole table is one group.
/// </summary>
/// <remarks>
/// In 15.1.0 and before it was passed over unless the select list had an aggregate:
/// <c>SELECT 'many' FROM T HAVING COUNT(*) > 100</c> answered a row for every row of the table.
/// </remarks>
[TestFixture]
public sealed class WitSqlEngineHavingTests : WitSqlEngineTestsBase
{
    #region Setup

    public override void Setup()
    {
        base.Setup();

        m_engine.Execute("CREATE TABLE H (Id BIGINT PRIMARY KEY, K INT, V INT)");
        m_engine.Execute("INSERT INTO H VALUES (1, 1, 10), (2, 1, 20), (3, 2, 30)");
    }

    #endregion

    #region One Group Tests

    [TestCase("SELECT 'many' AS A FROM H HAVING COUNT(*) > 2", "many")]
    [TestCase("SELECT 'many' AS A FROM H HAVING COUNT(*) > 3", "")]
    [TestCase("SELECT 'many' AS A FROM H WHERE K = 1 HAVING MAX(V) = 20", "many")]
    [TestCase("SELECT 'many' AS A FROM H WHERE Id = 1 HAVING COUNT(*) > 1", "")]
    [TestCase("SELECT 'many' AS A FROM H WHERE Id IN (1, 2) HAVING COUNT(*) = 2", "many")]
    [TestCase("SELECT 'none' AS A FROM H WHERE Id > 100 HAVING COUNT(*) = 0", "none")]
    [TestCase("SELECT SUM(V) AS A FROM H HAVING SUM(V) > 100", "")]
    [TestCase("SELECT K FROM H GROUP BY K HAVING 1 = 0", "")]
    [TestCase("SELECT Id FROM H WHERE EXISTS (SELECT 1 FROM H HAVING COUNT(*) > 3)", "")]
    [TestCase("SELECT Id FROM H AS o WHERE EXISTS (SELECT 1 FROM H AS i WHERE i.K = o.K HAVING COUNT(*) > 1) ORDER BY Id", "1 2")]
    [TestCase("SELECT 1 AS A FROM H HAVING COUNT(*) > 3 UNION ALL SELECT 2", "2")]
    public void TheWholeTableIsOneGroupTest(string sql, string expected)
    {
        Assert.That(Rows(sql), Is.EqualTo(expected));
    }

    [TestCase("SELECT Id FROM H HAVING Id > 1")]
    [TestCase("SELECT Id FROM H WHERE Id = 1 HAVING 1 = 0")]
    [TestCase("SELECT Id FROM H WHERE Id IN (1, 2) HAVING COUNT(*) > 1")]
    [TestCase("SELECT 1 FROM H HAVING V > 1")]
    public void AColumnOfARowIsRefusedTest(string sql)
    {
        Assert.That(() => m_engine.Query(sql),
            Throws.InvalidOperationException.With.Message.Contains("must appear in the GROUP BY clause")
                .And.Message.Contains("rows are chosen by WHERE"));
    }

    #endregion
}
