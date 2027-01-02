namespace OutWit.Database.Tests;

/// <summary>
/// A statement that names a column the table does not have, or gives a value no column, is refused.
/// </summary>
/// <remarks>
/// In 15.1.0 and before the name was passed over and the value dropped: an UPDATE with a misspelled
/// column changed nothing and reported the rows it had changed.
/// </remarks>
[TestFixture]
public sealed class WitSqlEngineUnknownNameTests : WitSqlEngineTestsBase
{
    #region Setup

    public override void Setup()
    {
        base.Setup();

        m_engine.Execute("CREATE TABLE T (Id INT PRIMARY KEY, N INT DEFAULT 9, Twice AS (N * 2) STORED, V ROWVERSION)");
        m_engine.Execute("CREATE TABLE S (Id INT, A INT)");
        m_engine.Execute("INSERT INTO T (Id, N) VALUES (1, 1)");
        m_engine.Execute("INSERT INTO S VALUES (2, 20), (3, 30)");
    }

    #endregion

    #region Refusal Tests

    [TestCase("INSERT INTO T (Id, Nope) VALUES (5, 1)", "'Nope' not found in table 'T'")]
    [TestCase("INSERT INTO T (Id, Nope) SELECT Id, A FROM S", "'Nope' not found in table 'T'")]
    [TestCase("INSERT INTO T (Id, Nope) SELECT Id, A FROM S WHERE Id > 100", "'Nope' not found in table 'T'")]
    [TestCase("INSERT INTO T (Id, Id) VALUES (5, 6)", "named twice")]
    [TestCase("INSERT INTO T (Id, N) VALUES (5)", "names 2 column(s) and gives 1 value(s)")]
    [TestCase("INSERT INTO T (Id, N) VALUES (5, 5), (6, 6, 6)", "names 2 column(s) and gives 3 value(s)")]
    [TestCase("INSERT INTO T (Id, N) SELECT Id FROM S", "names 2 column(s) and gives 1 value(s)")]
    [TestCase("INSERT INTO T (Id) SELECT * FROM S", "names 1 column(s) and gives 2 value(s)")]
    [TestCase("INSERT INTO T VALUES (5, 5, 5)", "gives 3 value(s), and the table takes 2")]
    [TestCase("INSERT INTO T SELECT Id, A, A FROM S", "gives 3 value(s), and the table takes 2")]
    [TestCase("INSERT INTO T (Id, Twice) VALUES (5, 1)", "computed column 'Twice'")]
    [TestCase("INSERT INTO T (Id, V) VALUES (5, 1)", "ROWVERSION column 'V'")]
    [TestCase("INSERT INTO T (Id, N) VALUES (1, 1) ON CONFLICT (Nope) DO NOTHING", "'Nope' not found in table 'T'")]
    [TestCase("INSERT INTO T (Id, N) VALUES (1, 1) ON CONFLICT (Id) DO UPDATE SET Nope = 1", "'Nope' not found in table 'T'")]
    [TestCase("UPDATE T SET Nope = 1", "'Nope' not found in table 'T'")]
    [TestCase("UPDATE T SET N = 5, Nope = 1 WHERE Id = 1", "'Nope' not found in table 'T'")]
    [TestCase("UPDATE T SET Nope = 1 WHERE Id = 100", "'Nope' not found in table 'T'")]
    [TestCase("MERGE INTO T USING S ON T.Id = S.Id WHEN MATCHED THEN UPDATE SET Nope = 1", "'Nope' not found in table 'T'")]
    [TestCase("MERGE INTO T USING S ON T.Id = S.Id WHEN NOT MATCHED THEN INSERT (Id, Nope) VALUES (S.Id, 1)", "'Nope' not found in table 'T'")]
    [TestCase("MERGE INTO T USING S ON T.Id = S.Id WHEN NOT MATCHED THEN INSERT (Id, N) VALUES (S.Id)", "names 2 column(s) and gives 1 value(s)")]
    public void AMistakeIsRefusedAndNothingIsWrittenTest(string sql, string reason)
    {
        var refusal = Assert.Throws<InvalidOperationException>(() => m_engine.Execute(sql));

        Assert.Multiple(() =>
        {
            Assert.That(refusal!.Message, Does.Contain(reason));
            Assert.That(Rows("SELECT Id, N FROM T"), Is.EqualTo("1,1"));
        });
    }

