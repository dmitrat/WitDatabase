namespace OutWit.Database.Tests;

/// <summary>
/// How many arguments a function takes, and what the second and third of them do.
/// </summary>
/// <remarks>
/// In 15.1.0 and before an argument too many was passed over without a word, and one too few answered
/// "Index was outside the bounds of the array".
/// </remarks>
[TestFixture]
public sealed class WitSqlEngineFunctionArgumentTests : WitSqlEngineTestsBase
{
    #region Setup

    public override void Setup()
    {
        base.Setup();

        m_engine.Execute("CREATE TABLE F (Id INT PRIMARY KEY, V INT, S VARCHAR(10))");
        m_engine.Execute("INSERT INTO F VALUES (1, 30, 'a'), (2, 1, 'b'), (3, NULL, 'c')");
    }

    #endregion

    #region Counts Tests

    [TestCase("MIN(Id, V)", "Function MIN takes 1 argument but was given 2. The least of several values of one row is LEAST.")]
    [TestCase("MAX(Id, V)", "Function MAX takes 1 argument but was given 2. The greatest of several values of one row is GREATEST.")]
    [TestCase("MIN()", "Function MIN takes 1 argument but was given 0.")]
    [TestCase("SUM(Id, V)", "Function SUM takes 1 argument but was given 2.")]
    [TestCase("COUNT()", "Function COUNT takes 1 argument but was given 0.")]
    [TestCase("COUNT(DISTINCT Id, V)", "Function COUNT takes 1 argument but was given 2.")]
    [TestCase("SUM(*)", "Function SUM does not take a *. Only COUNT does.")]
    [TestCase("MIN(Id, V) OVER ()", "Function MIN takes 1 argument but was given 2. The least of several values of one row is LEAST.")]
    [TestCase("ROW_NUMBER(Id) OVER (ORDER BY Id)", "Function ROW_NUMBER takes 0 arguments but was given 1.")]
    [TestCase("LAG() OVER (ORDER BY Id)", "Function LAG takes 1 to 3 arguments but was given 0.")]
    [TestCase("UPPER(S, S)", "Function UPPER takes 1 argument but was given 2.")]
    [TestCase("SUBSTR(S)", "Function SUBSTR takes 2 or 3 arguments but was given 1.")]
    [TestCase("COALESCE()", "Function COALESCE takes 1 or more arguments but was given 0.")]
    [TestCase("RANDOM(5)", "Function RANDOM takes 0 or 2 arguments but was given 1.")]
    [TestCase("JSON_OBJECT('a')", "Function JSON_OBJECT takes an even number of arguments but was given 1.")]
    [TestCase("JSON_SET('{}', '$.a', 1, '$.b')", "Function JSON_SET takes 3 arguments and 2 more at a time but was given 4.")]
    public void AWrongNumberOfArgumentsIsRefusedTest(string call, string message)
    {
        Assert.That(() => m_engine.Query($"SELECT {call} FROM F"),
            Throws.InvalidOperationException.With.Message.EqualTo(message));
    }

    [TestCase("SELECT Id FROM F WHERE UPPER(S, S) = 'A'")]
    [TestCase("SELECT Id FROM F WHERE Id IN (SELECT MIN(Id, V) FROM F)")]
    [TestCase("WITH q AS (SELECT MIN(Id, V) AS M FROM F) SELECT M FROM q")]
    [TestCase("UPDATE F SET V = UPPER(S, S) WHERE Id > 100")]
    [TestCase("DELETE FROM F WHERE Id > 100 AND UPPER(S, S) = 'A'")]
    [TestCase("INSERT INTO F (Id, V) SELECT MIN(Id, V), 1 FROM F WHERE Id > 100")]
    [TestCase("CREATE TABLE G (Id INT, S TEXT, CHECK (UPPER(S, S) = S))")]
    [TestCase("CREATE VIEW W AS SELECT MIN(Id, V) AS M FROM F")]
    [TestCase("CREATE TRIGGER R AFTER INSERT ON F BEGIN UPDATE F SET V = UPPER(S, S); END")]
    public void AWrongNumberOfArgumentsIsRefusedWhereverItStandsTest(string sql)
    {
        Assert.That(() => m_engine.Execute(sql).Dispose(),
            Throws.InvalidOperationException.With.Message.Contains("but was given"));
    }

