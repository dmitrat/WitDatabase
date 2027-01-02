namespace OutWit.Database.Tests;

/// <summary>
/// A star stands for the columns of its tables: each once, in the order written, with its own value.
/// </summary>
/// <remarks>
/// In 15.1.0 and before <c>SELECT *</c> over a join answered with values of other columns, and with the
/// internal row number among them: the first row here came as 1, 2, 20, 20. <c>a.*</c> beside another item
/// gave nothing at all, and so did a star beside a window function.
/// </remarks>
[TestFixture]
public sealed class WitSqlEngineStarTests : WitSqlEngineTestsBase
{
    #region Constants

    private const string JOIN = "S a JOIN S2 b ON a.Id = b.X";

    #endregion

    #region Setup

    public override void Setup()
    {
        base.Setup();

        foreach (var statement in new[]
                 {
                     "CREATE TABLE S (Id INT, A INT)",
                     "CREATE TABLE S2 (X INT, Y INT)",
                     "CREATE TABLE Big (Id INT PRIMARY KEY, Z INT)",
                     "INSERT INTO S VALUES (2, 20), (3, 30)",
                     "INSERT INTO S2 VALUES (2, 7)"
                 })
        {
            m_engine.Execute(statement);
        }

        m_engine.Execute("INSERT INTO Big VALUES " + string.Join(", ", Enumerable.Range(1, 300).Select(i => $"({i}, {i * 2})")));
    }

    #endregion

    #region Join Tests

    [TestCase($"SELECT * FROM {JOIN}", "2,20,2,7")]
    [TestCase("SELECT * FROM S JOIN S2 ON S.Id = S2.X", "2,20,2,7")]
    [TestCase("SELECT * FROM S a LEFT JOIN S2 b ON a.Id = b.X", "2,20,2,7 3,30,-,-")]
    [TestCase("SELECT * FROM S2 b RIGHT JOIN S a ON a.Id = b.X ORDER BY a.Id", "2,7,2,20 -,-,3,30")]
    [TestCase("SELECT * FROM S2 b FULL OUTER JOIN S a ON a.Id = b.X ORDER BY a.Id", "2,7,2,20 -,-,3,30")]
    [TestCase("SELECT * FROM S a CROSS JOIN S2 b", "2,20,2,7 3,30,2,7")]
    [TestCase("SELECT * FROM S a, S2 b WHERE a.Id = b.X", "2,20,2,7")]
    [TestCase("SELECT * FROM S a JOIN S b ON a.Id = b.Id AND a.Id = 3", "3,30,3,30")]
    [TestCase("SELECT * FROM S a JOIN S b ON a.Id < b.Id", "2,20,3,30")]
    [TestCase("SELECT * FROM S a JOIN S2 b ON a.Id = b.X JOIN S c ON c.Id > a.Id", "2,20,2,7,3,30")]
    [TestCase("SELECT * FROM Big JOIN S ON S.Id = Big.Id ORDER BY S.Id", "2,4,2,20 3,6,3,30")]
    [TestCase("SELECT * FROM Big JOIN S ON S.Id > Big.Id AND Big.Id > 1", "2,4,3,30")]
    [TestCase("SELECT * FROM S JOIN Big ON S.Id > Big.Id AND Big.Id > 1", "3,30,2,4")]
    public void AStarOverAJoinGivesTheColumnsOfBothTest(string sql, string expected)
    {
        Assert.That(Rows(sql), Is.EqualTo(expected));
    }

    [TestCase("SELECT * FROM Big, S, S2 WHERE Big.Id = S.Id AND S.Id = S2.X", "2,4,2,20,2,7")]
    [TestCase("SELECT * FROM S, Big, S2 WHERE Big.Id = S.Id AND S.Id = S2.X", "2,20,2,4,2,7")]
    [TestCase("SELECT * FROM Big, S2 WHERE Big.Id = S2.X", "2,4,2,7")]
    [TestCase("SELECT *, 1 AS K FROM Big, S, S2 WHERE Big.Id = S.Id AND S.Id = S2.X", "2,4,2,20,2,7,1")]
    public void TheColumnsStandInTheOrderTheTablesAreWrittenTest(string sql, string expected)
    {
        Assert.That(Rows(sql), Is.EqualTo(expected));
    }

    [TestCase("SELECT a.Id, c.Id FROM S a CROSS JOIN S2 b JOIN S c ON c.Id = a.Id", "2,2 3,3")]
    [TestCase("SELECT a.Id, c.Y FROM S a CROSS JOIN S2 b LEFT JOIN S2 c ON c.X = a.Id ORDER BY 1", "2,7 3,-")]
    [TestCase("SELECT * FROM S a CROSS JOIN S2 b JOIN S c ON c.Id > a.Id", "2,20,2,7,3,30")]
    [TestCase("SELECT a.Id, b.X FROM S a CROSS JOIN S2 b ON a.Id = b.X", "2,2")]
    [TestCase("SELECT a.Id, q.Z FROM S a CROSS JOIN S2 b CROSS APPLY (SELECT a.A AS Z) AS q ORDER BY 1", "2,20 3,30")]
    [TestCase("SELECT a.Id, b.X, c.Id FROM S a LEFT JOIN S2 b JOIN S c ON c.Id = b.X ON b.X = a.Id ORDER BY 1", "2,2,2 3,-,-")]
    public void AJoinWithoutAConditionEndsWhereTheNextBeginsTest(string sql, string expected)
    {
        Assert.That(Rows(sql), Is.EqualTo(expected));
    }

    [Test]
    public void TheNamesAreThoseOfTheColumnsTest()
    {
        var row = m_engine.Query($"SELECT * FROM {JOIN}")[0];

        Assert.That(row.ColumnNames, Is.EqualTo(new[] { "Id", "A", "X", "Y" }));
    }

