namespace OutWit.Database.Tests;

/// <summary>
/// The JSON functions that change a document: a NULL as the value, several paths at once, and JSON put
/// into JSON.
/// </summary>
/// <remarks>
/// In 15.1.0 and before <c>JSON_SET(Doc, '$.a', NULL)</c> was NULL itself, so an <c>UPDATE</c> of one
/// property lost the whole document.
/// </remarks>
[TestFixture]
public sealed class WitSqlEngineJsonChangeTests : WitSqlEngineTestsBase
{
    #region Null Tests

    [Test]
    public void SettingAPropertyToNullKeepsTheDocumentTest()
    {
        m_engine.Execute("CREATE TABLE J (Id INT PRIMARY KEY, Doc JSON)");
        m_engine.Execute("INSERT INTO J VALUES (1, '{\"a\":1,\"b\":{\"c\":2}}')");

        m_engine.Execute("UPDATE J SET Doc = JSON_SET(Doc, '$.a', NULL)");

        Assert.That(Rows("SELECT Doc FROM J"), Is.EqualTo("{\"a\":null,\"b\":{\"c\":2}}"));
    }

    [TestCase("JSON_SET('{\"a\":1}', '$.b', NULL)", "{\"a\":1,\"b\":null}")]
    [TestCase("JSON_INSERT('{\"a\":1}', '$.b', NULL)", "{\"a\":1,\"b\":null}")]
    [TestCase("JSON_INSERT('{\"a\":1}', '$.a', NULL)", "{\"a\":1}")]
    [TestCase("JSON_REPLACE('{\"a\":1}', '$.a', NULL)", "{\"a\":null}")]
    [TestCase("JSON_REPLACE('{\"a\":1}', '$.b', NULL)", "{\"a\":1}")]
    [TestCase("JSON_SET(NULL, '$.b', 1)", "-")]
    [TestCase("JSON_SET('{\"a\":1}', NULL, 1)", "-")]
    [TestCase("JSON_REMOVE('{\"a\":1}', NULL)", "-")]
    [TestCase("JSON_REMOVE(NULL, '$.a')", "-")]
    public void ANullIsAValueAndNoDocumentAndNoPathTest(string call, string expected)
    {
        Assert.That(Rows($"SELECT CAST({call} AS TEXT) AS A"), Is.EqualTo(expected));
    }

    [Test]
    public void ANameThatIsNullIsRefusedTest()
    {
        Assert.That(() => m_engine.Query("SELECT JSON_OBJECT(NULL, 1)"),
            Throws.InvalidOperationException.With.Message.EqualTo("JSON_OBJECT: the name of a property is NULL."));
    }

    #endregion

    #region Path Tests

    [TestCase("JSON_SET('{\"a\":1}', '$.a', 2, '$.b', 3)", "{\"a\":2,\"b\":3}")]
    [TestCase("JSON_SET('{}', '$.a', 1, '$.a', 2)", "{\"a\":2}")]
    [TestCase("JSON_INSERT('{}', '$.a', 1, '$.a', 2)", "{\"a\":1}")]
    [TestCase("JSON_REPLACE('{\"a\":1}', '$.b', 2, '$.a', 3)", "{\"a\":3}")]
    [TestCase("JSON_REMOVE('{\"a\":1,\"b\":2,\"c\":3}', '$.a', '$.c')", "{\"b\":2}")]
    [TestCase("JSON_REMOVE('[1,2,3]', '$[0]', '$[0]')", "[3]")]
    [TestCase("JSON_SET('{\"a\":1}', '', 5)", "{\"a\":1}")]
    [TestCase("JSON_REMOVE('{\"a\":1}', '')", "{\"a\":1}")]
    [TestCase("JSON_SET('{\"a\":1}', '$', 5)", "5")]
    public void EachPathIsChangedAfterTheOtherTest(string call, string expected)
    {
        Assert.That(Rows($"SELECT CAST({call} AS TEXT) AS A"), Is.EqualTo(expected));
    }

    #endregion

    #region Parts Tests

    [TestCase("JSON_ARRAY(JSON_QUERY('{\"s\":{\"w\":1}}', '$.s'), 2)", "[{\"w\":1},2]")]
    [TestCase("JSON_OBJECT('a', JSON_QUERY('{\"s\":[1,2]}', '$.s'))", "{\"a\":[1,2]}")]
    [TestCase("JSON_SET('{}', '$.a', JSON_QUERY('{\"s\":[1,2]}', '$.s'))", "{\"a\":[1,2]}")]
    [TestCase("JSON_ARRAY(JSON_EXTRACT('{\"s\":[1,2]}', '$.s'))", "[[1,2]]")]
    [TestCase("JSON_ARRAY('[1,2]')", "[\"[1,2]\"]")]
    public void WhatJsonQueryAnswersStaysJsonTest(string call, string expected)
    {
        Assert.That(Rows($"SELECT CAST({call} AS TEXT) AS A"), Is.EqualTo(expected));
    }

    #endregion
}
