namespace OutWit.Database.Tests;

/// <summary>
/// The engine's methods beside SQL do what their documentation says.
/// </summary>
[TestFixture]
public sealed class WitSqlEngineDirectCallsTests : WitSqlEngineTestsBase
{
    #region Setup

    public override void Setup()
    {
        base.Setup();

        m_engine.Execute("CREATE TABLE T (Id INT PRIMARY KEY, Name VARCHAR(50), Email VARCHAR(50))");
        m_engine.Execute("INSERT INTO T VALUES (1, 'Alice', 'a'), (2, 'Bob', 'b')");
    }

    #endregion

    #region Tests

    [Test]
    public void DeletingARowThatIsNotThereLeavesTheCountTest()
    {
        m_engine.DeleteRow("T", 999);

        Assert.That(m_engine.ExecuteScalar("SELECT COUNT(*) FROM T").AsInt64(), Is.EqualTo(2));
    }

    [TestCase("set0")]
    [TestCase("@set0")]
    [TestCase("SET_0")]
    public void AParameterOfTheConditionDoesNotReachTheNewValuesTest(string name)
    {
        var changed = m_engine.BulkUpdate("T",
            new Dictionary<string, object?> { ["Email"] = "new" },
            $"Name = @{name.TrimStart('@')}",
            new Dictionary<string, object?> { [name] = "Alice" });

        Assert.That(changed, Is.EqualTo(1));
        Assert.That(m_engine.ExecuteScalar("SELECT Email FROM T WHERE Name = 'Alice'").AsString(), Is.EqualTo("new"));
        Assert.That(m_engine.ExecuteScalar("SELECT Email FROM T WHERE Name = 'Bob'").AsString(), Is.EqualTo("b"));
    }

    [Test]
    public void TheParametersOfOneExecutionDoNotReachTheNextTest()
    {
        using var statement = m_engine.Prepare("UPDATE T SET Email = @mail WHERE Id = 1");

        using (statement.Execute(new Dictionary<string, object?> { ["mail"] = "first" })) { }
        Assert.That(m_engine.ExecuteScalar("SELECT Email FROM T WHERE Id = 1").AsString(), Is.EqualTo("first"));

        Assert.Throws<KeyNotFoundException>(() => statement.Execute());
    }

    #endregion
}
