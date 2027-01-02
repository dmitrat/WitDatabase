namespace OutWit.Database.Tests;

/// <summary>
/// Quotients and remainders, rounding, and the functions of text, as WitSQL.md describes them.
/// </summary>
[TestFixture]
public sealed class WitSqlEngineNumberAndTextFunctionTests : WitSqlEngineTestsBase
{
    #region Numbers

    [TestCase("10.5 % 3", "1.5")]
    [TestCase("-10.5 % 3", "-1.5")]
    [TestCase("MOD(7, 2.25)", "0.25")]
    [TestCase("10 % 3", "1")]
    [TestCase("-10 % 3", "-1")]
    [TestCase("CAST('10.5' AS DECIMAL) % 3", "1.5")]
    [TestCase("(-9223372036854775807 - 1) % -1", "0")]
    [TestCase("5 % 0", "-")]
    [TestCase("MOD(5, 0)", "-")]
    [TestCase("5.5 % 0", "-")]
    [TestCase("CAST('5.5' AS DECIMAL) % 0", "-")]
    public void TheRemainderKeepsTheFractionTest(string expression, string expected)
    {
        Assert.That(Rows($"SELECT {expression}"), Is.EqualTo(expected));
    }

    [TestCase("CAST('12345678901234567890.12' AS DECIMAL) / 2", "6172839450617283945.06")]
    [TestCase("CAST('1' AS DECIMAL) / 3 = CAST('0.3333333333333333333333333333' AS DECIMAL)", "true")]
    [TestCase("CAST('1' AS DECIMAL) / 0", "-")]
    [TestCase("FLOOR(CAST('12345678901234567890.92' AS DECIMAL))", "12345678901234567890")]
    [TestCase("CEIL(CAST('12345678901234567890.12' AS DECIMAL))", "12345678901234567891")]
    [TestCase("ROUND(CAST('12345678901234567890.123' AS DECIMAL), 2)", "12345678901234567890.12")]
    [TestCase("TRUNC(CAST('12345678901234567890.129' AS DECIMAL), 2)", "12345678901234567890.12")]
    public void ADecimalKeepsItsDigitsTest(string expression, string expected)
    {
        Assert.That(Rows($"SELECT {expression}"), Is.EqualTo(expected));
    }

    [TestCase("ROUND(1234.5, -2)", "1200")]
    [TestCase("ROUND(1250, -2)", "1200")]
    [TestCase("ROUND(1350, -2)", "1400")]
    [TestCase("ROUND(-1234.5, -3)", "-1000")]
    [TestCase("ROUND(5, -40)", "0")]
    [TestCase("ROUND(2.5, 30)", "2.5")]
    [TestCase("ROUND(CAST('1234.5' AS DECIMAL), -2) = 1200", "true")]
    public void RoundGoesBeforeThePointTest(string expression, string expected)
    {
        Assert.That(Rows($"SELECT {expression}"), Is.EqualTo(expected));
    }

    [Test]
    public void TheMeanOfDecimalsIsADecimalTest()
    {
        m_engine.Execute("CREATE TABLE Prices (M DECIMAL(28,2))");
        m_engine.Execute("INSERT INTO Prices VALUES (CAST('12345678901234567890.11' AS DECIMAL)), (CAST('12345678901234567890.13' AS DECIMAL))");

        Assert.That(
            Rows("SELECT AVG(M) = CAST('12345678901234567890.12' AS DECIMAL), TYPEOF(AVG(M)) FROM Prices"),
            Is.EqualTo("true,Decimal"));
    }

    [TestCase("NULL & 1")]
    [TestCase("1 | NULL")]
    [TestCase("NULL << 1")]
    [TestCase("1 >> NULL")]
    [TestCase("~NULL")]
    public void TheBitsOfNullAreNullTest(string expression)
    {
        Assert.That(Rows($"SELECT {expression}"), Is.EqualTo("-"));
    }

    #endregion

    #region Text

    [TestCase("FORMAT('Hello_{0}', 'Bob')", "Hello_Bob")]
    [TestCase("FORMAT('{1}_{0}', 'a', 5)", "5_a")]
    [TestCase("FORMAT(1234.5, 'N2')", "1,234.50")]
    [TestCase("CONCAT_WS('-', 'a', NULL, 'b')", "a-b")]
    [TestCase("CONCAT_WS('-', NULL, NULL)", "")]
    [TestCase("CONCAT_WS(NULL, 'a', 'b')", "-")]
    [TestCase("REPLACE('abc', '', 'x')", "abc")]
    [TestCase("REPEAT('ab', -1)", "")]
    [TestCase("SPACE(-1)", "")]
    [TestCase("HEX('abcd')", "61626364")]
    [TestCase("HEX(X'616263')", "616263")]
    [TestCase("BASE64('abcd')", "YWJjZA==")]
    [TestCase("BASE64(X'616263')", "YWJj")]
    public void TextFunctionsDoWhatTheyAreDescribedToDoTest(string expression, string expected)
    {
        Assert.That(Rows($"SELECT {expression}"), Is.EqualTo(expected));
    }

    [Test]
    public void ANumberHasOneFormatTest()
    {
        Assert.That(() => Rows("SELECT FORMAT(5, 'N2', 'N3')"), Throws.InvalidOperationException.With.Message.Contains("FORMAT takes 2"));
    }

    #endregion
}
