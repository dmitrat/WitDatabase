using System.Globalization;
using OutWit.Database.Types;
using OutWit.Database.Values;

namespace OutWit.Database.Tests;

/// <summary>
/// An index makes a question faster and must never change its answer.
/// </summary>
/// <remarks>
/// The same rows are put into two tables, one of which has an index, and both are asked the same
/// questions. Nothing here says what the answer is, only that there is one. Written after the study of
/// the query engine on 2027-01-02, when 22 of the 65 combinations below answered differently: every
/// DECIMAL and GUID index, every index over several columns, every unique one at the end of a range.
/// </remarks>
[TestFixture]
public sealed class WitSqlEngineIndexAnswersTests : WitSqlEngineTestsBase
{
    #region Constants

    private const int ROWS = 120;

    private static readonly string[] OPERATORS = ["=", "<", "<=", ">", ">="];

    #endregion

    #region Tests

    [Test]
    public void AnIndexDoesNotChangeTheAnswerTest(
        [Values("INT", "BIGINT", "DOUBLE", "DECIMAL(18,4)", "TEXT", "CHAR(5)", "DATE", "DATETIME", "TIME",
            "INTERVAL", "BOOLEAN", "GUID", "DATETIMEOFFSET")] string type,
        [Values("single", "composite", "unique", "unique composite", "composite not null")] string shape)
    {
        var random = new Random(20270102);
        var isUnique = shape.StartsWith("unique", StringComparison.Ordinal);
        var isComposite = shape.Contains("composite", StringComparison.Ordinal);
        var second = shape.EndsWith("not null", StringComparison.Ordinal) ? "INT NOT NULL" : "INT";

        foreach (var table in new[] { "Plain", "Indexed" })
            m_engine.Execute($"CREATE TABLE {table} (Id BIGINT PRIMARY KEY, V {type}, W {second})");

        m_engine.Execute($"CREATE {(isUnique ? "UNIQUE " : "")}INDEX ix ON Indexed ({(isComposite ? "V, W" : "V")})");

        var stored = new List<string>();
        for (var id = 1; id <= ROWS; id++)
        {
            var v = random.Next(10) == 0 ? "NULL" : NewValue(type, random);
            var w = second == "INT" && random.Next(5) == 0 ? "NULL" : random.Next(4).ToString();

            try
            {
                m_engine.Execute($"INSERT INTO Indexed VALUES ({id}, {v}, {w})");
            }
            catch (InvalidOperationException) when (isUnique)
            {
                continue;
            }

            m_engine.Execute($"INSERT INTO Plain VALUES ({id}, {v}, {w})");
            if (v != "NULL")
                stored.Add(v);
        }

        var different = Questions(Bounds(type), stored.Take(3).ToList())
            .Select(question => (question, plain: Ask(question, "Plain"), indexed: Ask(question, "Indexed")))
            .Where(x => x.plain != x.indexed)
            .Select(x => $"{x.question}\n  without the index: {x.plain}\n  with it:           {x.indexed}")
            .ToList();

        Assert.That(different, Is.Empty, string.Join("\n", different.Take(5)));
    }

    #endregion

    #region Tools

    private static IEnumerable<string> Questions(IReadOnlyList<string> bounds, IReadOnlyList<string> stored)
    {
        foreach (var bound in bounds.Concat(stored))
        {
            foreach (var @operator in OPERATORS)
                yield return $"SELECT Id FROM @ WHERE V {@operator} {bound} ORDER BY Id";

            yield return $"SELECT Id FROM @ WHERE V = {bound} AND W = 1 ORDER BY Id";
            yield return $"SELECT Id FROM @ WHERE V IN ({bound}) ORDER BY Id";
        }

        foreach (var low in bounds.Take(4))
        {
            foreach (var high in stored.Take(2))
            {
                yield return $"SELECT Id FROM @ WHERE V BETWEEN {low} AND {high} ORDER BY Id";
                yield return $"SELECT Id FROM @ WHERE V > {low} AND V < {high} ORDER BY Id";
            }
        }

        yield return "SELECT MIN(V) FROM @";
        yield return "SELECT MAX(V) FROM @";
        yield return "SELECT COUNT(V) FROM @";
        yield return "SELECT V FROM @ ORDER BY V LIMIT 5";
    }

