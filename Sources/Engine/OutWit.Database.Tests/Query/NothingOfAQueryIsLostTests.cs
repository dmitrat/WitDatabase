using OutWit.Database.Core.Builder;
using OutWit.Database.Engine;
using OutWit.Database.Types;

namespace OutWit.Database.Tests.Query;

/// <summary>
/// Every part of a query takes part in its answer: both arms of a set operation, whatever the first one
/// is, and both what stands inside brackets and what stands after them.
/// </summary>
/// <remarks>
/// <para>
/// Most of these answered with a part of the rows and no error. <c>SELECT COUNT(*) FROM T UNION ALL
/// SELECT 9</c> gave one row: a count, a <c>MIN</c> or <c>MAX</c> over an index and a <c>VALUES</c>
/// each have a short way through the planner, and none of the three looked for a second arm.
/// </para>
/// <para>
/// The other half failed on a name. The columns of a set operation are called what its first arm calls
/// them, and the rows of the second arm kept their own names.
/// </para>
/// </remarks>
[TestFixture]
public class NothingOfAQueryIsLostTests
{
    #region Fields

    private WitSqlEngine m_engine = null!;

    #endregion

    #region Setup

    [SetUp]
    public void SetUp()
    {
        m_engine = new WitSqlEngine(WitDatabase.CreateInMemory(), ownsStore: true);

        m_engine.Execute("CREATE TABLE T (Id INT PRIMARY KEY, N INT)");
        m_engine.Execute("INSERT INTO T (Id, N) VALUES (1, 30), (2, 20), (3, 10)");
        m_engine.Execute("CREATE INDEX IX_T_N ON T (N)");

        m_engine.Execute("CREATE TABLE U (Id INT PRIMARY KEY, N INT)");
        m_engine.Execute("INSERT INTO U (Id, N) VALUES (5, 1)");

        m_engine.Execute("CREATE TABLE G (Id INT PRIMARY KEY, Kind VARCHAR(10), N INT)");
        m_engine.Execute("INSERT INTO G (Id, Kind, N) VALUES (1, 'a', 1), (2, 'b', 1), (3, 'c', 1), "
                         + "(4, 'c', 2), (5, 'd', 3), (6, 'd', 4), (7, 'd', 5)");
    }

    [TearDown]
    public void TearDown()
    {
        m_engine?.Dispose();
    }

    #endregion

    #region Functions

    /// <summary>
    /// The rows, each as its values: <c>1 2|3 4</c>.
    /// </summary>
    private string Answer(string sql) =>
        string.Join("|", m_engine.Query(sql).Select(row =>
            string.Join(" ", row.Values.Select(value => value.IsNull ? "NULL" : value.ToString().Split(':')[1]))));

    #endregion

    #region The first arm has a short way

    [TestCase("SELECT COUNT(*) FROM T UNION ALL SELECT 9", "3|9")]
    [TestCase("SELECT COUNT(*) FROM T UNION ALL SELECT COUNT(*) FROM U", "3|1")]
    [TestCase("SELECT COUNT(*) FROM T EXCEPT SELECT 3", "")]
    [TestCase("SELECT MIN(N) FROM T UNION ALL SELECT 9", "10|9")]
    [TestCase("SELECT MAX(N) FROM T UNION ALL SELECT 9 ORDER BY 1", "9|30")]
    [TestCase("VALUES (1) UNION ALL SELECT 2", "1|2")]
    [TestCase("VALUES (3), (1) UNION ALL VALUES (2) ORDER BY 1 LIMIT 2", "1|2")]
    public void ASetOperationAfterAShortWayIsCarriedOutTest(string sql, string expected)
    {
        Assert.That(Answer(sql), Is.EqualTo(expected));
    }

    /// <summary>
    /// One row needs no order, but it can be cut off like any other.
    /// </summary>
    [TestCase("SELECT COUNT(*) FROM T LIMIT 0", "")]
    [TestCase("SELECT COUNT(*) FROM T LIMIT 5 OFFSET 1", "")]
    [TestCase("SELECT MIN(N) FROM T LIMIT 0", "")]
    [TestCase("SELECT COUNT(*) FROM T LIMIT 1", "3")]
    public void ALimitAfterAShortWayIsCarriedOutTest(string sql, string expected)
    {
        Assert.That(Answer(sql), Is.EqualTo(expected));
    }

    /// <summary>
    /// <c>TOP</c> is the arm's and not the whole's: SQL Server writes it into the <c>SELECT</c>.
    /// </summary>
    [TestCase("SELECT TOP 1 Id FROM T UNION ALL SELECT 9", "1|9")]
    [TestCase("SELECT 9 UNION ALL SELECT TOP 1 Id FROM T", "9|1")]
    public void TopCutsItsOwnArmTest(string sql, string expected)
    {
        Assert.That(Answer(sql), Is.EqualTo(expected));
    }