    [TestCase("CREATE TABLE X (A INT, B INT, a INT)", "named twice")]
    [TestCase("CREATE TABLE X (A INT, PRIMARY KEY (Nope))", "'Nope' not found in table 'X'")]
    [TestCase("CREATE TABLE X (A INT, UNIQUE (A, Nope))", "'Nope' not found in table 'X'")]
    [TestCase("CREATE TABLE X (A INT, FOREIGN KEY (Nope) REFERENCES T(Id))", "'Nope' not found in table 'X'")]
    [TestCase("CREATE INDEX X ON T (Nope)", "'Nope' not found in table 'T'")]
    [TestCase("CREATE INDEX X ON T (N) INCLUDE (Nope)", "'Nope' not found in table 'T'")]
    [TestCase("ALTER TABLE T ADD CONSTRAINT X UNIQUE (Nope)", "'Nope' not found in table 'T'")]
    [TestCase("ALTER TABLE T ALTER COLUMN Nope SET DEFAULT 5", "'Nope' not found in table 'T'")]
    [TestCase("CREATE TRIGGER X AFTER UPDATE OF Nope ON T FOR EACH ROW BEGIN DELETE FROM S; END", "'Nope' not found in table 'T'")]
    [TestCase("ALTER TABLE T ADD CONSTRAINT X FOREIGN KEY (Nope) REFERENCES S(Id)", "'Nope' not found in table 'T'")]
    public void ADefinitionThatNamesNoColumnIsRefusedTest(string sql, string reason)
    {
        var refusal = Assert.Throws<InvalidOperationException>(() => m_engine.Execute(sql));

        Assert.Multiple(() =>
        {
            Assert.That(refusal!.Message, Does.Contain(reason));
            Assert.That(m_engine.GetAllTableNames(), Is.EquivalentTo(new[] { "T", "S" }));
            Assert.That(m_engine.GetPhysicalIndex("X"), Is.Null);
        });
    }

    #endregion

    #region Acceptance Tests

    [TestCase("INSERT INTO T VALUES (5)", "5,9")]
    [TestCase("INSERT INTO T VALUES (5, 7)", "5,7")]
    [TestCase("INSERT INTO T (n, id) VALUES (7, 5)", "5,7")]
    [TestCase("INSERT INTO T SELECT * FROM S WHERE Id = 2", "2,20")]
    [TestCase("INSERT INTO T SELECT S.* FROM S WHERE Id = 2", "2,20")]
    [TestCase("INSERT INTO T SELECT a.Id, b.A FROM S a JOIN S b ON a.Id = b.Id WHERE a.Id = 2", "2,20")]
    [TestCase("INSERT INTO T SELECT * FROM (SELECT Id, A FROM S) AS q WHERE Id = 2", "2,20")]
    [TestCase("INSERT INTO T (Id) SELECT MAX(Id) FROM S", "3,9")]
    public void AStatementWithoutAMistakeIsCarriedOutTest(string sql, string row)
    {
        m_engine.Execute(sql);

        Assert.That(Rows("SELECT Id, N FROM T WHERE Id <> 1"), Is.EqualTo(row));
    }

    [Test]
    public void AStarOverAJoinGivesTheColumnsOfBothSidesTest()
    {
        m_engine.Execute("CREATE TABLE Wide (A INT, B INT, C INT, D INT)");
        m_engine.Execute("INSERT INTO Wide SELECT * FROM S a JOIN S b ON a.Id = b.Id WHERE a.Id = 2");

        Assert.Multiple(() =>
        {
            Assert.That(Rows("SELECT A, B, C, D FROM Wide"), Is.EqualTo("2,20,2,20"));
            Assert.Throws<InvalidOperationException>(() => m_engine.Execute("INSERT INTO T SELECT * FROM S a JOIN S b ON a.Id = b.Id"));
        });
    }

    #endregion

    #region Tools

    private string Rows(string sql)
    {
        return string.Join(" ", m_engine.Query(sql)
            .Select(row => string.Join(",", row.Values.Select(value => value.IsNull ? "-" : value.AsString()))));
    }

    #endregion
}