    private string Ask(string question, string table)
    {
        return string.Join(" ", m_engine.Query(question.Replace("@", table)).Select(row => Text(row[0])));
    }

    private static string Text(WitSqlValue value)
    {
        // 1.5 and 1.50 are one number, and where two rows hold it either of them is the least.
        return value.Type switch
        {
            WitSqlType.Null => "NULL",
            WitSqlType.Decimal => value.AsDecimal().ToString("0.############", CultureInfo.InvariantCulture),
            _ => value.AsString()
        };
    }

    private static string NewValue(string type, Random random)
    {
        string Pick(params string[] values) => values[random.Next(values.Length)];
        string Day() => $"2026-01-{random.Next(1, 29):00}";

        return type switch
        {
            "INT" or "BIGINT" => random.Next(-20, 41).ToString(),
            "DOUBLE" => Pick("0.0", "-0.0", "1.5", "2", "-7.25", "1e10", "33.3"),
            "DECIMAL(18,4)" => $"{Pick("", "-")}{random.Next(41)}.{Pick("5", "50", "25", "00", "0", "125")}",
            "TEXT" or "CHAR(5)" => $"'{Pick("", "a", "ab", "abc", "b", "B", "Zed", "zed", "10", "9", "a b", "é")}'",
            "DATE" => $"'{Day()}'",
            "DATETIME" => $"'{Day()} {random.Next(24):00}:00:00'",
            "TIME" => $"'{random.Next(24):00}:{Pick("00", "30")}:00'",
            "INTERVAL" => $"'{Pick("", "-")}{random.Next(24):00}:00:00'",
            "BOOLEAN" => Pick("TRUE", "FALSE"),
            "GUID" => $"'{NewGuid(random)}'",
            _ => $"'{Day()}T{random.Next(24):00}:00:00+0{random.Next(6)}:00'"
        };
    }

    private static Guid NewGuid(Random random)
    {
        var bytes = new byte[16];
        random.NextBytes(bytes);
        return new Guid(bytes);
    }

    private static string[] Bounds(string type)
    {
        return type switch
        {
            "INT" or "BIGINT" => ["5", "5.5", "-3", "100", "-0.0", "'7'", "1e30", "-1e30", "5.0"],
            "DOUBLE" => ["0", "0.0", "-0.0", "1.5", "2", "-7.25", "100"],
            "DECIMAL(18,4)" => ["5", "5.5", "-3", "0", "10.50", "39.25", "100", "-100", "'7.5'"],
            "TEXT" => ["'a'", "'ab'", "''", "'b'", "'c'", "'zz'", "'B'", "9", "10"],
            "CHAR(5)" => ["'a'", "'ab'", "''", "'zz'", "9"],
            "DATE" =>
            [
                "'2026-01-05'", "'2026-01-20'", "'2025-12-31'", "'2026-01-05 10:00:00'",
                "CAST('2026-01-05 10:00:00' AS DATETIME)", "CAST('2026-01-05' AS DATETIME)"
            ],
            "DATETIME" =>
            [
                "'2026-01-05'", "'2026-01-20 05:00:00'", "CAST('2026-01-07' AS DATE)", "'2027-01-01'"
            ],
            "TIME" => ["'05:00:00'", "'12:30:00'", "'23:59:59'"],
            "INTERVAL" => ["'05:00:00'", "'-05:00:00'", "'00:00:00'"],
            "BOOLEAN" => ["TRUE", "FALSE", "1", "0"],
            "GUID" => ["'80000000-0000-0000-0000-000000000000'", "'20000000-0000-0000-0000-000000000000'"],
            _ => ["'2026-01-05T00:00:00+00:00'", "'2026-01-15T00:00:00+05:00'"]
        };
    }

    #endregion
}
