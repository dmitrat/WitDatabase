namespace OutWit.Database.Tests;

/// <summary>
/// What a MERGE or a DO UPDATE writes is written by the rules of INSERT, UPDATE and DELETE.
/// </summary>
/// <remarks>
/// In 15.1.0 and before a MERGE deleted a row that others referred to, its inserts and deletes fired no
/// trigger, and neither it nor DO UPDATE gave the row a new ROWVERSION, so that a program which watches
/// the version did not see the change.
/// </remarks>
[TestFixture]
public sealed class WitSqlEngineMergeRulesTests : WitSqlEngineTestsBase
{
    #region Constants

    private const string MERGE_DELETE = "MERGE INTO Parent USING (SELECT 1 AS Id) AS s ON Parent.Id = s.Id WHEN MATCHED THEN DELETE";

    private const string MERGE_KEY = "MERGE INTO Parent USING (SELECT 1 AS Id) AS s ON Parent.Id = s.Id WHEN MATCHED THEN UPDATE SET Id = 9";

    private const string UPSERT_KEY = "INSERT INTO Parent VALUES (1, 7) ON CONFLICT (Id) DO UPDATE SET Id = 9";

    #endregion

    #region Setup

    public override void Setup()
    {
        base.Setup();

        m_engine.Execute("CREATE TABLE Parent (Id INT PRIMARY KEY, N INT, V ROWVERSION)");
        m_engine.Execute("INSERT INTO Parent VALUES (1, 1), (2, 2)");
    }

    #endregion

    #region Foreign Key Tests

    [TestCase("", MERGE_DELETE)]
    [TestCase("", MERGE_KEY)]
    [TestCase("", UPSERT_KEY)]
    public void ARowThatOthersReferToStaysTest(string action, string sql)
    {
        MakeChild(action);

        Assert.Throws<InvalidOperationException>(() => m_engine.Execute(sql));
        Assert.That(Rows("SELECT Id, N FROM Parent ORDER BY Id"), Is.EqualTo("1,1 2,2"));
    }

    [TestCase("ON DELETE CASCADE", MERGE_DELETE, "")]
    [TestCase("ON DELETE SET NULL", MERGE_DELETE, "-")]
    [TestCase("ON UPDATE CASCADE", MERGE_KEY, "9")]
    [TestCase("ON UPDATE CASCADE", UPSERT_KEY, "9")]
    public void TheRowsThatReferToItFollowTest(string action, string sql, string expected)
    {
        MakeChild(action);

        m_engine.Execute(sql);

        Assert.That(Rows("SELECT P FROM Child"), Is.EqualTo(expected));
    }

    #endregion

    #region Trigger Tests

    [TestCase("BEFORE")]
    [TestCase("AFTER")]
    public void AMergeFiresTheTriggersOfWhatItDoesTest(string time)
    {
        m_engine.Execute("CREATE TABLE Seen (S VARCHAR(20))");
        m_engine.Execute($"CREATE TRIGGER t1 {time} INSERT ON Parent FOR EACH ROW BEGIN INSERT INTO Seen VALUES ('insert'); END");
        m_engine.Execute($"CREATE TRIGGER t2 {time} DELETE ON Parent FOR EACH ROW BEGIN INSERT INTO Seen VALUES ('delete'); END");

        m_engine.Execute("CREATE TABLE S (Id INT)");
        m_engine.Execute("INSERT INTO S VALUES (2), (3)");
        m_engine.Execute("MERGE INTO Parent USING S ON Parent.Id = S.Id "
            + "WHEN MATCHED THEN DELETE WHEN NOT MATCHED THEN INSERT (Id, N) VALUES (S.Id, 3)");

        Assert.Multiple(() =>
        {
            Assert.That(Rows("SELECT S FROM Seen ORDER BY S"), Is.EqualTo("delete insert"));
            Assert.That(Rows("SELECT Id, N FROM Parent ORDER BY Id"), Is.EqualTo("1,1 3,3"));
        });
    }

    #endregion

    #region Row Version Tests

    [TestCase("MERGE INTO Parent USING (SELECT 1 AS Id) AS s ON Parent.Id = s.Id WHEN MATCHED THEN UPDATE SET N = 5")]
    [TestCase("INSERT INTO Parent VALUES (1, 7) ON CONFLICT (Id) DO UPDATE SET N = 5")]
    public void AChangedRowHasANewVersionTest(string sql)
    {
        var before = m_engine.Query("SELECT V FROM Parent WHERE Id = 1")[0][0];

        m_engine.Execute(sql);

        var after = m_engine.Query("SELECT V FROM Parent WHERE Id = 1")[0][0];

        Assert.Multiple(() =>
        {
            Assert.That(Rows("SELECT N FROM Parent WHERE Id = 1"), Is.EqualTo("5"));
            Assert.That(after.CompareTo(before), Is.GreaterThan(0));
        });
    }

    #endregion

    #region Tools

    private void MakeChild(string action)
    {
        m_engine.Execute($"CREATE TABLE Child (Id INT PRIMARY KEY, P INT REFERENCES Parent(Id) {action})");
        m_engine.Execute("INSERT INTO Child VALUES (1, 1)");
    }

    private string Rows(string sql)
    {
        return string.Join(" ", m_engine.Query(sql)
            .Select(row => string.Join(",", row.Values.Select(value => value.IsNull ? "-" : value.AsString()))));
    }

    #endregion
}
