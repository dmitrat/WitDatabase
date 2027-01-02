namespace OutWit.Database.Tests;

/// <summary>
/// What a foreign key does to the rows that refer to a row is done by the rules of the tables they are
/// in, and no row is left that refers to a missing one.
/// </summary>
/// <remarks>
/// In 15.1.0 and before a cascading delete told no trigger, a changed key reached the children and not
/// their children, SET DEFAULT wrote a key that nobody had, and INSERT OR REPLACE took a row away from
/// under those that refer to it.
/// </remarks>
[TestFixture]
public sealed class WitSqlEngineReferentialActionsTests : WitSqlEngineTestsBase
{
    #region Trigger Tests

    [Test]
    public void ACascadingDeleteFiresTheTriggersOfEveryLevelTest()
    {
        MakeThreeLevels("ON DELETE CASCADE");
        MakeLog();
        m_engine.Execute("CREATE TRIGGER t1 BEFORE DELETE ON Child FOR EACH ROW BEGIN INSERT INTO Log (Note) VALUES ('before child'); END");
        m_engine.Execute("CREATE TRIGGER t2 AFTER DELETE ON Child FOR EACH ROW BEGIN INSERT INTO Log (Note) VALUES ('child'); END");
        m_engine.Execute("CREATE TRIGGER t3 AFTER DELETE ON Grandchild FOR EACH ROW BEGIN INSERT INTO Log (Note) VALUES ('grandchild ' || OLD.Id); END");

        m_engine.Execute("DELETE FROM Parent WHERE Id = 1");

        Assert.That(Rows("SELECT Note FROM Log ORDER BY Id"), Is.EqualTo("before child grandchild 10 child"));
        Assert.That(Rows("SELECT Id FROM Grandchild"), Is.EqualTo("20"));
    }

    [Test]
    public void ATriggerThatStandsInForACascadingDeleteIsRefusedTest()
    {
        MakeThreeLevels("ON DELETE CASCADE");
        MakeLog();
        m_engine.Execute("CREATE TRIGGER t1 INSTEAD OF DELETE ON Child FOR EACH ROW BEGIN INSERT INTO Log (Note) VALUES ('kept'); END");

        Assert.Throws<InvalidOperationException>(() => m_engine.Execute("DELETE FROM Parent WHERE Id = 1"));
        Assert.That(Rows("SELECT Id FROM Parent ORDER BY Id"), Is.EqualTo("1 2"));
        Assert.That(Rows("SELECT COUNT(*) FROM Log"), Is.EqualTo("0"));
    }

    [Test]
    public void ARowTheCascadeTookIsNotDeletedTwiceTest()
    {
        m_engine.Execute("CREATE TABLE Tree (Id INT PRIMARY KEY, Up INT REFERENCES Tree(Id) ON DELETE CASCADE)");
        m_engine.Execute("INSERT INTO Tree VALUES (1, NULL), (2, 1), (3, 2)");
        MakeLog();
        m_engine.Execute("CREATE TRIGGER t1 AFTER DELETE ON Tree FOR EACH ROW BEGIN INSERT INTO Log (Note) VALUES (OLD.Id); END");

        var result = m_engine.Execute("DELETE FROM Tree WHERE Id > 0");

        Assert.That(result.RowsAffected, Is.EqualTo(3));
        Assert.That(Rows("SELECT Note FROM Log ORDER BY Id"), Is.EqualTo("3 2 1"));
    }

    [Test]
    public void TwoTablesThatReferToEachOtherGoOnceTest()
    {
        m_engine.Execute("CREATE TABLE One (Id INT PRIMARY KEY, T INT)");
        m_engine.Execute("CREATE TABLE Two (Id INT PRIMARY KEY, O INT REFERENCES One(Id) ON DELETE CASCADE)");
        m_engine.Execute("INSERT INTO One VALUES (1, 1), (2, NULL)");
        m_engine.Execute("INSERT INTO Two VALUES (1, 1)");
        m_engine.Execute("ALTER TABLE One ADD CONSTRAINT FK_One FOREIGN KEY (T) REFERENCES Two(Id) ON DELETE CASCADE");
        MakeLog();
        m_engine.Execute("CREATE TRIGGER t1 AFTER DELETE ON One FOR EACH ROW BEGIN INSERT INTO Log (Note) VALUES ('one'); END");
        m_engine.Execute("CREATE TRIGGER t2 AFTER DELETE ON Two FOR EACH ROW BEGIN INSERT INTO Log (Note) VALUES ('two'); END");

        m_engine.Execute("DELETE FROM One WHERE Id = 1");

        Assert.That(Rows("SELECT Note FROM Log ORDER BY Id"), Is.EqualTo("two one"));
        Assert.That(Rows("SELECT COUNT(*) FROM One"), Is.EqualTo("1"));
        Assert.That(Rows("SELECT COUNT(*) FROM Two"), Is.EqualTo("0"));
    }