    #endregion

    #region Brackets

    [TestCase("(SELECT 1 UNION SELECT 2) EXCEPT SELECT 3", "1|2")]
    [TestCase("(SELECT 1 UNION ALL SELECT 2) INTERSECT SELECT 2", "2")]
    [TestCase("(SELECT Id FROM T ORDER BY Id DESC LIMIT 2) ORDER BY Id LIMIT 1", "2")]
    [TestCase("(SELECT Id FROM T ORDER BY Id DESC LIMIT 1) UNION ALL SELECT 9", "3|9")]
    [TestCase("(SELECT Id FROM T LIMIT 1) UNION ALL (SELECT Id FROM T ORDER BY Id DESC LIMIT 1)", "1|3")]
    [TestCase("(SELECT Id FROM T LIMIT 2) LIMIT 5", "1|2")]
    [TestCase("(SELECT Id FROM T ORDER BY Id DESC) LIMIT 1", "3")]
    [TestCase("(SELECT Id FROM T UNION SELECT 9) ORDER BY 1 DESC LIMIT 2", "9|3")]
    public void WhatStandsInsideBracketsIsCarriedOutFirstTest(string sql, string expected)
    {
        Assert.That(Answer(sql), Is.EqualTo(expected));
    }

    [TestCase("SELECT X FROM ((SELECT 1 AS X UNION SELECT 2) EXCEPT SELECT 2) AS Q", "1")]
    [TestCase("SELECT Id FROM T WHERE Id IN ((SELECT 1 UNION SELECT 2) EXCEPT SELECT 9)", "1|2")]
    [TestCase("WITH B AS (SELECT Id FROM T) (SELECT Id FROM B LIMIT 1) UNION ALL SELECT Id FROM B WHERE Id > 1", "1|2|3")]
    [TestCase("SELECT Id FROM T WHERE EXISTS ((SELECT 1 FROM U WHERE U.Id = T.Id + 2 LIMIT 1) UNION ALL SELECT 1 FROM U WHERE U.Id = T.Id + 4)", "1|3")]
    public void BracketsInsideAnotherQueryAreTheSameTest(string sql, string expected)
    {
        Assert.That(Answer(sql), Is.EqualTo(expected));
    }

    [Test]
    public void AViewKeepsItsBracketsTest()
    {
        m_engine.Execute("CREATE VIEW V AS (SELECT Id FROM T ORDER BY Id DESC LIMIT 2) ORDER BY Id LIMIT 1");

        Assert.That(Answer("SELECT Id FROM V"), Is.EqualTo("2"));
    }

    #endregion

    #region The names of the result

    /// <summary>
    /// The names are the first arm's, for the rows of every arm.
    /// </summary>
    [TestCase("SELECT Id FROM T UNION SELECT 5 ORDER BY Id DESC", "5|3|2|1")]
    [TestCase("SELECT Id FROM T UNION ALL SELECT N FROM T ORDER BY Id", "1|2|3|10|20|30")]
    [TestCase("SELECT Id AS A, N AS B FROM T WHERE Id = 1 UNION ALL SELECT N, Id FROM T WHERE Id = 2 ORDER BY B", "20 2|1 30")]
    [TestCase("SELECT Id AS A FROM T WHERE Id = 1 UNION ALL SELECT N FROM T WHERE Id = 2 UNION ALL SELECT 7 ORDER BY A", "1|7|20")]
    [TestCase("SELECT Q.Id FROM (SELECT Id FROM T UNION ALL SELECT N FROM T) AS Q WHERE Q.Id > 2 ORDER BY Q.Id", "3|10|20|30")]
    [TestCase("WITH Q AS (SELECT Id FROM T UNION ALL SELECT N FROM T) SELECT COUNT(Id) FROM Q", "6")]
    public void TheRowsOfEveryArmHaveTheNamesOfTheFirstTest(string sql, string expected)
    {
        Assert.That(Answer(sql), Is.EqualTo(expected));
    }

    /// <summary>
    /// The control: a name of the second arm is still not one of the result.
    /// </summary>
    [Test]
    public void ANameOfTheSecondArmIsNotOneOfTheResultTest()
    {
        Assert.That(
            () => m_engine.Query("SELECT Id FROM T UNION ALL SELECT N FROM T ORDER BY N"),
            Throws.InvalidOperationException.With.Message.Contains("'N' is not a column of the result"));
    }

