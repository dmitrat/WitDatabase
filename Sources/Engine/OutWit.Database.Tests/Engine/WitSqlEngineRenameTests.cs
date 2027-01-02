namespace OutWit.Database.Tests;

/// <summary>
/// A new name of a table or a column reaches everything that says the old one.
/// </summary>
/// <remarks>
/// In 15.1.0 and before a renamed table lost its triggers and the protection of the rows that refer to
/// it, and a table whose key column or foreign key column was renamed took no more rows.
/// </remarks>
[TestFixture]
public sealed class WitSqlEngineRenameTests : WitSqlEngineTestsBase
{
    #region Setup

    public override void Setup()
    {
        base.Setup();

        Run("CREATE TABLE P (Id INT PRIMARY KEY, E VARCHAR(20) UNIQUE, N INT CHECK (N > 0), D AS (N * 2) STORED, CHECK (P.N < 100))",
            "CREATE INDEX IxN ON P (N)",
            "CREATE INDEX IxPart ON P (E) WHERE N > 10",
            "CREATE INDEX IxExpr ON P ((N + 1))",
            "CREATE TABLE C (Id INT PRIMARY KEY, R INT REFERENCES P(Id) ON DELETE CASCADE, F INT, "
            + "CONSTRAINT FkF FOREIGN KEY (F) REFERENCES P(Id), UNIQUE (R, F))",
            "CREATE TABLE Seen (S VARCHAR(40))",
            "INSERT INTO P (Id, E, N) VALUES (1, 'a', 1), (2, 'b', 20)",
            "INSERT INTO C VALUES (1, 1, 2)");
    }

    #endregion

    #region Column Tests

    [Test]
    public void ARenamedKeyColumnStaysTheKeyTest()
    {
        Run("ALTER TABLE P RENAME COLUMN Id TO Nr");

        Assert.Multiple(() =>
        {
            Refused("INSERT INTO P (Nr, E, N) VALUES (1, 'c', 3)");
            Refused("INSERT INTO C VALUES (2, 77, 1)");
            Refused("DELETE FROM P WHERE Nr = 2");
        });

        Run("INSERT INTO P (Nr, E, N) VALUES (3, 'c', 3)",
            "INSERT INTO C VALUES (2, 3, 3)",
            "DELETE FROM C WHERE Id = 2",
            "DELETE FROM P WHERE Nr = 3",
            "DELETE FROM C",
            "INSERT INTO C VALUES (3, 1, 2)",
            "UPDATE C SET F = 1",
            "DELETE FROM P WHERE Nr = 2");

        Assert.That(Rows("SELECT Nr, E, N, D FROM P"), Is.EqualTo("1,a,1,2"));
    }

    [Test]
    public void ARenamedColumnKeepsItsRulesAndItsIndexesTest()
    {
        Run("ALTER TABLE P RENAME COLUMN N TO M", "ALTER TABLE P RENAME COLUMN E TO Mail");

        Assert.Multiple(() =>
        {
            Refused("INSERT INTO P (Id, Mail, M) VALUES (3, 'c', 0)");
            Refused("INSERT INTO P (Id, Mail, M) VALUES (3, 'c', 100)");
            Refused("INSERT INTO P (Id, Mail, M) VALUES (3, 'a', 3)");
        });

        Run("INSERT INTO P (Id, Mail, M) VALUES (3, 'c', 30)", "UPDATE P SET M = 31 WHERE M = 30");

        for (int i = 4; i < 80; i++)
            Run($"INSERT INTO P (Id, Mail, M) VALUES ({i}, 'm{i}', 50)");

        Assert.Multiple(() =>
        {
            Assert.That(Rows("SELECT Id, Mail, M, D FROM P WHERE M = 31"), Is.EqualTo("3,c,31,62"));
            Assert.That(Rows("SELECT Id FROM P WHERE M + 1 = 32"), Is.EqualTo("3"));
            Assert.That(Rows("SELECT Id FROM P WHERE Mail = 'c' AND M > 10"), Is.EqualTo("3"));
        });

        AssertIndexIsSound("IxN", "P", "M", 79);
    }

    [Test]
    public void ARenamedForeignKeyColumnStaysOneTest()
    {
        Run("ALTER TABLE C RENAME COLUMN R TO Parent", "ALTER TABLE C RENAME COLUMN F TO Friend");

        Assert.Multiple(() =>
        {
            Refused("INSERT INTO C VALUES (2, 9, 1)");
            Refused("INSERT INTO C VALUES (2, 1, 9)");
            Refused("INSERT INTO C VALUES (2, 1, 2)");
            Refused("DELETE FROM P WHERE Id = 2");
        });

        Run("DELETE FROM P WHERE Id = 1");

        Assert.That(Rows("SELECT Id, Parent, Friend FROM C"), Is.Empty);

        Run("ALTER TABLE C DROP CONSTRAINT FkF", "INSERT INTO C VALUES (2, 2, 9)");
    }