    #endregion

    #region Update Tests

    [Test]
    public void AChangedKeyReachesTheChildrenOfTheChildrenTest()
    {
        MakeThreeLevels("ON UPDATE CASCADE");

        m_engine.Execute("UPDATE Parent SET Id = 7 WHERE Id = 1");

        Assert.That(Rows("SELECT Id FROM Child ORDER BY Id"), Is.EqualTo("2 7"));
        Assert.That(Rows("SELECT Id, ChildId FROM Grandchild ORDER BY Id"), Is.EqualTo("10,7 20,2"));
    }

    [Test]
    public void AChangedKeyIsRefusedWhenTheLastLevelHoldsItTest()
    {
        m_engine.Execute("CREATE TABLE Parent (Id INT PRIMARY KEY)");
        m_engine.Execute("CREATE TABLE Child (Id INT PRIMARY KEY REFERENCES Parent(Id) ON UPDATE CASCADE)");
        m_engine.Execute("CREATE TABLE Grandchild (Id INT PRIMARY KEY, ChildId INT REFERENCES Child(Id))");
        m_engine.Execute("INSERT INTO Parent VALUES (1)");
        m_engine.Execute("INSERT INTO Child VALUES (1)");
        m_engine.Execute("INSERT INTO Grandchild VALUES (10, 1)");

        Assert.Throws<InvalidOperationException>(() => m_engine.Execute("UPDATE Parent SET Id = 7 WHERE Id = 1"));
        Assert.That(Rows("SELECT Id FROM Parent"), Is.EqualTo("1"));
        Assert.That(Rows("SELECT Id FROM Child"), Is.EqualTo("1"));
    }

    [Test]
    public void AChangedKeyIsFollowedToATableWithoutAPrimaryKeyTest()
    {
        m_engine.Execute("CREATE TABLE Codes (Code INT UNIQUE)");
        m_engine.Execute("CREATE TABLE Uses (Id INT PRIMARY KEY, Code INT REFERENCES Codes(Code) ON DELETE CASCADE ON UPDATE CASCADE)");
        m_engine.Execute("INSERT INTO Codes VALUES (1), (2)");
        m_engine.Execute("INSERT INTO Uses VALUES (1, 1), (2, 2)");

        m_engine.Execute("UPDATE Codes SET Code = 5 WHERE Code = 1");
        m_engine.Execute("DELETE FROM Codes WHERE Code = 2");

        Assert.That(Rows("SELECT Id, Code FROM Uses"), Is.EqualTo("1,5"));
    }

    [Test]
    public void WhatIsMadeOfTheForeignKeyFollowsTest()
    {
        m_engine.Execute("CREATE TABLE Parent (Id INT PRIMARY KEY)");
        m_engine.Execute("CREATE TABLE Child (Id INT PRIMARY KEY, P INT REFERENCES Parent(Id) ON UPDATE CASCADE, D AS (P * 2) STORED, V ROWVERSION)");
        m_engine.Execute("INSERT INTO Parent VALUES (1)");
        m_engine.Execute("INSERT INTO Child (Id, P) VALUES (1, 1)");
        var version = m_engine.Query("SELECT V FROM Child")[0][0];

        m_engine.Execute("UPDATE Parent SET Id = 7 WHERE Id = 1");

        Assert.That(Rows("SELECT P, D FROM Child"), Is.EqualTo("7,14"));
        Assert.That(m_engine.Query("SELECT V FROM Child")[0][0].Equals(version), Is.False, "ROWVERSION");
    }

