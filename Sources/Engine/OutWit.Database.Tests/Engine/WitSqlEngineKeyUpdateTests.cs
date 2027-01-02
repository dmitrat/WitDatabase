namespace OutWit.Database.Tests;

/// <summary>
/// A row whose key is changed is found by the new key and by nothing else.
/// </summary>
/// <remarks>
/// A row with a BIGINT primary key is stored under that number. In 15.1.0 and before an UPDATE of the key
/// wrote the column and left the row in its place, and one that named several rows did not ask whether
/// the key was taken.
/// </remarks>
[TestFixture]
public sealed class WitSqlEngineKeyUpdateTests : WitSqlEngineTestsBase
{
    #region Setup

    public override void Setup()
    {
        base.Setup();

        m_engine.Execute("CREATE TABLE Goods (Id BIGINT PRIMARY KEY, N INT, Code INT UNIQUE)");
        m_engine.Execute("INSERT INTO Goods VALUES (1, 1, 1), (2, 2, 2), (3, 3, 3)");
        m_engine.Execute("CREATE INDEX ix_goods ON Goods (N)");
    }

    #endregion

    #region One Row

    [Test]
    public void ARowIsFoundByItsNewKeyTest()
    {
        m_engine.Execute("UPDATE Goods SET Id = 100 WHERE Id = 1");

        Assert.Multiple(() =>
        {
            Assert.That(Ids("Id = 100"), Is.EqualTo("100"));
            Assert.That(Ids("Id = 1"), Is.Empty);
            Assert.That(Ids("Id IN (1, 100)"), Is.EqualTo("100"));
            Assert.That(Ids("Code = 1"), Is.EqualTo("100"), "through an index");
            Assert.That(Ids("1 = 1"), Is.EqualTo("2 3 100"));
        });
    }

    [Test]
    public void TheNextGeneratedKeyIsBehindItTest()
    {
        m_engine.Execute("UPDATE Goods SET Id = 50 WHERE Id = 1");
        m_engine.Execute("INSERT INTO Goods (N, Code) VALUES (9, 9)");

        Assert.That(Ids("Code = 9"), Is.EqualTo("51"));
    }

    [TestCase("UPDATE Goods SET Id = 2 WHERE Id = 1")]
    [TestCase("UPDATE Goods SET Id = NULL WHERE Id = 1")]
    [TestCase("UPDATE Goods SET Id = 7 WHERE N > 1")]
    [TestCase("UPDATE Goods SET Id = 7 WHERE Id IN (2, 3)")]
    [TestCase("UPDATE Goods SET Id = 7, Code = 2 WHERE Id = 1")]
    public void AKeyThatCannotBeIsRefusedAndNothingChangesTest(string statement)
    {
        Assert.That(() => m_engine.Execute(statement), Throws.InvalidOperationException);

        Assert.Multiple(() =>
        {
            Assert.That(Ids("1 = 1"), Is.EqualTo("1 2 3"));
            Assert.That(Ids("Code = 1"), Is.EqualTo("1"));
            Assert.That(Ids("Code = 2"), Is.EqualTo("2"));
            Assert.That(Ids("Id = 7"), Is.Empty);
        });
    }

    #endregion

    #region Several Rows

    [TestCase("BIGINT")]
    [TestCase("INT")]
    public void EveryKeyMayMoveByOneTest(string type)
    {
        m_engine.Execute($"CREATE TABLE Line (Id {type} PRIMARY KEY, N INT)");
        m_engine.Execute("INSERT INTO Line VALUES (1, 1), (2, 2), (3, 3)");

        m_engine.Execute("UPDATE Line SET Id = Id + 1");
        Assert.That(Line(), Is.EqualTo("2:1 3:2 4:3"));

        m_engine.Execute("UPDATE Line SET Id = Id - 1 WHERE Id IN (2, 3, 4)");
        Assert.That(Line(), Is.EqualTo("1:1 2:2 3:3"));

        string Line() => string.Join(" ", m_engine.Query("SELECT Id, N FROM Line ORDER BY Id")
            .Select(row => $"{row[0].AsInt64()}:{row[1].AsInt64()}"));
    }

    [Test]
    public void ARowThatAJoinNamesTwiceMovesOnceTest()
    {
        m_engine.Execute("CREATE TABLE Other (N INT)");
        m_engine.Execute("INSERT INTO Other VALUES (1), (1)");

        m_engine.Execute("UPDATE Goods SET Id = Goods.Id + 100 FROM Other WHERE Other.N = Goods.N");

        Assert.That(Ids("1 = 1"), Is.EqualTo("2 3 101"));
        Assert.That(m_engine.Query("SELECT COUNT(*) FROM Goods")[0][0].AsInt64(), Is.EqualTo(3));
    }

    [Test]
    public void AReferringRowFollowsTest()
    {
        m_engine.Execute("CREATE TABLE Detail (Id BIGINT PRIMARY KEY REFERENCES Goods(Id) ON UPDATE CASCADE, Note TEXT)");
        m_engine.Execute("INSERT INTO Detail VALUES (1, 'one')");

        m_engine.Execute("UPDATE Goods SET Id = 100 WHERE Id = 1");

        Assert.That(m_engine.Query("SELECT Note FROM Detail WHERE Id = 100"), Has.Count.EqualTo(1));
        Assert.That(m_engine.Query("SELECT Note FROM Detail WHERE Id = 1"), Is.Empty);
    }

    #endregion

    #region Rollback

    [Test]
    public void ARolledBackMoveLeavesTheRowWhereItWasTest()
    {
        m_engine.Execute("BEGIN TRANSACTION");
        m_engine.Execute("SAVEPOINT start_of_it");
        m_engine.Execute("UPDATE Goods SET Id = 100 WHERE Id = 1");
        m_engine.Execute("ROLLBACK TO SAVEPOINT start_of_it");

        Assert.That(Ids("Code = 1"), Is.EqualTo("1"), "after the savepoint");

        m_engine.Execute("UPDATE Goods SET Id = Id + 10");
        m_engine.Execute("ROLLBACK");

        Assert.Multiple(() =>
        {
            Assert.That(Ids("1 = 1"), Is.EqualTo("1 2 3"));
            Assert.That(Ids("Code = 1"), Is.EqualTo("1"));
            Assert.That(Ids("Id = 11"), Is.Empty);
        });
    }

    #endregion

    #region Tools

    private string Ids(string condition) =>
        string.Join(" ", m_engine.Query($"SELECT Id FROM Goods WHERE {condition} ORDER BY Id").Select(row => row[0].AsInt64()));

    #endregion
}
