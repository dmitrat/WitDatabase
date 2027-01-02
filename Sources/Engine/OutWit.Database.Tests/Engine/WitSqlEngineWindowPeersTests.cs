namespace OutWit.Database.Tests.Engine;

/// <summary>
/// Window functions over rows that stand level, over frames that reach out of the partition, and over
/// keys that are equal without looking alike.
/// </summary>
[TestFixture]
public sealed class WitSqlEngineWindowPeersTests : WitSqlEngineTestsBase
{
    #region Setup

    public override void Setup()
    {
        base.Setup();

        m_engine.Execute("CREATE TABLE W (Id INT PRIMARY KEY, K INT, A DECIMAL(10,4), S TEXT)");
        m_engine.Execute("""
            INSERT INTO W VALUES
                (1, 1, 1.5, ''), (2, 1, 1.50, NULL), (3, 2, 2, 'a'), (4, 4, 3, 'a'), (5, NULL, 4, NULL), (6, NULL, 5, 'b')
            """);
    }

    #endregion

    #region Ranking

    [TestCase("RANK() OVER (ORDER BY K)", "1 1 3 4 5 5")]
    [TestCase("DENSE_RANK() OVER (ORDER BY K)", "1 1 2 3 4 4")]
    [TestCase("RANK() OVER (ORDER BY K, A)", "1 1 3 4 5 6")]
    [TestCase("DENSE_RANK() OVER (ORDER BY K, A)", "1 1 2 3 4 5")]
    [TestCase("DENSE_RANK() OVER (ORDER BY K DESC, A DESC)", "5 5 4 3 2 1")]
    [TestCase("PERCENT_RANK() OVER (ORDER BY K)", "0 0 0.4 0.6 0.8 0.8")]
    [TestCase("RANK() OVER ()", "1 1 1 1 1 1")]
    public void RowsThatStandLevelShareTheirRankTest(string function, string expected)
    {
        Assert.That(Ask(function), Is.EqualTo(expected));
    }

    [TestCase("CUME_DIST() OVER (ORDER BY K)", "0.5 0.5 0.75 1")]
    [TestCase("CUME_DIST() OVER (ORDER BY K DESC)", "1 1 0.5 0.25")]
    [TestCase("CUME_DIST() OVER (ORDER BY K DESC, A)", "1 1 0.5 0.25")]
    public void TheShareCountsTheRowsThatStandLevelTest(string function, string expected)
    {
        Assert.That(Ask(function, "WHERE Id < 5"), Is.EqualTo(expected));
    }

    #endregion

    #region Partitions

    [TestCase("COUNT(*) OVER (PARTITION BY S)", "1 2 2 2 2 1")]
    [TestCase("COUNT(*) OVER (PARTITION BY A)", "2 2 1 1 1 1")]
    public void APartitionHoldsEqualValuesAndNoOthersTest(string function, string expected)
    {
        Assert.That(Ask(function), Is.EqualTo(expected));
    }

    #endregion

    #region Frames

    [TestCase("COUNT(*) OVER (ORDER BY Id ROWS BETWEEN 3 PRECEDING AND 2 PRECEDING)", "0 0 1 2 2 2")]
    [TestCase("COUNT(*) OVER (ORDER BY Id ROWS BETWEEN 2 FOLLOWING AND 3 FOLLOWING)", "2 2 2 1 0 0")]
    [TestCase("FIRST_VALUE(Id) OVER (ORDER BY Id ROWS BETWEEN 3 PRECEDING AND 2 PRECEDING)", "NULL NULL 1 1 2 3")]
    [TestCase("SUM(Id) OVER (ORDER BY Id ROWS BETWEEN 1 FOLLOWING AND UNBOUNDED FOLLOWING)", "20 18 15 11 6 NULL")]
    public void AFrameOutsideThePartitionHoldsNothingTest(string function, string expected)
    {
        Assert.That(Ask(function), Is.EqualTo(expected));
    }