    [Test]
    public void AGeneratedKeyGoesOnUnderItsNewNameTest()
    {
        Run("CREATE TABLE G (Id BIGINT PRIMARY KEY AUTOINCREMENT, N INT)",
            "INSERT INTO G (N) VALUES (1), (2)",
            "ALTER TABLE G RENAME COLUMN Id TO Nr",
            "INSERT INTO G (N) VALUES (3)");

        Assert.That(Rows("SELECT Nr, N FROM G WHERE Nr = 3"), Is.EqualTo("3,3"));
    }

    [TestCase("ALTER TABLE P RENAME COLUMN Nope TO X", "'Nope' not found")]
    [TestCase("ALTER TABLE P RENAME COLUMN N TO E", "'E' already exists")]
    [TestCase("ALTER TABLE P RENAME COLUMN N TO id", "'id' already exists")]
    public void ANameThatIsNotThereOrIsTakenIsRefusedTest(string sql, string reason)
    {
        Assert.That(() => m_engine.Execute(sql), Throws.InvalidOperationException.With.Message.Contains(reason));
        Assert.That(Rows("SELECT Id, E, N FROM P WHERE Id = 1"), Is.EqualTo("1,a,1"));
    }

    [Test]
    public void AColumnMayGetItsNameInOtherLettersTest()
    {
        Run("ALTER TABLE P RENAME COLUMN Id TO ID", "INSERT INTO P (Id, E, N) VALUES (3, 'c', 3)");

        Assert.That(m_engine.Catalog.GetTable("P")!.Columns[0].Name, Is.EqualTo("ID"));
    }

    #endregion

    #region Table Tests

    [Test]
    public void TheRowsThatReferToARenamedTableAreGuardedTest()
    {
        Run("ALTER TABLE P RENAME TO Q");

        Assert.Multiple(() =>
        {
            Refused("INSERT INTO C VALUES (2, 9, 1)");
            Refused("DELETE FROM Q WHERE Id = 2");
            Refused("INSERT INTO Q (Id, E, N) VALUES (3, 'c', 100)");
        });

        Run("INSERT INTO C VALUES (2, 2, 2)", "DELETE FROM Q WHERE Id = 1");

        Assert.That(Rows("SELECT Id FROM C"), Is.EqualTo("2"));
    }

    [Test]
    public void ATableThatRefersToItselfGoesOnTest()
    {
        Run("CREATE TABLE Tree (Id INT PRIMARY KEY, Up INT REFERENCES Tree(Id))",
            "INSERT INTO Tree VALUES (1, NULL), (2, 1)",
            "ALTER TABLE Tree RENAME TO Wood",
            "ALTER TABLE Wood RENAME COLUMN Id TO Nr",
            "INSERT INTO Wood VALUES (3, 2)");

        Assert.Multiple(() =>
        {
            Refused("INSERT INTO Wood VALUES (4, 9)");
            Refused("DELETE FROM Wood WHERE Nr = 2");
        });
    }

    #endregion

    #region Trigger Tests

    [Test]
    public void TheTriggersOfARenamedTableFireTest()
    {
        Run("CREATE TRIGGER Ins AFTER INSERT ON P FOR EACH ROW WHEN (NEW.N > 2) BEGIN INSERT INTO Seen VALUES ('i' || NEW.E); END",
            "CREATE TRIGGER Own AFTER INSERT ON P FOR EACH ROW BEGIN UPDATE P SET N = P.N + 1 WHERE P.Id = NEW.Id; END",
            "ALTER TABLE P RENAME TO Q",
            "INSERT INTO Q (Id, E, N) VALUES (3, 'c', 3)");

        Assert.Multiple(() =>
        {
            Assert.That(Rows("SELECT S FROM Seen"), Is.EqualTo("ic"));
            Assert.That(Rows("SELECT N FROM Q WHERE Id = 3"), Is.EqualTo("4"));
        });
    }

