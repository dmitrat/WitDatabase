using OutWit.Database.Parser.Schema.TableSources;
using OutWit.Database.Parser.Schema.Types;
using OutWit.Database.Parser.Serializers;
using OutWit.Database.Parser.Statements;

namespace OutWit.Database.Parser.Tests.Grammar;

/// <summary>
/// What stands inside brackets stays there when more is written after them.
/// </summary>
/// <remarks>
/// A query has one <c>ORDER BY</c>, one <c>LIMIT</c> and one list of set operations. The clauses after
/// the brackets took the place of those inside, and nothing said that half the query was gone.
/// </remarks>
[TestFixture]
[Category("Grammar")]
public class QueryInBracketsTests
{
    #region Functions

    private static WitSqlStatementSelect Query(string sql) => (WitSqlStatementSelect)WitSql.Parse(sql)[0];

    private static WitSqlStatementSelect? Inside(WitSqlStatementSelect query) =>
        query.FromClause is [TableSourceSubquery brackets] ? brackets.Subquery : null;

    #endregion

    #region Set operations

    /// <summary>
    /// They are carried out from left to right, so those inside the brackets come first.
    /// </summary>
    [TestCase("(SELECT 1 UNION SELECT 2) EXCEPT SELECT 3", "Union Except")]
    [TestCase("((SELECT 1 UNION SELECT 2) EXCEPT SELECT 3) INTERSECT SELECT 4", "Union Except Intersect")]
    [TestCase("(VALUES (1) UNION ALL SELECT 2) UNION SELECT 3", "Union Union")]
    [TestCase("SELECT 1 UNION SELECT 2 EXCEPT SELECT 3", "Union Except")]
    public void SetOperationsInsideBracketsAreKeptTest(string sql, string operations)
    {
        Assert.That(
            string.Join(" ", Query(sql).SetOperations!.Select(operation => operation.OperationType)),
            Is.EqualTo(operations));
    }

    [Test]
    public void BracketsOnTheRightAreAQueryOfTheirOwnTest()
    {
        var query = Query("SELECT 1 EXCEPT (SELECT 2 UNION SELECT 3)");

        Assert.Multiple(() =>
        {
            Assert.That(query.SetOperations, Has.Count.EqualTo(1));
            Assert.That(query.SetOperations![0].OperationType, Is.EqualTo(SetOperationType.Except));
            Assert.That(query.SetOperations[0].RightQuery.SetOperations, Has.Count.EqualTo(1));
        });
    }

    #endregion

    #region ORDER BY and LIMIT

    /// <summary>
    /// A limit, or an order before a set operation, chooses rows, so what follows works on those rows.
    /// </summary>
    [TestCase("(SELECT Id FROM T ORDER BY Id DESC LIMIT 2) ORDER BY Id LIMIT 1")]
    [TestCase("(SELECT Id FROM T LIMIT 2) LIMIT 5")]
    [TestCase("(SELECT Id FROM T LIMIT 2) ORDER BY Id")]
    [TestCase("(SELECT Id FROM T OFFSET 2) LIMIT 5")]
    [TestCase("((SELECT Id FROM T LIMIT 2)) LIMIT 5")]
    [TestCase("(SELECT Id FROM T LIMIT 2) UNION SELECT 5")]
    [TestCase("(SELECT Id FROM T ORDER BY Id) UNION ALL SELECT 5")]
    [TestCase("(SELECT Id FROM T UNION SELECT 5 LIMIT 2) UNION SELECT 6")]
    [TestCase("(SELECT TOP 2 Id FROM T) ORDER BY Id")]
    [TestCase("SELECT TOP 2 Id FROM T UNION SELECT 5")]
    public void AQueryThatChoosesItsRowsIsReadAsATableTest(string sql)
    {
        var inside = Inside(Query(sql));

        Assert.That(inside, Is.Not.Null, "the query in the brackets is one of its own");
        Assert.That(inside!.LimitCount ?? inside.LimitOffset ?? (object?)inside.OrderByClause, Is.Not.Null);
    }

    /// <summary>
    /// The control: where nothing is lost, the brackets make no node, as before.
    /// </summary>
    [TestCase("(SELECT Id FROM T LIMIT 2)")]
    [TestCase("((SELECT Id FROM T ORDER BY Id LIMIT 2))")]
    [TestCase("(SELECT Id FROM T) ORDER BY Id LIMIT 2")]
    [TestCase("(SELECT Id FROM T ORDER BY Id DESC) LIMIT 2")]
    [TestCase("(SELECT Id FROM T UNION SELECT 5) ORDER BY Id LIMIT 2")]
    [TestCase("SELECT TOP 2 Id FROM T ORDER BY Id")]
    public void BracketsThatLoseNothingMakeNoNodeTest(string sql)
    {
        var query = Query(sql);

        Assert.Multiple(() =>
        {
            Assert.That(query.FromClause, Is.All.InstanceOf<TableSourceSimple>());
            Assert.That(query.LimitCount, Is.Not.Null);
        });
    }

    /// <summary>
    /// The order inside is what the limit outside cuts by.
    /// </summary>
    [Test]
    public void AnOrderInsideServesTheLimitOutsideTest()
    {
        var query = Query("(SELECT Id FROM T ORDER BY Id DESC) LIMIT 2");

        Assert.That(query.OrderByClause, Has.Count.EqualTo(1));
        Assert.That(query.OrderByClause![0].Descending, Is.True);
    }

    #endregion

    #region What stands before them

    /// <summary>
    /// The definitions belong to the whole, because the arm after the brackets may name them too. And
    /// only once: the engine refuses a name that is defined twice.
    /// </summary>
    [Test]
    public void AWithBelongsToTheWholeQueryTest()
    {
        var query = Query("WITH RECURSIVE A AS (SELECT 1 AS X) (SELECT X FROM A LIMIT 1) UNION SELECT X FROM A");

        Assert.Multiple(() =>
        {
            Assert.That(query.CteDefinitions!.Select(cte => cte.Name), Is.EqualTo(new[] { "A" }));
            Assert.That(query.IsRecursive, Is.True);
            Assert.That(Inside(query)!.CteDefinitions, Is.Null);
            Assert.That((query.Line, query.Column), Is.EqualTo((1, 0)));
        });
    }

    #endregion

    #region Written back

    /// <summary>
    /// The name the parser gives such a table is nobody's, so nobody is shown it.
    /// </summary>
    [TestCase("(SELECT Id FROM T ORDER BY Id DESC LIMIT 2) ORDER BY Id ASC LIMIT 1")]
    [TestCase("((SELECT Id FROM T LIMIT 3) LIMIT 2) LIMIT 1")]
    [TestCase("SELECT Id FROM T WHERE (Id > 1) ORDER BY Id ASC LIMIT 2 OFFSET 1")]
    public void BracketsAreWrittenBackAsBracketsTest(string sql)
    {
        Assert.That(WitSqlStatementSerializer.Serialize(Query(sql)), Is.EqualTo(sql));
        Assert.That(SchemaText.Render(Query(sql)), Is.EqualTo(sql), "and read back as the same query");
    }

    /// <summary>
    /// The control: the serializer has no set operations, so this one has no faithful text.
    /// </summary>
    [Test]
    public void BracketsBeforeASetOperationAreNotClaimedToBeWrittenTest()
    {
        Assert.That(SchemaText.Render(Query("(SELECT Id FROM T LIMIT 2) UNION SELECT 5")), Is.Null);
    }

    #endregion
}
