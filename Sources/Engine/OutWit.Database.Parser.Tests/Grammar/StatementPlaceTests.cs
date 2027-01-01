using OutWit.Database.Parser.Statements;

namespace OutWit.Database.Parser.Tests.Grammar;

/// <summary>
/// A statement is placed where it begins.
/// </summary>
/// <remarks>
/// <para>
/// <c>Line</c> and <c>Column</c> are what a tool cuts a script by: Studio sends the text between one
/// statement and the next. A query with a <c>WITH</c> was placed at its <c>SELECT</c>, so the
/// <c>WITH</c> stayed behind with the statement before it, and the engine was asked for a table nobody
/// had defined.
/// </para>
/// <para>
/// Asked of the whole corpus and not of the one shape that was wrong, because every statement type
/// names its own place, and nothing else would notice the next one that names another token.
/// </para>
/// </remarks>
[TestFixture]
[Category("Grammar")]
public class StatementPlaceTests
{
    #region Constants

    private const string BEFORE = "SELECT 1;\n  ";

    /// <summary>
    /// Queries whose first <c>SELECT</c> is not their first word.
    /// </summary>
    private static readonly string[] QUERIES =
    [
        "WITH Big AS (SELECT Id FROM T) SELECT Id FROM Big",
        "WITH RECURSIVE N(X) AS (SELECT 1 UNION ALL SELECT X + 1 FROM N WHERE X < 5) SELECT X FROM N",
        "WITH A AS (SELECT 1 AS X), B AS (SELECT 2 AS X) SELECT X FROM A UNION SELECT X FROM B",
        "WITH Big AS (SELECT Id FROM T) (SELECT Id FROM Big)",
        "WITH Big AS (SELECT Id FROM T) VALUES (1)",
        "(SELECT 1 UNION SELECT 2)",
        "((SELECT 1))",
        "(VALUES (1), (2))",
        "VALUES (1), (2)",
        "EXPLAIN WITH Big AS (SELECT Id FROM T) SELECT Id FROM Big"
    ];

    #endregion

    #region Tests

    [Test]
    public void EveryStatementIsPlacedWhereItBeginsTest()
    {
        var misplaced = new List<string>();

        foreach (var sql in GrammarCorpus.All.Concat(QUERIES))
        {
            var statement = WitSql.Parse(BEFORE + sql)[1];

            if (statement.Line != 2 || statement.Column != 2)
                misplaced.Add($"{statement.Line}:{statement.Column} {sql.ReplaceLineEndings(" ")}");
        }

        Assert.That(misplaced, Is.Empty, "each of them begins at 2:2");
    }

    /// <summary>
    /// The control: a query INSIDE another is placed at its own beginning, not at that of the whole.
    /// </summary>
    [Test]
    public void AQueryInsideAnotherKeepsItsOwnPlaceTest()
    {
        var query = (WitSqlStatementSelect)WitSql.Parse(
            "WITH Big AS (\n  SELECT Id FROM T)\nSELECT Id FROM Big\nUNION\n    VALUES (1)")[0];

        Assert.Multiple(() =>
        {
            Assert.That((query.Line, query.Column), Is.EqualTo((1, 0)));
            Assert.That((query.CteDefinitions![0].Query.Line, query.CteDefinitions[0].Query.Column), Is.EqualTo((2, 2)));
            Assert.That((query.SetOperations![0].RightQuery.Line, query.SetOperations[0].RightQuery.Column),
                Is.EqualTo((5, 4)));
        });
    }

    #endregion

    #region What stands before brackets

    /// <summary>
    /// The brackets make no node, so a <c>WITH</c> in front of them belongs to the query inside. It
    /// was dropped there, and so it was in front of <c>VALUES</c>.
    /// </summary>
    [TestCase("WITH Big AS (SELECT Id FROM T) (SELECT Id FROM Big)")]
    [TestCase("WITH Big AS (SELECT Id FROM T) ((SELECT Id FROM Big))")]
    [TestCase("WITH Big AS (SELECT Id FROM T) VALUES ((SELECT COUNT(*) FROM Big))")]
    public void AWithBeforeBracketsIsKeptTest(string sql)
    {
        var query = (WitSqlStatementSelect)WitSql.Parse(sql)[0];

        Assert.That(query.CteDefinitions?.Select(cte => cte.Name), Is.EqualTo(new[] { "Big" }));
    }

    [Test]
    public void ARecursiveWithBeforeBracketsStaysRecursiveTest()
    {
        var query = (WitSqlStatementSelect)WitSql.Parse(
            "WITH RECURSIVE N(X) AS (SELECT 1 UNION ALL SELECT X + 1 FROM N WHERE X < 5) (SELECT X FROM N)")[0];

        Assert.That(query.IsRecursive, Is.True);
    }

    /// <summary>
    /// Two of them: both are kept, and a name given twice is the inner one's.
    /// </summary>
    [Test]
    public void ANameDefinedAgainInsideTheBracketsHidesTheOuterOneTest()
    {
        var query = (WitSqlStatementSelect)WitSql.Parse(
            "WITH A AS (SELECT 1 AS X), B AS (SELECT 2 AS X) (WITH a AS (SELECT 3 AS X) SELECT X FROM a)")[0];

        Assert.Multiple(() =>
        {
            Assert.That(query.CteDefinitions!.Select(cte => cte.Name), Is.EqualTo(new[] { "B", "a" }));
            Assert.That(query.CteDefinitions![1].Query.Column, Is.GreaterThan(48), "the one written inside");
        });
    }

    #endregion
}
