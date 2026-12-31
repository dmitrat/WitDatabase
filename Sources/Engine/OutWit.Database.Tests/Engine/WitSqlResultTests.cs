namespace OutWit.Database.Tests;

/// <summary>
/// What a result says of the statement it came from.
/// </summary>
[TestFixture]
public sealed class WitSqlResultTests : WitSqlEngineTestsBase
{
    #region Setup

    [SetUp]
    public override void Setup()
    {
        base.Setup();
        m_engine.Execute("CREATE TABLE Test (Id INT PRIMARY KEY, Name VARCHAR(100))").Dispose();
        m_engine.Execute("INSERT INTO Test VALUES (1, 'First')").Dispose();
    }

    #endregion

    #region IsQuery Tests

    [TestCase("SELECT * FROM Test", true)]
    [TestCase("SELECT * FROM Test WHERE Id = 1", true)]
    [TestCase("SELECT * FROM Test WHERE Id = 100", true)]
    [TestCase("SELECT COUNT(*) FROM Test", true)]
    [TestCase("SELECT 1 WHERE 1 = 0", true)]
    [TestCase("WITH Names AS (SELECT Name FROM Test) SELECT * FROM Names", true)]
    [TestCase("EXPLAIN SELECT * FROM Test", true)]
    [TestCase("INSERT INTO Test VALUES (2, 'Second')", false)]
    [TestCase("INSERT INTO Test VALUES (2, 'Second') RETURNING Id", false)]
    [TestCase("UPDATE Test SET Name = 'Same' WHERE Name = 'Nobody' RETURNING Id", false)]
    [TestCase("DELETE FROM Test WHERE Id = 100", false)]
    [TestCase("CREATE TABLE Other (Id INT PRIMARY KEY)", false)]
    public void IsQueryTellsReadingFromChangingTest(string sql, bool expected)
    {
        using var result = m_engine.Execute(sql);

        Assert.That(result.IsQuery, Is.EqualTo(expected));
    }

    #endregion
}
