using System.Collections;
using System.Reflection;
using OutWit.Database.Expressions;
using OutWit.Database.Types;

namespace OutWit.Database.Tests.AuditVerification;

/// <summary>
/// The type said of a result column is the type of the value in it, asked of every function.
/// </summary>
/// <remarks>
/// The names come from the list the engine counts arguments by, so a function added to it without a call
/// here fails <see cref="EveryFunctionIsAskedTest"/>.
/// </remarks>
[TestFixture]
public sealed class ExpressionTypeCorpusTests : WitSqlEngineTestsBase
{
    #region Constants

    private static readonly string[] CALLS =
    [
        "ABS(N)", "ABS(D)", "ABS(M)", "ROUND(N)", "ROUND(D, 1)", "ROUND(M, 1)", "FLOOR(D)", "FLOOR(M)", "CEIL(D)", "CEILING(M)",
        "TRUNC(D, 1)", "TRUNC(M, 1)", "SQRT(N)", "POWER(N, 2)", "SIGN(D)", "EXP(N)", "LOG(N)", "LN(N)", "LOG10(N)",
        "LOG2(N)", "MOD(N, 2)", "MOD(D, 2)", "MOD(M, 2)", "PI()", "DEGREES(D)", "RADIANS(D)", "RANDOM()", "RANDOM(1, 5)",
        "LEAST(N, 2)", "LEAST(M, 2)", "GREATEST(S, 'a')", "GREATEST(At, NOW())",
        "SIN(D)", "COS(D)", "TAN(D)", "ASIN(0.5)", "ACOS(0.5)", "ATAN(D)", "ATAN2(D, 1)",
        "LENGTH(S)", "CHAR_LENGTH(S)", "OCTET_LENGTH(S)", "UPPER(S)", "LOWER(S)", "TRIM(S)", "LTRIM(S)", "RTRIM(S)",
        "SUBSTR(S, 1)", "SUBSTRING(S, 1, 2)", "REPLACE(S, 'a', 'b')", "INSTR(S, 'a')", "POSITION('a', S)", "REVERSE(S)",
        "CONCAT(S, N)", "CONCAT_WS('-', S, N)", "REPEAT(S, 2)", "SPACE(2)", "LPAD(S, 9, '0')", "RPAD(S, 9, '0')",
        "LEFT(S, 1)", "RIGHT(S, 1)",
        "NOW()", "CURRENT_TIMESTAMP", "CURRENT_DATE", "CURRENT_TIME", "DATE(At)", "TIME(At)", "YEAR(At)", "MONTH(At)",
        "DAY(At)", "HOUR(At)", "MINUTE(At)", "SECOND(At)", "MILLISECOND(At)", "TOTAL_SECONDS(L)", "TOTAL_MINUTES(L)",
        "TOTAL_HOURS(L)", "TOTAL_DAYS(L)", "TOTAL_MILLISECONDS(L)", "DATEADD('DAY', 1, At)", "DATEDIFF('DAY', At, NOW())",
        "STRFTIME('%Y', At)", "DAYOFWEEK(At)", "DAYOFYEAR(At)", "WEEKOFYEAR(At)", "WEEK(At)", "QUARTER(At)",
        "MAKEDATE(2024, 1)", "MAKETIME(1, 2, 3)", "LOCALTIMESTAMP()", "NOW_LOCAL()", "LOCALDATE()", "CURRENT_DATE_LOCAL()",
        "LOCALTIME()", "CURRENT_TIME_LOCAL()",
        "COALESCE(NULL, N)", "COALESCE(N, D)", "NULLIF(N, 0)", "IFNULL(NULL, S)", "NVL(M, 0)",
        "NEWGUID()", "NEWUUID()", "TYPEOF(N)", "HEX(B)", "UNHEX('61')", "BASE64(B)", "UNBASE64('YQ==')", "FORMAT(N, 'N2')",
        "CONVERT(S, 'TEXT')", "CONVERT('5', 'INT')", "TOSTRING(N)", "STR(N)", "TOINT(D)", "TOREAL(N)", "TODOUBLE(N)", "TOBOOL(N)", "TOBOOLEAN(N)", "TODECIMAL(N)",
        "TODATE(At)", "TODATETIME(At)", "TOGUID('00000000-0000-0000-0000-000000000001')",
        "DATABASE()", "VERSION()", "CHANGES()", "LAST_INSERT_ROWID()", "NEXTVAL('Steps')", "INCREMENT('Steps')",
        "CURRVAL('Steps')", "LASTINCREMENT('Steps')",
        "JSON_VALUE('{\"a\":\"x\"}', '$.a')", "JSON_TYPE('[1]')", "JSON_ARRAY_LENGTH('[1]')", "JSON_VALID('[1]')",

        // What is not a function
        "N + 1", "N + D", "N + M", "S + S", "N / 2", "M / 4", "D / 4", "N % 2", "D % 2", "M % 2", "-N", "-M", "~N", "N & 1", "N | 1", "N << 1",
        "S || N", "N = 1", "NOT (N = 1)", "N IN (1, 2)", "S LIKE 'a%'", "S GLOB 'a*'", "S IS NULL", "N BETWEEN 1 AND 2",
        "EXISTS (SELECT 1)", "N = ANY (SELECT 1)", "CAST(N AS TEXT)", "CAST(N AS DECIMAL)", "S COLLATE NOCASE",
        "CASE WHEN N = 7 THEN NULL ELSE 5 END", "CASE WHEN N = 7 THEN 2.5 ELSE 1 END", "IIF(N = 7, NULL, S)", "IIF(N = 1, D, N)",

        // Aggregates, alone and over a window
        "COUNT(*)", "SUM(N)", "SUM(D)", "SUM(M)", "AVG(D)", "AVG(M)", "MIN(S)", "MAX(M)", "MIN(At)", "GROUP_CONCAT(S)", "STRING_AGG(S, ',')",
        "ROW_NUMBER() OVER (ORDER BY N)", "RANK() OVER (ORDER BY N)", "DENSE_RANK() OVER (ORDER BY N)", "NTILE(1) OVER (ORDER BY N)",
        "PERCENT_RANK() OVER (ORDER BY N)", "CUME_DIST() OVER (ORDER BY N)", "LAG(N, 1, 0) OVER (ORDER BY N)",
        "LEAD(S, 1, 'z') OVER (ORDER BY N)", "FIRST_VALUE(M) OVER (ORDER BY N)", "LAST_VALUE(At) OVER (ORDER BY N)",
        "NTH_VALUE(D, 1) OVER (ORDER BY N)", "SUM(M) OVER (ORDER BY N)", "COUNT(*) OVER (ORDER BY N)"
    ];