    [Test]
    public void TheConditionsOfTheChildHoldTest()
    {
        m_engine.Execute("CREATE TABLE Parent (Id INT PRIMARY KEY)");
        m_engine.Execute("CREATE TABLE Child (Id INT PRIMARY KEY, P INT REFERENCES Parent(Id) ON UPDATE CASCADE, CHECK (P < 50))");
        m_engine.Execute("INSERT INTO Parent VALUES (1)");
        m_engine.Execute("INSERT INTO Child VALUES (1, 1)");

        Assert.Throws<InvalidOperationException>(() => m_engine.Execute("UPDATE Parent SET Id = 77 WHERE Id = 1"));
        Assert.That(Rows("SELECT P FROM Child"), Is.EqualTo("1"));
    }

    #endregion

    #region Set Default Tests

    [TestCase("DELETE FROM Parent WHERE Id = 2")]
    [TestCase("UPDATE Parent SET Id = 9 WHERE Id = 2")]
    public void ADefaultThatNobodyHasIsRefusedTest(string sql)
    {
        MakeDefaults(defaultKey: 99);

        Assert.Throws<InvalidOperationException>(() => m_engine.Execute(sql));
        Assert.That(Rows("SELECT P FROM Child"), Is.EqualTo("2"));
    }

    [Test]
    public void ADefaultThatIsTheKeyThatGoesIsRefusedTest()
    {
        MakeDefaults(defaultKey: 2);

        Assert.Throws<InvalidOperationException>(() => m_engine.Execute("DELETE FROM Parent WHERE Id = 2"));
        Assert.That(Rows("SELECT Id FROM Parent ORDER BY Id"), Is.EqualTo("1 2"));
    }

    [TestCase(1, "DELETE FROM Parent WHERE Id = 2", "1")]
    [TestCase(1, "UPDATE Parent SET Id = 9 WHERE Id = 2", "1")]
    [TestCase(9, "UPDATE Parent SET Id = 9 WHERE Id = 2", "9")]
    public void ADefaultThatIsThereIsTakenTest(int defaultKey, string sql, string expected)
    {
        MakeDefaults(defaultKey);

        m_engine.Execute(sql);

        Assert.That(Rows("SELECT P FROM Child"), Is.EqualTo(expected));
    }

    #endregion

    #region Self Reference Tests

    [Test]
    public void ARowMayReferToItselfTest()
    {
        m_engine.Execute("CREATE TABLE Tree (Id INT PRIMARY KEY, Up INT REFERENCES Tree(Id))");

        m_engine.Execute("INSERT INTO Tree VALUES (1, 1)");
        Assert.Throws<InvalidOperationException>(() => m_engine.Execute("UPDATE Tree SET Id = 5 WHERE Id = 1"));
        Assert.That(Rows("SELECT Id, Up FROM Tree"), Is.EqualTo("1,1"));

        m_engine.Execute("UPDATE Tree SET Id = 5, Up = 5 WHERE Id = 1");
        Assert.That(Rows("SELECT Id, Up FROM Tree"), Is.EqualTo("5,5"));

        m_engine.Execute("DELETE FROM Tree WHERE Id = 5");
        Assert.That(Rows("SELECT COUNT(*) FROM Tree"), Is.EqualTo("0"));
    }

    [TestCase("ON UPDATE CASCADE", "5,5")]
    [TestCase("ON UPDATE SET NULL", "5,-")]
    public void ARowThatRefersToItselfFollowsItsOwnKeyTest(string action, string expected)
    {
        m_engine.Execute($"CREATE TABLE Tree (Id INT PRIMARY KEY, Up INT REFERENCES Tree(Id) {action})");
        m_engine.Execute("INSERT INTO Tree VALUES (1, 1)");

        m_engine.Execute("UPDATE Tree SET Id = 5 WHERE Id = 1");

        Assert.That(Rows("SELECT Id, Up FROM Tree"), Is.EqualTo(expected));
    }

    [TestCase("DELETE FROM Tree")]
    [TestCase("DELETE FROM Tree WHERE Id > 0")]
    [TestCase("DELETE FROM Tree WHERE Id IN (1, 2, 3)")]
    public void RowsThatGoTogetherDoNotHoldEachOtherTest(string sql)
    {
        m_engine.Execute("CREATE TABLE Tree (Id INT PRIMARY KEY, Up INT REFERENCES Tree(Id))");
        m_engine.Execute("INSERT INTO Tree VALUES (1, NULL), (2, 1), (3, 2)");

        m_engine.Execute(sql);

        Assert.That(Rows("SELECT COUNT(*) FROM Tree"), Is.EqualTo("0"));
    }