    [Test]
    public void TheTriggersOfATableFollowItsColumnsTest()
    {
        Run("CREATE TRIGGER Upd AFTER UPDATE OF N ON P FOR EACH ROW WHEN (NEW.N <> OLD.N) "
            + "BEGIN INSERT INTO Seen SELECT E || '-' || OLD.N || '-' || NEW.N FROM P WHERE N = NEW.N; END",
            "CREATE TRIGGER Own AFTER INSERT ON P FOR EACH ROW BEGIN UPDATE P SET N = N + 1 WHERE Id = NEW.Id; END",
            "ALTER TABLE P RENAME COLUMN N TO M",
            "ALTER TABLE P RENAME COLUMN Id TO Nr",
            "INSERT INTO P (Nr, E, M) VALUES (3, 'c', 3)",
            "UPDATE P SET E = 'd' WHERE Nr = 3");

        Assert.That(Rows("SELECT S FROM Seen"), Is.EqualTo("c-3-4"));
    }

    [Test]
    public void ATriggerThatWritesARenamedTableDoesSoTest()
    {
        Run("CREATE TABLE Notes (Id INT PRIMARY KEY, E VARCHAR(20))",
            "CREATE TRIGGER Ins AFTER INSERT ON Notes FOR EACH ROW BEGIN INSERT INTO P (Id, E, N) VALUES (NEW.Id, NEW.E, 5) "
            + "ON CONFLICT (Id) DO UPDATE SET N = N + 1, E = EXCLUDED.E; END",
            "ALTER TABLE P RENAME COLUMN E TO Mail",
            "ALTER TABLE P RENAME COLUMN Id TO Nr",
            "ALTER TABLE P RENAME TO Q",
            "INSERT INTO Notes VALUES (2, 'x'), (3, 'y')");

        Assert.That(Rows("SELECT Nr, Mail, N FROM Q WHERE Nr > 1 ORDER BY Nr"), Is.EqualTo("2,x,21 3,y,5"));
    }

    #endregion

    #region View and Procedure Tests

    [TestCase("SELECT N FROM P ORDER BY N")]
    [TestCase("SELECT P.N FROM P ORDER BY P.N")]
    [TestCase("SELECT x.N FROM P AS x WHERE x.N > 0 ORDER BY N")]
    [TestCase("SELECT N FROM (SELECT N FROM P) AS q ORDER BY q.N")]
    [TestCase("WITH w AS (SELECT Id, N FROM P) SELECT w.N FROM w ORDER BY N")]
    [TestCase("SELECT N FROM P WHERE Id = 1 UNION ALL SELECT N FROM P WHERE Id = 2 ORDER BY N")]
    [TestCase("SELECT MAX(N) AS N FROM P GROUP BY N HAVING MAX(N) > 0 ORDER BY N")]
    [TestCase("SELECT p.N FROM P AS p JOIN C ON C.R = p.Id OR C.F = p.Id ORDER BY p.N")]
    [TestCase("SELECT a.N FROM P AS a WHERE EXISTS (SELECT 1 FROM P AS b WHERE b.N = a.N) ORDER BY a.N")]
    [TestCase("SELECT N FROM P WHERE N IN (SELECT N FROM P) ORDER BY N")]
    [TestCase("SELECT CASE WHEN N > 0 THEN N ELSE 0 END AS N FROM P ORDER BY N")]
    public void AViewGivesTheSameUnderTheSameNamesTest(string query)
    {
        Run($"CREATE VIEW V AS {query}");

        Assert.That(Rows("SELECT N FROM V"), Is.EqualTo("1 20"), "the view answers to begin with");

        Run("ALTER TABLE P RENAME COLUMN N TO M");
        Assert.That(Rows("SELECT N FROM V"), Is.EqualTo("1 20"), "after the column has another name");

        Run("ALTER TABLE P RENAME COLUMN Id TO Nr", "ALTER TABLE P RENAME TO Q");
        Assert.That(Rows("SELECT N FROM V"), Is.EqualTo("1 20"), "after the table has another name");
    }

    [Test]
    public void AColumnOfAnotherTableKeepsItsNameTest()
    {
        Run("CREATE TABLE Other (N INT, Id INT)",
            "INSERT INTO Other VALUES (5, 1)",
            "CREATE VIEW V AS SELECT Other.N AS A, P.N AS B, (SELECT N FROM Other) AS C FROM Other JOIN P ON P.Id = Other.Id",
            "ALTER TABLE P RENAME COLUMN N TO M");

        Assert.That(Rows("SELECT A, B, C FROM V"), Is.EqualTo("5,1,5"));
    }