    /// <summary>
    /// A failed sort says why. It said "Failed to compare two elements in the array".
    /// </summary>
    [TestCase("SELECT Id FROM T ORDER BY Nowhere", "Nowhere")]
    [TestCase("(SELECT Id FROM T LIMIT 2) ORDER BY N", "N")]
    public void ASortByAColumnThatIsNotThereNamesItTest(string sql, string column)
    {
        Assert.That(
            () => m_engine.Query(sql),
            Throws.InvalidOperationException.With.Message.EqualTo($"ORDER BY: Column '{column}' not found"));
    }

    #endregion

    #region The types of the result

    /// <summary>
    /// A NULL fits beside anything, and an arm is not refused for a type it was only said to have.
    /// </summary>
    [TestCase("SELECT Id FROM U UNION ALL SELECT NULL", "5|NULL")]
    [TestCase("SELECT NULL AS X UNION ALL SELECT 5 ORDER BY X", "NULL|5")]
    [TestCase("SELECT 3 INTERSECT VALUES (3), (4)", "3")]
    [TestCase("SELECT N, COUNT(*) FROM G GROUP BY N UNION ALL SELECT 0, 0 ORDER BY N LIMIT 2", "0 0|1 3")]
    [TestCase("SELECT MAX(N) FROM U UNION ALL SELECT MAX(N) FROM T", "1|30")]
    [TestCase("SELECT N, LAG(N) OVER (ORDER BY N) AS P FROM G WHERE Kind = 'd' UNION ALL SELECT 0, 0 ORDER BY N", "0 0|3 NULL|4 3|5 4")]
    public void AnArmOfTheRightTypeIsNotRefusedTest(string sql, string expected)
    {
        Assert.That(Answer(sql), Is.EqualTo(expected));
    }

    /// <summary>
    /// The control: a number and a text are still no one column.
    /// </summary>
    [TestCase("SELECT 1 UNION SELECT 'a'")]
    [TestCase("SELECT Kind FROM G GROUP BY Kind UNION SELECT 1")]
    public void AnArmOfAnotherTypeIsRefusedTest(string sql)
    {
        Assert.That(() => m_engine.Query(sql), Throws.InvalidOperationException.With.Message.Contains("type mismatch"));
    }

    [TestCase("SELECT NULL AS X UNION ALL SELECT 5", WitSqlType.Integer)]
    [TestCase("VALUES (1) UNION ALL SELECT 2", WitSqlType.Integer)]
    [TestCase("SELECT Id FROM T UNION ALL SELECT NULL", WitSqlType.Integer)]
    [TestCase("SELECT N FROM G GROUP BY N", WitSqlType.Integer)]
    [TestCase("SELECT Kind FROM G GROUP BY Kind", WitSqlType.Text)]
    [TestCase("SELECT MAX(N) FROM G", WitSqlType.Integer)]
    [TestCase("SELECT MAX(Kind) FROM G", WitSqlType.Text)]
    [TestCase("SELECT FIRST_VALUE(N) OVER (ORDER BY N) AS F FROM G", WitSqlType.Integer)]
    public void AColumnHasTheTypeOfItsValuesTest(string sql, WitSqlType expected)
    {
        using var result = m_engine.Execute(sql);

        Assert.That(result.Columns[0].Type, Is.EqualTo(expected));
    }

    #endregion

    #region DISTINCT over groups

    /// <summary>
    /// The limit counts distinct rows, as it does without a <c>GROUP BY</c>. It cut first, and the
    /// duplicates were drawn from what was left.
    /// </summary>
    [TestCase("SELECT DISTINCT COUNT(*) FROM G GROUP BY Kind ORDER BY 1 LIMIT 2", "1|2")]
    [TestCase("SELECT DISTINCT COUNT(*) FROM G GROUP BY Kind ORDER BY 1 OFFSET 1", "2|3")]
    public void ALimitCountsDistinctGroupsTest(string sql, string expected)
    {
        Assert.That(Answer(sql), Is.EqualTo(expected));
    }

    #endregion

    #region Recursive queries

    [TestCase("WITH RECURSIVE C(X) AS (VALUES (1) UNION ALL SELECT X + 1 FROM C WHERE X < 4) SELECT X FROM C", "1|2|3|4")]
    [TestCase("WITH RECURSIVE C(X) AS ((SELECT Id FROM T ORDER BY Id DESC LIMIT 1) UNION ALL SELECT X + 1 FROM C WHERE X < 5) SELECT X FROM C", "3|4|5")]
    public void ARecursiveQueryStartsFromAllOfItsFirstArmTest(string sql, string expected)
    {
        Assert.That(Answer(sql), Is.EqualTo(expected));
    }

    #endregion
}