    [TestCase("DELETE FROM Tree WHERE Id < 3")]
    [TestCase("DELETE FROM Tree WHERE Id IN (1, 2)")]
    public void ARowThatStaysHoldsTheOthersTest(string sql)
    {
        m_engine.Execute("CREATE TABLE Tree (Id INT PRIMARY KEY, Up INT REFERENCES Tree(Id))");
        m_engine.Execute("INSERT INTO Tree VALUES (1, NULL), (2, 1), (3, 2)");

        Assert.Throws<InvalidOperationException>(() => m_engine.Execute(sql));
        Assert.That(Rows("SELECT Id FROM Tree ORDER BY Id"), Is.EqualTo("1 2 3"));
    }

    [TestCase("SET DEFAULT", "DELETE FROM Tree WHERE Id > 1")]
    [TestCase("SET DEFAULT", "DELETE FROM Tree WHERE Id IN (2, 4, 5)")]
    [TestCase("SET NULL", "DELETE FROM Tree WHERE Id > 1")]
    public void ARowThatGoesAsWellIsNotRewrittenTest(string action, string sql)
    {
        m_engine.Execute($"CREATE TABLE Tree (Id INT PRIMARY KEY, Up INT NOT NULL DEFAULT 2 REFERENCES Tree(Id) ON DELETE {action})");
        m_engine.Execute("INSERT INTO Tree VALUES (2, 2), (4, 2), (5, 4), (1, 1)");

        m_engine.Execute(sql);

        Assert.That(Rows("SELECT Id, Up FROM Tree"), Is.EqualTo("1,1"));
    }

    [Test]
    public void ARowThatStaysIsNotGivenADefaultThatGoesTest()
    {
        m_engine.Execute("CREATE TABLE Tree (Id INT PRIMARY KEY, Up INT DEFAULT 2 REFERENCES Tree(Id) ON DELETE SET DEFAULT)");
        m_engine.Execute("INSERT INTO Tree VALUES (2, 2), (4, 2), (5, 4)");

        Assert.Throws<InvalidOperationException>(() => m_engine.Execute("DELETE FROM Tree WHERE Id < 5"));
        Assert.That(Rows("SELECT Id, Up FROM Tree ORDER BY Id"), Is.EqualTo("2,2 4,2 5,4"));
    }

    #endregion

    #region Two Keys Tests

    [TestCase("", "")]
    [TestCase("ON DELETE SET NULL", "")]
    [TestCase("ON DELETE RESTRICT", "1,2")]
    public void ARowThatOneKeyTakesAlongIsNotHeldByItsOtherTest(string action, string expected)
    {
        m_engine.Execute("CREATE TABLE Parent (Id INT PRIMARY KEY, Code INT UNIQUE)");
        m_engine.Execute($"CREATE TABLE Child (P INT NOT NULL REFERENCES Parent(Id) {action}, C INT REFERENCES Parent(Code) ON DELETE CASCADE)");
        m_engine.Execute("INSERT INTO Parent VALUES (1, 2)");
        m_engine.Execute("INSERT INTO Child VALUES (1, 2)");

        if (expected == "")
            m_engine.Execute("DELETE FROM Parent WHERE Id = 1");
        else
            Assert.Throws<InvalidOperationException>(() => m_engine.Execute("DELETE FROM Parent WHERE Id = 1"));

        Assert.That(Rows("SELECT P, C FROM Child"), Is.EqualTo(expected));
    }

    #endregion

    #region Null Tests

    [Test]
    public void AKeyWithNullInOneColumnRefersToNothingTest()
    {
        m_engine.Execute("CREATE TABLE Parent (A INT, B INT, PRIMARY KEY (A, B))");
        m_engine.Execute("CREATE TABLE Child (Id INT PRIMARY KEY, A INT, B INT, FOREIGN KEY (A, B) REFERENCES Parent(A, B))");

        m_engine.Execute("INSERT INTO Child VALUES (1, 5, NULL)");

        Assert.That(Rows("SELECT Id, A, B FROM Child"), Is.EqualTo("1,5,-"));
        Assert.Throws<InvalidOperationException>(() => m_engine.Execute("UPDATE Child SET B = 5"));
    }

    #endregion

    #region Replace Tests