    /// <summary>
    /// One of several numbers: here it is the integer, and the column has room for the widest of them.
    /// </summary>
    private static readonly string[] INTEGER_OF_SEVERAL = ["LEAST(M, 2)", "COALESCE(N, D)", "CASE WHEN N = 7 THEN 2.5 ELSE 1 END"];

    /// <summary>
    /// What a JSON document holds is known when it is read, and these answer with any of it.
    /// </summary>
    private static readonly string[] NOT_ASKED =
    [
        "JSON_EXTRACT", "JSON_QUERY", "JSON_SET", "JSON_INSERT", "JSON_REPLACE", "JSON_REMOVE", "JSON_ARRAY", "JSON_OBJECT"
    ];

    #endregion

    #region Initialization

    [SetUp]
    public void SetupRow()
    {
        m_engine.Execute("CREATE SEQUENCE Steps");
        m_engine.Execute("CREATE TABLE Kinds (N BIGINT, D DOUBLE, M DECIMAL(10,2), S TEXT, B BLOB, At DATETIME, L INTERVAL)");
        m_engine.Execute("INSERT INTO Kinds (N, D, M, S, B, At, L) VALUES (1, 1.5, CAST('2.25' AS DECIMAL), 'abc', X'6162', "
            + "'2024-02-29 10:11:12', @L)", new Dictionary<string, object?> { ["L"] = TimeSpan.FromHours(30) });
    }

    #endregion

    #region Tests

    [TestCaseSource(nameof(CALLS))]
    public void TheColumnHasTheTypeOfItsValueTest(string call)
    {
        using var result = m_engine.Execute($"SELECT {call} AS Answer FROM Kinds");
        var said = result.Columns[0].Type;

        Assert.That(result.Read(), Is.True);

        var value = result.CurrentRow[0];

        Assert.That(value.IsNull, Is.False, "a NULL has no type to compare");
        Assert.That(INTEGER_OF_SEVERAL.Contains(call) ? WitSqlType.Integer : said, Is.EqualTo(value.Type));
    }

    [Test]
    public void EveryFunctionIsAskedTest()
    {
        var counts = (IDictionary)typeof(ExpressionFunctionArguments)
            .GetField("COUNTS", BindingFlags.NonPublic | BindingFlags.Static)!
            .GetValue(null)!;

        // A second name of one that is asked
        string[] others = ["LEN", "TRUNCATE", "MS", "INT", "REAL", "BOOL"];

        Assert.That(
            counts.Keys.Cast<string>()
                .Where(name => !CALLS.Any(call => call.StartsWith(name + "(") || call == name))
                .Except(NOT_ASKED)
                .Except(others),
            Is.Empty);
    }

    #endregion
}
