namespace OutWit.Database.Tests.Engine;

/// <summary>
/// The functions that write JSON follow the same paths as those that read it.
/// </summary>
[TestFixture]
public sealed class WitSqlEngineJsonPathTests : WitSqlEngineTestsBase
{
    #region Reading

    [TestCase("""{"tags":["a","b"]}""", "$.tags[1]", "b")]
    [TestCase("[[1,2],[3]]", "$[0][1]", "2")]
    [TestCase("""{"a":[{"b":5}]}""", "$.a[0].b", "5")]
    [TestCase("""{"a.b":1}""", "$.\"a.b\"", "1")]
    [TestCase("""{"a.b":1}""", "$[\"a.b\"]", "1")]
    [TestCase("""{"a":1,"A":2}""", "$.A", "2")]
    [TestCase("[1,2,3]", "$[9]", "NULL")]
    [TestCase("[1,2,3]", "$[x]", "NULL")]
    [TestCase("""{"a":1}""", "$.a[0]", "NULL")]
    public void AValueIsReadAtItsPathTest(string json, string path, string expected)
    {
        Assert.That(Ask($"JSON_VALUE('{json}', '{path}')"), Is.EqualTo(expected));
    }

    #endregion

    #region Writing

    [TestCase("""{"tags":["a","b"]}""", "$.tags[0]", """{"tags":["z","b"]}""")]
    [TestCase("""{"tags":["a"]}""", "$.tags[1]", """{"tags":["a","z"]}""")]
    [TestCase("""{"tags":["a"]}""", "$.tags[5]", """{"tags":["a"]}""")]
    [TestCase("""{"a":1}""", "$.b.c", """{"a":1,"b":{"c":"z"}}""")]
    [TestCase("""{"a":1}""", "$.b[0].c", """{"a":1,"b":[{"c":"z"}]}""")]
    [TestCase("""{"a":1}""", "$.b[1]", """{"a":1}""")]
    [TestCase("""{"a":1}""", "$.a.b", """{"a":1}""")]
    [TestCase("""{"a":1,"A":2}""", "$.A", """{"a":1,"A":"z"}""")]
    [TestCase("""{"a":1.10}""", "$.b", """{"a":1.10,"b":"z"}""")]
    [TestCase("""{"a":1}""", "$.a[", """{"a":1}""")]
    public void AValueIsSetAtItsPathTest(string json, string path, string expected)
    {
        Assert.That(Ask($"JSON_SET('{json}', '{path}', 'z')"), Is.EqualTo(expected));
    }

    [TestCase("""{"tags":["a"]}""", "$.tags[0]", """{"tags":["a"]}""")]
    [TestCase("""{"tags":["a"]}""", "$.tags[1]", """{"tags":["a","z"]}""")]
    [TestCase("""{"a":{}}""", "$.a.b.c", """{"a":{"b":{"c":"z"}}}""")]
    public void AnInsertOnlyAddsTest(string json, string path, string expected)
    {
        Assert.That(Ask($"JSON_INSERT('{json}', '{path}', 'z')"), Is.EqualTo(expected));
    }

    [TestCase("""{"tags":["a"]}""", "$.tags[0]", """{"tags":["z"]}""")]
    [TestCase("""{"tags":["a"]}""", "$.tags[1]", """{"tags":["a"]}""")]
    [TestCase("""{"a":{}}""", "$.a.b.c", """{"a":{}}""")]
    public void AReplaceOnlyReplacesTest(string json, string path, string expected)
    {
        Assert.That(Ask($"JSON_REPLACE('{json}', '{path}', 'z')"), Is.EqualTo(expected));
    }

    [TestCase("""{"tags":["a","b","c"]}""", "$.tags[1]", """{"tags":["a","c"]}""")]
    [TestCase("""{"tags":[{"x":1,"y":2}]}""", "$.tags[0].x", """{"tags":[{"y":2}]}""")]
    [TestCase("[[1,2],[3]]", "$[0][0]", "[[2],[3]]")]
    [TestCase("""{"a.b":1,"c":2}""", "$.\"a.b\"", """{"c":2}""")]
    [TestCase("""{"a":1}""", "$.a[0]", """{"a":1}""")]
    public void AValueIsRemovedAtItsPathTest(string json, string path, string expected)
    {
        Assert.That(Ask($"JSON_REMOVE('{json}', '{path}')"), Is.EqualTo(expected));
    }

    #endregion

    #region Tools

    private string Ask(string expression)
    {
        var value = m_engine.Query($"SELECT {expression} AS V").Single()["V"];
        return value.IsNull ? "NULL" : value.AsString();
    }

    #endregion
}