    [Test]
    public void AWrongNumberOfArgumentsIsRefusedByPrepareTest()
    {
        Assert.That(() => m_engine.Prepare("SELECT MIN(Id, V) FROM F"), Throws.InvalidOperationException);
    }

    [TestCase("SELECT NoSuch(S) FROM F WHERE Id > 100")]
    [TestCase("SELECT Id FROM F WHERE Id IN (SELECT NoSuch(Id) FROM F WHERE Id > 100)")]
    [TestCase("DELETE FROM F WHERE Id > 100 AND NoSuch(S) = 1")]
    public void AFunctionThereIsNotIsRefusedWithoutARowTest(string sql)
    {
        Assert.That(() => m_engine.Execute(sql).Dispose(),
            Throws.TypeOf<NotSupportedException>().With.Message.EqualTo("Function not supported: NOSUCH"));
    }

    [Test]
    public void AFunctionMadeByTheSameTextIsThereTest()
    {
        using var result = m_engine.Execute(
            "CREATE FUNCTION Twice(N INT) RETURNS INT AS BEGIN RETURN N * 2; END; SELECT Twice(21) AS A");

        Assert.That(result.ReadAll()[0][0].AsInt64(), Is.EqualTo(42));
    }

    #endregion

    #region Least And Greatest Tests

    [TestCase("SELECT Id, LEAST(Id, V, 2) AS A FROM F ORDER BY Id", "1,1 2,1 3,-")]
    [TestCase("SELECT Id, GREATEST(Id, V, 2) AS A FROM F ORDER BY Id", "1,30 2,2 3,-")]
    [TestCase("SELECT LEAST('b', 'a', 'c') AS A", "a")]
    [TestCase("SELECT GREATEST(1, 1.5) AS A", "1.5")]
    [TestCase("SELECT LEAST(7) AS A", "7")]
    [TestCase("SELECT MAX(LEAST(V, 15)) AS A FROM F", "15")]
    public void LeastAndGreatestAreOfOneRowTest(string sql, string expected)
    {
        Assert.That(Rows(sql), Is.EqualTo(expected));
    }

    [Test]
    public void AFunctionOfTheDatabaseGoesBeforeLeastTest()
    {
        m_engine.Execute("CREATE FUNCTION Least(A INT, B INT) RETURNS INT AS BEGIN RETURN A * 100 + B; END");

        Assert.That(Rows("SELECT LEAST(3, 4) AS A"), Is.EqualTo("304"));
    }

    #endregion

    #region Further Arguments Tests

    [TestCase("TRIM('xyabcyx', 'xy')", "abc")]
    [TestCase("LTRIM('xxabcxx', 'x')", "abcxx")]
    [TestCase("RTRIM('xxabcxx', 'x')", "xxabc")]
    [TestCase("TRIM('  a  ')", "a")]
    [TestCase("'|' || TRIM('  a  ', '') || '|'", "|  a  |")]
    [TestCase("LPAD('hi', 5, 'xy')", "xyxhi")]
    [TestCase("RPAD('hi', 5, 'xy')", "hixyx")]
    [TestCase("LPAD('7', 3, '0')", "007")]
    [TestCase("LPAD('hello', 2)", "he")]
    [TestCase("TRUNC(1.567, 2)", "1.56")]
    [TestCase("TRUNC(1.15, 2)", "1.15")]
    [TestCase("TRUNC(-1.567, 1)", "-1.5")]
    [TestCase("TRUNC(1567, -2)", "1500")]
    [TestCase("TRUNC(-1.9)", "-1")]
    [TestCase("TRUNC(1.5, 40)", "1.5")]
    [TestCase("TRUNC(1.5, -40)", "0")]
    [TestCase("LOG(2, 8)", "3")]
    [TestCase("LOG(10, 1000)", "3")]
    [TestCase("ROUND(LOG(3, 81), 9)", "4")]
    [TestCase("LOG(1)", "0")]
    public void TheFurtherArgumentsDoSomethingTest(string call, string expected)
    {
        Assert.That(Rows($"SELECT {call} AS A"), Is.EqualTo(expected));
    }

    #endregion
}
