namespace OutWit.Database.Tests;

/// <summary>
/// The separator of <c>GROUP_CONCAT</c>, and its other name, <c>STRING_AGG</c>.
/// </summary>
/// <remarks>
/// In 15.1.0 and before the separator was passed over, and <c>STRING_AGG</c> answered NULL.
/// </remarks>
[TestFixture]
public sealed class WitSqlEngineGroupConcatTests : WitSqlEngineTestsBase
{
    #region Setup

    public override void Setup()
    {
        base.Setup();

        m_engine.Execute("CREATE TABLE C (Id INT PRIMARY KEY, K INT, S VARCHAR(5), P VARCHAR(5))");
        m_engine.Execute(
            "INSERT INTO C VALUES (1, 1, 'a', '/'), (2, 1, 'b', '-'), (3, 2, NULL, '+'), (4, 2, 'a', NULL), (5, 2, 'c', '*')");
    }

    #endregion

    #region Separator Tests

    [TestCase("GROUP_CONCAT(S)", "a,b,a,c")]
    [TestCase("GROUP_CONCAT(S, '; ')", "a; b; a; c")]
    [TestCase("GROUP_CONCAT(S, '')", "abac")]
    [TestCase("GROUP_CONCAT(S, NULL)", "abac")]
    [TestCase("GROUP_CONCAT(S, P)", "a-ba*c")]
    [TestCase("GROUP_CONCAT(DISTINCT S, '+')", "a+b+c")]
    [TestCase("GROUP_CONCAT(Id, '+')", "1+2+3+4+5")]
    [TestCase("STRING_AGG(S, '; ')", "a; b; a; c")]
    [TestCase("STRING_AGG(DISTINCT S, '+')", "a+b+c")]
    [TestCase("string_agg(S, '|')", "a|b|a|c")]
    [TestCase("'<' || GROUP_CONCAT(S, '-') || '>'", "<a-b-a-c>")]
    [TestCase("'<' || STRING_AGG(S, '-') || '>'", "<a-b-a-c>")]
    [TestCase("'<' || GROUP_CONCAT(DISTINCT S, P) || '>'", "<a-b*c>")]
    public void TheSeparatorStandsBetweenTheValuesTest(string aggregate, string expected)
    {
        Assert.That(Rows($"SELECT {aggregate} AS A FROM C"), Is.EqualTo(expected));
    }

    [TestCase("SELECT K, GROUP_CONCAT(S, '-') AS A FROM C GROUP BY K ORDER BY K", "1,a-b 2,a-c")]
    [TestCase("SELECT K, STRING_AGG(S, '-') AS A FROM C GROUP BY K ORDER BY K", "1,a-b 2,a-c")]
    [TestCase("SELECT K FROM C GROUP BY K HAVING GROUP_CONCAT(S, '-') = 'a-b'", "1")]
    [TestCase("SELECT K FROM C GROUP BY K HAVING STRING_AGG(S, '-') = 'a-c'", "2")]
    [TestCase("SELECT K FROM C GROUP BY K ORDER BY GROUP_CONCAT(S, '-') DESC", "2 1")]
    [TestCase("SELECT STRING_AGG(S, '-') AS A FROM C WHERE Id = 3", "-")]
    public void EachGroupHasItsOwnTest(string sql, string expected)
    {
        Assert.That(Rows(sql), Is.EqualTo(expected));
    }

    #endregion
}