    [Test]
    public void AReplacedRowTakesThePlaceOfAllItConflictsWithTest()
    {
        m_engine.Execute("CREATE TABLE Parent (Id INT PRIMARY KEY, Code INT UNIQUE)");
        m_engine.Execute("INSERT INTO Parent VALUES (1, 10), (2, 20), (3, 30)");

        m_engine.Execute("INSERT OR REPLACE INTO Parent VALUES (1, 20)");

        Assert.That(Rows("SELECT Id, Code FROM Parent ORDER BY Id"), Is.EqualTo("1,20 3,30"));
    }

    [TestCase("", "1,1 2,2")]
    [TestCase("ON DELETE CASCADE", "1,1 2,2")]
    [TestCase("ON DELETE SET NULL", "1,1 2,2")]
    public void AReplacedRowThatKeepsItsKeyKeepsItsChildrenTest(string action, string expected)
    {
        MakeReplaced(action);

        m_engine.Execute("INSERT OR REPLACE INTO Parent VALUES (1, 11)");

        Assert.That(Rows("SELECT Id, P FROM Child ORDER BY Id"), Is.EqualTo(expected));
    }

    [TestCase("ON DELETE CASCADE", "2,2")]
    [TestCase("ON DELETE SET NULL", "1,- 2,2")]
    public void TheChildrenOfAKeyThatIsReplacedFollowTest(string action, string expected)
    {
        MakeReplaced(action);

        m_engine.Execute("INSERT OR REPLACE INTO Parent VALUES (7, 10)");

        Assert.That(Rows("SELECT Id, P FROM Child ORDER BY Id"), Is.EqualTo(expected));
    }

    [Test]
    public void AKeyThatIsReferredToIsNotReplacedTest()
    {
        MakeReplaced("");

        Assert.Throws<InvalidOperationException>(() => m_engine.Execute("INSERT OR REPLACE INTO Parent VALUES (7, 10)"));
        Assert.That(Rows("SELECT Id, Code FROM Parent ORDER BY Id"), Is.EqualTo("1,10 2,20"));
    }

    #endregion

    #region Tools

    private void MakeThreeLevels(string action)
    {
        m_engine.Execute("CREATE TABLE Parent (Id INT PRIMARY KEY)");
        m_engine.Execute($"CREATE TABLE Child (Id INT PRIMARY KEY REFERENCES Parent(Id) {action})");
        m_engine.Execute($"CREATE TABLE Grandchild (Id INT PRIMARY KEY, ChildId INT REFERENCES Child(Id) {action})");
        m_engine.Execute("INSERT INTO Parent VALUES (1), (2)");
        m_engine.Execute("INSERT INTO Child VALUES (1), (2)");
        m_engine.Execute("INSERT INTO Grandchild VALUES (10, 1), (20, 2)");
    }

    private void MakeLog()
    {
        m_engine.Execute("CREATE TABLE Log (Id BIGINT PRIMARY KEY AUTOINCREMENT, Note VARCHAR(50))");
    }

    private void MakeDefaults(int defaultKey)
    {
        m_engine.Execute("CREATE TABLE Parent (Id INT PRIMARY KEY)");
        m_engine.Execute($"CREATE TABLE Child (Id INT PRIMARY KEY, P INT DEFAULT {defaultKey} REFERENCES Parent(Id) ON DELETE SET DEFAULT ON UPDATE SET DEFAULT)");
        m_engine.Execute("INSERT INTO Parent VALUES (1), (2)");
        m_engine.Execute("INSERT INTO Child VALUES (1, 2)");
    }

    private void MakeReplaced(string action)
    {
        m_engine.Execute("CREATE TABLE Parent (Id INT PRIMARY KEY, Code INT UNIQUE)");
        m_engine.Execute($"CREATE TABLE Child (Id INT PRIMARY KEY, P INT REFERENCES Parent(Id) {action})");
        m_engine.Execute("INSERT INTO Parent VALUES (1, 10), (2, 20)");
        m_engine.Execute("INSERT INTO Child VALUES (1, 1), (2, 2)");
    }

    /// <summary>
    /// The rows a query gives, a blank between them, a comma between the columns, a dash for NULL.
    /// </summary>
    private string Rows(string sql) =>
        string.Join(" ", m_engine.Query(sql).Select(row =>
            string.Join(",", Enumerable.Range(0, row.ColumnCount).Select(i => row[i].IsNull ? "-" : row[i].AsString()))));

    #endregion
}