    #endregion

    #region Qualified Tests

    [TestCase($"SELECT b.* FROM {JOIN}", "2,7")]
    [TestCase($"SELECT a.* FROM {JOIN}", "2,20")]
    [TestCase($"SELECT b.*, a.* FROM {JOIN}", "2,7,2,20")]
    [TestCase($"SELECT a.*, b.Y FROM {JOIN}", "2,20,7")]
    [TestCase($"SELECT b.Y, a.* FROM {JOIN}", "7,2,20")]
    [TestCase($"SELECT *, 1 AS K FROM {JOIN}", "2,20,2,7,1")]
    [TestCase("SELECT *, 1 AS K FROM S a JOIN S b ON a.Id < b.Id", "2,20,3,30,1")]
    [TestCase("SELECT b.*, 1 AS K FROM S a JOIN S b ON a.Id < b.Id", "3,30,1")]
    [TestCase("SELECT b.* FROM S a JOIN S b ON a.Id < b.Id", "3,30")]
    [TestCase("SELECT S.* FROM S ORDER BY 2 DESC", "3,30 2,20")]
    [TestCase("SELECT * FROM S a JOIN S b ON a.Id <> b.Id ORDER BY 3", "3,30,2,20 2,20,3,30")]
    [TestCase("SELECT *, ROW_NUMBER() OVER (ORDER BY A DESC) AS R FROM S ORDER BY R", "3,30,1 2,20,2")]
    [TestCase("SELECT S.*, SUM(A) OVER () AS R FROM S ORDER BY Id", "2,20,50 3,30,50")]
    [TestCase("SELECT b.*, ROW_NUMBER() OVER (ORDER BY b.Id) AS R FROM S a JOIN S b ON a.Id <> b.Id ORDER BY R", "2,20,1 3,30,2")]
    public void AQualifiedStarGivesTheColumnsOfItsTableTest(string sql, string expected)
    {
        Assert.That(Rows(sql), Is.EqualTo(expected));
    }

    [TestCase("SELECT Nope.* FROM S")]
    [TestCase("SELECT S.* FROM S AS a")]
    [TestCase($"SELECT S.*, 1 FROM {JOIN}")]
    public void AStarOfNoTableIsRefusedTest(string sql)
    {
        Assert.That(() => m_engine.Query(sql), Throws.InvalidOperationException.With.Message.Contains("not found in FROM"));
    }

    #endregion

    #region Nested Tests

    [TestCase($"SELECT * FROM (SELECT * FROM {JOIN}) AS q", "2,20,2,7")]
    [TestCase($"SELECT q.Y, q.A FROM (SELECT * FROM {JOIN}) AS q", "7,20")]
    [TestCase($"SELECT * FROM (SELECT b.* FROM {JOIN}) AS q", "2,7")]
    [TestCase("SELECT * FROM (SELECT * FROM S) AS q JOIN S2 b ON q.Id = b.X", "2,20,2,7")]
    [TestCase("SELECT q.* FROM (SELECT * FROM S) AS q JOIN S2 b ON q.Id = b.X", "2,20")]
    [TestCase($"WITH w AS (SELECT * FROM {JOIN}) SELECT * FROM w", "2,20,2,7")]
    [TestCase($"WITH w AS (SELECT * FROM {JOIN}) SELECT w.* FROM w", "2,20,2,7")]
    [TestCase($"SELECT * FROM {JOIN} UNION SELECT * FROM {JOIN}", "2,20,2,7")]
    [TestCase($"SELECT DISTINCT * FROM {JOIN}", "2,20,2,7")]
    [TestCase($"SELECT * FROM {JOIN} LIMIT 1", "2,20,2,7")]
    [TestCase($"SELECT * FROM {JOIN} ORDER BY b.Y", "2,20,2,7")]
    [TestCase("SELECT * FROM S2 b CROSS APPLY (SELECT A FROM S WHERE S.Id = b.X) AS q", "2,7,20")]
    [TestCase("SELECT b.*, q.A FROM S2 b CROSS APPLY (SELECT A FROM S WHERE S.Id = b.X) AS q", "2,7,20")]
    [TestCase("SELECT * FROM S a CROSS APPLY (SELECT Y FROM S2 WHERE S2.X = a.Id) AS q", "2,20,7")]
    [TestCase("SELECT * FROM S a OUTER APPLY (SELECT Y FROM S2 WHERE S2.X = a.Id) AS q", "2,20,7 3,30,-")]
    [TestCase("SELECT * FROM (SELECT a.Id, b.Id FROM S a JOIN S b ON a.Id < b.Id) AS q JOIN S2 c ON c.X = 2", "2,3,2,7")]
    public void AStarInsideAnotherQueryGivesTheSameTest(string sql, string expected)
    {
        Assert.That(Rows(sql), Is.EqualTo(expected));
    }

    [Test]
    public void WhatAStarIsStoredFromIsRightTest()
    {
        m_engine.Execute("CREATE TABLE Wide (P INT, Q INT, R INT, T INT)");
        m_engine.Execute($"INSERT INTO Wide SELECT * FROM {JOIN}");
        m_engine.Execute($"CREATE VIEW V AS SELECT * FROM {JOIN}");

        Assert.Multiple(() =>
        {
            Assert.That(Rows("SELECT * FROM Wide"), Is.EqualTo("2,20,2,7"));
            Assert.That(Rows("SELECT * FROM V"), Is.EqualTo("2,20,2,7"));
            Assert.That(Rows("SELECT Y, A FROM V"), Is.EqualTo("7,20"));
        });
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