    [Test]
    public void AProcedureAndAMergeFollowTest()
    {
        Run("CREATE PROCEDURE Put(WhichId INT, NewN INT) AS BEGIN "
            + "UPDATE P SET N = NewN WHERE Id = WhichId; "
            + "MERGE INTO P AS t USING (SELECT 9 AS Id, 9 AS N) AS s ON t.Id = s.Id "
            + "WHEN MATCHED THEN UPDATE SET N = s.N + t.N WHEN NOT MATCHED THEN INSERT (Id, E, N) VALUES (s.Id, 'm', s.N); END",
            "ALTER TABLE P RENAME COLUMN N TO M",
            "ALTER TABLE P RENAME COLUMN Id TO Nr",
            "ALTER TABLE P RENAME TO Q",
            "CALL Put(1, 7)",
            "CALL Put(1, 8)");

        Assert.That(Rows("SELECT Nr, M FROM Q ORDER BY Nr"), Is.EqualTo("1,8 2,20 9,18"));
    }

    #endregion

    #region Rollback Tests

    [Test]
    public void ARenameThatIsTakenBackLeavesEverythingAsItWasTest()
    {
        Run("CREATE TRIGGER Ins AFTER INSERT ON P FOR EACH ROW BEGIN INSERT INTO Seen VALUES (NEW.E); END",
            "BEGIN TRANSACTION",
            "ALTER TABLE P RENAME COLUMN E TO Mail",
            "ALTER TABLE P RENAME TO Q",
            "INSERT INTO Q (Id, Mail, N) VALUES (3, 'gone', 3)",
            "ROLLBACK",
            "INSERT INTO P (Id, E, N) VALUES (3, 'c', 3)");

        Assert.Multiple(() =>
        {
            Assert.That(Rows("SELECT S FROM Seen"), Is.EqualTo("c"));
            Refused("INSERT INTO C VALUES (2, 9, 1)");
            Assert.That(() => Rows("SELECT Mail FROM P"), Throws.Exception);
        });
    }

    #endregion

    #region Drop Column Tests

    [TestCase("P", "N", "'D'")]
    [TestCase("P", "Id", "primary key")]
    public void AColumnThatIsNeededIsNotDroppedTest(string table, string column, string reason)
    {
        Assert.That(() => m_engine.Execute($"ALTER TABLE {table} DROP COLUMN {column}"),
            Throws.InvalidOperationException.With.Message.Contains(reason));

        // Nothing is gone: the indexes were dropped before the column was refused
        Assert.That(m_engine.GetPhysicalIndex("IxN"), Is.Not.Null);
    }

    [Test]
    public void AColumnAForeignKeyRefersToIsNotDroppedTest()
    {
        Run("CREATE TABLE K (Id INT PRIMARY KEY, Code INT UNIQUE)", "CREATE TABLE L (Code INT REFERENCES K(Code))");

        Assert.That(() => m_engine.Execute("ALTER TABLE K DROP COLUMN Code"),
            Throws.InvalidOperationException.With.Message.Contains("'L'"));

        Run("ALTER TABLE L DROP COLUMN Code", "INSERT INTO K VALUES (1, 1)");
    }

    [Test]
    public void ADroppedColumnTakesWhatIsBuiltOnItTest()
    {
        Run("CREATE TABLE U (Id INT PRIMARY KEY, A INT, B INT CHECK (B > A), CONSTRAINT Small CHECK (A < 10), UNIQUE (A, B))",
            "CREATE INDEX IxB ON U (B) WHERE A > 0",
            "INSERT INTO U VALUES (1, 1, 2)",
            "ALTER TABLE U DROP COLUMN A",
            "INSERT INTO U VALUES (2, 2)");

        Assert.Multiple(() =>
        {
            Assert.That(Rows("SELECT Id, B FROM U ORDER BY Id"), Is.EqualTo("1,2 2,2"));
            Assert.That(m_engine.GetPhysicalIndex("IxB"), Is.Null);
        });
    }

    #endregion

    #region Tools

    private void Run(params string[] statements)
    {
        foreach (var statement in statements)
            m_engine.Execute(statement);
    }

    private void Refused(string sql)
    {
        Assert.That(() => m_engine.Execute(sql), Throws.Exception, sql);
    }

    private void AssertIndexIsSound(string index, string table, string column, int rows)
    {
        Assert.That(m_engine.Catalog.GetIndex(index)!.Columns, Is.EqualTo(new[] { column }));
        Assert.That(Rows($"SELECT COUNT(*) FROM {table} WHERE {column} > 0"), Is.EqualTo(rows.ToString()));
    }

    private string Rows(string sql)
    {
        return string.Join(" ", m_engine.Query(sql)
            .Select(row => string.Join(",", row.Values.Select(value => value.IsNull ? "-" : value.AsString()))));
    }

    #endregion
}
