namespace OutWit.Database.Tests;

/// <summary>
/// DROP CONSTRAINT takes the constraint it names and leaves the others, also those over the same columns.
/// </summary>
/// <remarks>
/// In 15.1.0 and before every unique index over the columns of a dropped UNIQUE went with it, so that
/// another UNIQUE, or a unique index the user had created, no longer refused a duplicate.
/// </remarks>
[TestFixture]
public sealed class WitSqlEngineDroppedConstraintTests : WitSqlEngineTestsBase
{
    #region Unique Tests

    [TestCase("Email VARCHAR(50) UNIQUE, CONSTRAINT U UNIQUE (Email)", "", TestName = "At the column")]
    [TestCase("Email VARCHAR(50), UNIQUE (Email), CONSTRAINT U UNIQUE (Email)", "", TestName = "Without a name")]
    [TestCase("Email VARCHAR(50), CONSTRAINT V UNIQUE (Email), CONSTRAINT U UNIQUE (Email)", "", TestName = "With another name")]
    [TestCase("Email VARCHAR(50) UNIQUE", "ALTER TABLE T ADD CONSTRAINT U UNIQUE (Email)", TestName = "Added to the column's own")]
    [TestCase("Email VARCHAR(50), UNIQUE (Email)", "ALTER TABLE T ADD CONSTRAINT U UNIQUE (Email)", TestName = "Added to one without a name")]
    [TestCase("Email VARCHAR(50), CONSTRAINT U UNIQUE (Email)", "ALTER TABLE T ADD CONSTRAINT V UNIQUE (Email)", TestName = "The added one stays")]
    [TestCase("Email VARCHAR(50), CONSTRAINT U UNIQUE (Email)", "CREATE UNIQUE INDEX MyIndex ON T (Email)", TestName = "An index of the user")]
    [TestCase("Email VARCHAR(50)", "CREATE UNIQUE INDEX MyIndex ON T (Email)|ALTER TABLE T ADD CONSTRAINT U UNIQUE (Email)", TestName = "Added to an index of the user")]
    [TestCase("Email VARCHAR(50), N INT DEFAULT 1, UNIQUE (Email, N), CONSTRAINT U UNIQUE (Email, N)", "", TestName = "Two columns")]
    public void AnotherUniqueOverTheSameColumnsStaysTest(string columns, string then)
    {
        Make(columns, then);

        m_engine.Execute("ALTER TABLE T DROP CONSTRAINT U");

        m_engine.Execute("INSERT INTO T (Id, Email) VALUES (1, 'a')");
        Assert.Throws<InvalidOperationException>(() => m_engine.Execute("INSERT INTO T (Id, Email) VALUES (2, 'a')"));
        Assert.Throws<InvalidOperationException>(() => m_engine.Execute("INSERT INTO T (Id, Email) VALUES (3, 'b'), (4, 'b')"));
    }

    [TestCase("Email VARCHAR(50), CONSTRAINT U UNIQUE (Email)", "", "U")]
    [TestCase("Email VARCHAR(50), CONSTRAINT U UNIQUE (Email)", "ALTER TABLE T ADD CONSTRAINT V UNIQUE (Email)", "U V")]
    [TestCase("Email VARCHAR(50), CONSTRAINT U UNIQUE (Email)", "ALTER TABLE T ADD CONSTRAINT V UNIQUE (Email)", "V U")]
    [TestCase("Email VARCHAR(50), CONSTRAINT U UNIQUE (Email), CONSTRAINT V UNIQUE (Email)", "", "U V")]
    [TestCase("Email VARCHAR(50)", "ALTER TABLE T ADD CONSTRAINT U UNIQUE (Email)|ALTER TABLE T ADD CONSTRAINT V UNIQUE (Email)", "V U")]
    public void WhenTheLastOneGoesADuplicateIsTakenTest(string columns, string then, string dropped)
    {
        Make(columns, then);

        foreach (var name in dropped.Split(' '))
            m_engine.Execute($"ALTER TABLE T DROP CONSTRAINT {name}");

        m_engine.Execute("INSERT INTO T (Id, Email) VALUES (1, 'a'), (2, 'a')");

        Assert.That(m_engine.ExecuteScalar("SELECT COUNT(*) FROM T").AsInt64(), Is.EqualTo(2));
    }

    [Test]
    public void TheIndexOfARenamedTableGoesWithItsConstraintTest()
    {
        Make("Email VARCHAR(50)", "ALTER TABLE T ADD CONSTRAINT U UNIQUE (Email)|ALTER TABLE T RENAME TO R");

        m_engine.Execute("ALTER TABLE R DROP CONSTRAINT U");
        m_engine.Execute("INSERT INTO R (Id, Email) VALUES (1, 'a'), (2, 'a')");

        Assert.That(m_engine.GetTableIndexes("R").Any(index => index.IsUnique && !index.IsPrimaryKey), Is.False);
    }

    #endregion

    #region Foreign Key Tests

    [Test]
    public void TheForeignKeyOfTheSameColumnToAnotherTableStaysTest()
    {
        m_engine.Execute("CREATE TABLE P (Id INT PRIMARY KEY)");
        m_engine.Execute("CREATE TABLE Q (Id INT PRIMARY KEY)");
        m_engine.Execute("CREATE TABLE T (Id INT PRIMARY KEY, A INT, FOREIGN KEY (A) REFERENCES P(Id))");
        m_engine.Execute("ALTER TABLE T ADD CONSTRAINT F FOREIGN KEY (A) REFERENCES Q(Id)");
        m_engine.Execute("INSERT INTO P VALUES (1)");

        m_engine.Execute("ALTER TABLE T DROP CONSTRAINT F");

        m_engine.Execute("INSERT INTO T VALUES (1, 1)");
        Assert.Throws<InvalidOperationException>(() => m_engine.Execute("INSERT INTO T VALUES (2, 5)"));
    }

    #endregion

    #region Tools

    private void Make(string columns, string then)
    {
        m_engine.Execute($"CREATE TABLE T (Id INT PRIMARY KEY, {columns})");

        foreach (var sql in then.Split('|', StringSplitOptions.RemoveEmptyEntries))
            m_engine.Execute(sql);
    }

    #endregion
}
