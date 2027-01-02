namespace OutWit.Database.Tests;

/// <summary>
/// Date and time functions over every type that holds a date or a time.
/// </summary>
/// <remarks>
/// In 15.1.0 and before the parts of a date could not be asked of a DATE, nor those of a time of a TIME,
/// DATEADD cut its number to a whole one, and STRFTIME read every letter of its format as one of .NET's.
/// </remarks>
[TestFixture]
public sealed class WitSqlEngineDateFunctionTests : WitSqlEngineTestsBase
{
    #region Initialization

    [SetUp]
    public void SetupMoment()
    {
        m_engine.Execute("CREATE TABLE Moments (Id INT PRIMARY KEY, At DATETIME, D DATE, C TIME, L INTERVAL)");
        m_engine.Execute(
            "INSERT INTO Moments (Id, At, D, C, L) VALUES (1, '2024-02-29 10:11:12.345', '2024-02-29', '10:11:12.345', @L)",
            new Dictionary<string, object?> { ["L"] = new TimeSpan(1, 6, 11, 12, 345) });
    }

    #endregion

    #region Parts

    [TestCase("YEAR", "2024")]
    [TestCase("MONTH", "2")]
    [TestCase("DAY", "29")]
    [TestCase("QUARTER", "1")]
    [TestCase("DAYOFYEAR", "60")]
    [TestCase("DAYOFWEEK", "4")]
    [TestCase("WEEKOFYEAR", "9")]
    public void ADateHasThePartsOfADateTest(string function, string expected)
    {
        Assert.That(Rows($"SELECT {function}(At), {function}(D) FROM Moments"), Is.EqualTo($"{expected},{expected}"));
    }

    [TestCase("HOUR", "10", "6")]
    [TestCase("MINUTE", "11", "11")]
    [TestCase("SECOND", "12", "12")]
    [TestCase("MILLISECOND", "345", "345")]
    public void ATimeAndAnIntervalHaveThePartsOfATimeTest(string function, string expected, string ofInterval)
    {
        Assert.That(
            Rows($"SELECT {function}(At), {function}(C), {function}(L), {function}(D) FROM Moments"),
            Is.EqualTo($"{expected},{expected},{ofInterval},0"));
    }

    [Test]
    public void ATimeHasNoYearTest()
    {
        Assert.That(() => Rows("SELECT YEAR(C) FROM Moments"), Throws.Exception);
    }

    [Test]
    public void TheDateAndTheTimeAreTakenOutOfWhatHoldsThemTest()
    {
        Assert.That(
            Rows("SELECT DATE(At) = D, DATE(D) = D, TIME(At) = C, TIME(C) = C, TODATE(At) = D, TODATE('2024-02-29') = D FROM Moments"),
            Is.EqualTo("true,true,true,true,true,true"));
    }

    [Test]
    public void ADateIsItsFirstMomentTest()
    {
        Assert.That(
            Rows("SELECT CAST(D AS DATETIME) = '2024-02-29 00:00:00', TODATETIME(D) < At, DATEDIFF('HOUR', D, At) FROM Moments"),
            Is.EqualTo("true,true,10"));
    }

    #endregion

    #region Adding

    [TestCase("'DAY', 1.5", "2024-03-01 22:11:12")]
    [TestCase("'HOUR', -0.5", "2024-02-29 09:41:12")]
    [TestCase("'MINUTE', 0.5", "2024-02-29 10:11:42")]
    [TestCase("'WEEK', 0.5", "2024-03-03 22:11:12")]
    [TestCase("'SECOND', 3000000000", "2119-03-25 15:31:12")]
    [TestCase("'YEAR', 1", "2025-02-28 10:11:12")]
    [TestCase("'MONTH', 12", "2025-02-28 10:11:12")]
    public void DateAddTakesAPartOfADayAndANumberOfAnySizeTest(string what, string expected)
    {
        Assert.That(Rows($"SELECT STRFTIME('%Y-%m-%d %H:%M:%S', DATEADD({what}, At)) FROM Moments"), Is.EqualTo(expected));
    }

    [Test]
    public void DateAddGoesOnFromADateTest()
    {
        Assert.That(Rows("SELECT DATEADD('HOUR', 36, D) = '2024-03-01 12:00:00' FROM Moments"), Is.EqualTo("true"));
    }

    [TestCase("'YEAR', 5000000000")]
    [TestCase("'DAY', 9000000000000000000")]
    public void ANumberBeyondAllDatesIsRefusedTest(string what)
    {
        Assert.That(() => Rows($"SELECT DATEADD({what}, At) FROM Moments"), Throws.Exception);
    }

    #endregion

    #region Text

    [TestCase("%Y-%m-%d", "2024-02-29")]
    [TestCase("%H:%M:%S.%f", "10:11:12.345000")]
    [TestCase("%j", "060")]
    [TestCase("%w", "4")]
    [TestCase("%W", "09")]
    [TestCase("%%", "%")]
    [TestCase("100%", "100%")]
    [TestCase("year-%Y-mm", "year-2024-mm")]
    [TestCase("%q", "%q")]
    [TestCase("yyyy-MM", "2024-02")]
    public void StrftimeReplacesWhatStandsBehindAPercentSignTest(string format, string expected)
    {
        Assert.That(Rows($"SELECT STRFTIME('{format}', At) FROM Moments"), Is.EqualTo(expected));
    }

    [TestCase("2024-01-01", "01")]
    [TestCase("2024-12-31", "53")]
    [TestCase("2023-01-01", "00")]
    [TestCase("2023-01-02", "01")]
    [TestCase("2023-12-31", "52")]
    public void AWeekBeginsOnMondayTest(string date, string week)
    {
        Assert.That(Rows($"SELECT STRFTIME('%W', '{date}')"), Is.EqualTo(week));
    }

    [Test]
    public void StrftimeWritesATimeTest()
    {
        Assert.That(Rows("SELECT STRFTIME('%H:%M', C), STRFTIME('%d.%m', D) FROM Moments"), Is.EqualTo("10:11,29.02"));
    }

    #endregion
}