    [TestCase("LAST_VALUE(Id) OVER (ORDER BY K)", "2 2 3 4 6 6")]
    [TestCase("COUNT(*) OVER (ORDER BY K)", "2 2 3 4 6 6")]
    [TestCase("COUNT(*) OVER (ORDER BY K RANGE BETWEEN CURRENT ROW AND CURRENT ROW)", "2 2 1 1 2 2")]
    [TestCase("COUNT(*) OVER (ORDER BY K ROWS BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW)", "1 2 3 4 5 6")]
    public void RowsThatStandLevelShareTheirFrameTest(string function, string expected)
    {
        Assert.That(Ask(function), Is.EqualTo(expected));
    }

    [TestCase("COUNT(*) OVER (ORDER BY K RANGE BETWEEN 1 PRECEDING AND CURRENT ROW)", "2 2 3 1 2 2")]
    [TestCase("COUNT(*) OVER (ORDER BY K RANGE 1 PRECEDING)", "2 2 3 1 2 2")]
    [TestCase("COUNT(*) OVER (ORDER BY K RANGE BETWEEN CURRENT ROW AND 2 FOLLOWING)", "3 3 2 1 2 2")]
    [TestCase("COUNT(*) OVER (ORDER BY K RANGE BETWEEN 1 FOLLOWING AND 2 FOLLOWING)", "1 1 1 0 2 2")]
    [TestCase("COUNT(*) OVER (ORDER BY K DESC RANGE BETWEEN 1 PRECEDING AND CURRENT ROW)", "3 3 1 1 2 2")]
    [TestCase("COUNT(*) OVER (ORDER BY K RANGE BETWEEN 1 PRECEDING AND UNBOUNDED FOLLOWING)", "6 6 6 3 2 2")]
    public void ARangeIsCountedInValuesTest(string function, string expected)
    {
        Assert.That(Ask(function), Is.EqualTo(expected));
    }

    [TestCase("COUNT(*) OVER (ORDER BY S RANGE 1 PRECEDING)")]
    [TestCase("COUNT(*) OVER (ORDER BY K, A RANGE 1 PRECEDING)")]
    public void ARangeWithNothingToCountInIsRefusedTest(string function)
    {
        Assert.That(() => Ask(function), Throws.InvalidOperationException.With.Message.Contains("RANGE"));
    }

    #endregion

    #region Shifted Rows

    [TestCase("LAG(Id, 0) OVER (ORDER BY Id)", "1 2 3 4 5 6")]
    [TestCase("LAG(Id, -1) OVER (ORDER BY Id)", "2 3 4 5 6 NULL")]
    [TestCase("LEAD(Id, -1) OVER (ORDER BY Id)", "NULL 1 2 3 4 5")]
    [TestCase("LEAD(Id, 1, Id * 10) OVER (ORDER BY Id)", "2 3 4 5 6 60")]
    [TestCase("LAG(Id, Id - 1) OVER (ORDER BY Id)", "1 1 1 1 1 1")]
    [TestCase("LAG(Id, 3000000000) OVER (ORDER BY Id)", "NULL NULL NULL NULL NULL NULL")]
    [TestCase("LAG(Id, NULL, 7) OVER (ORDER BY Id)", "NULL NULL NULL NULL NULL NULL")]
    public void AShiftIsReadFromTheCurrentRowTest(string function, string expected)
    {
        Assert.That(Ask(function), Is.EqualTo(expected));
    }

    #endregion

    #region Distinct

    [TestCase("SUM(DISTINCT K) OVER ()", "7 7 7 7 7 7")]
    [TestCase("COUNT(DISTINCT K) OVER ()", "3 3 3 3 3 3")]
    [TestCase("SUM(K) OVER ()", "8 8 8 8 8 8")]
    public void ADistinctAggregateTakesAValueOnceTest(string function, string expected)
    {
        Assert.That(Ask(function), Is.EqualTo(expected));
    }

    #endregion

    #region Tools

    private string Ask(string function, string where = "")
    {
        return string.Join(" ", m_engine.Query($"SELECT Id, {function} AS V FROM W {where} ORDER BY Id")
            .Select(row => row["V"].IsNull ? "NULL" : row["V"].AsString()));
    }

    #endregion
}
