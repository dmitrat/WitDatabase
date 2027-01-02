namespace OutWit.Database.Tests;

/// <summary>
/// What is said about an unknown value: nothing, unless the answer does not depend on it.
/// </summary>
[TestFixture]
public sealed class WitSqlEngineUnknownValueTests : WitSqlEngineTestsBase
{
    #region Setup

    public override void Setup()
    {
        base.Setup();

        m_engine.Execute("CREATE TABLE L (Id INT, V INT)");
        m_engine.Execute("INSERT INTO L VALUES (1, NULL), (2, 5), (3, 3)");
    }

    #endregion

    #region Subquery Tests

    [TestCase("V NOT IN (SELECT Id FROM L WHERE Id > 100)", "1 2 3")]
    [TestCase("V IN (SELECT Id FROM L WHERE Id > 100)", "")]
    [TestCase("NOT (V IN (SELECT Id FROM L WHERE Id > 100))", "1 2 3")]
    [TestCase("V NOT IN (SELECT Id FROM L)", "2")]
    [TestCase("V IN (SELECT V FROM L)", "2 3")]
    [TestCase("V NOT IN (SELECT V FROM L WHERE V IS NULL)", "")]
    [TestCase("V NOT IN (SELECT i.Id FROM L i WHERE i.Id > L.Id + 1)", "2 3")]
    [TestCase("V > ALL (SELECT Id FROM L WHERE Id > 100)", "1 2 3")]
    [TestCase("V > ALL (SELECT Id FROM L)", "2")]
    [TestCase("V <> ALL (SELECT V FROM L WHERE V = 5)", "3")]
    [TestCase("NOT (V = ANY (SELECT Id FROM L WHERE Id > 100))", "1 2 3")]
    [TestCase("V = ANY (SELECT Id FROM L)", "3")]
    public void AnUnknownValueIsInNoEmptyListTest(string condition, string expected)
    {
        Assert.That(Rows($"SELECT Id FROM L WHERE {condition} ORDER BY Id"), Is.EqualTo(expected));
    }

    #endregion

    #region Expression Tests

    [TestCase("5 BETWEEN NULL AND 1", "false")]
    [TestCase("5 BETWEEN 7 AND NULL", "false")]
    [TestCase("5 BETWEEN 1 AND NULL", "-")]
    [TestCase("5 BETWEEN NULL AND 7", "-")]
    [TestCase("5 BETWEEN NULL AND NULL", "-")]
    [TestCase("NULL BETWEEN 1 AND 7", "-")]
    [TestCase("5 NOT BETWEEN NULL AND 1", "true")]
    [TestCase("5 NOT BETWEEN 7 AND NULL", "true")]
    [TestCase("5 NOT BETWEEN 1 AND NULL", "-")]
    [TestCase("5 BETWEEN 5 AND 5", "true")]
    [TestCase("5 BETWEEN 6 AND 4", "false")]
    [TestCase("5 NOT BETWEEN 5 AND 7", "false")]
    public void ABoundThatIsKnownMayBeEnoughTest(string expression, string expected)
    {
        Assert.That(Rows($"SELECT {expression} AS B"), Is.EqualTo(expected));
    }

    [TestCase("CASE NULL WHEN NULL THEN 1 ELSE 2 END", "2")]
    [TestCase("CASE 1 WHEN NULL THEN 1 ELSE 2 END", "2")]
    [TestCase("CASE 1 WHEN NULL THEN 1 WHEN 1 THEN 3 ELSE 2 END", "3")]
    [TestCase("CASE WHEN NULL IS NULL THEN 1 ELSE 2 END", "1")]
    public void NullIsEqualToNothingInCaseTest(string expression, string expected)
    {
        Assert.That(Rows($"SELECT {expression} AS B"), Is.EqualTo(expected));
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
