namespace OutWit.Database.Tests.AuditVerification;

/// <summary>
/// Renaming or dropping a column left expressions that still named it, and the table stopped working.
/// </summary>
/// <remarks>
/// <para>
/// Found 2026-07-31 while auditing phase 8, and <b>measured against <c>main</c> at 8.0.0 to be
/// pre-existing</b> - both behave identically there. Mended after 15.1.0: a rename is carried to
/// everything in the catalogue that says the old name, and a dropped column takes its conditions with
/// it. The rest of it is in <c>WitSqlEngineRenameTests</c>.
/// </para>
/// <para>
/// Storing expressions as trees rather than as text neither caused this nor fixes it - the tree
/// names the old column exactly as the text did. It does make the fix cheaper, since a rename can
/// walk the tree and rewrite the reference instead of doing surgery on SQL text, which is what
/// SQLite has to do.
/// </para>
/// </remarks>
[TestFixture]
[Category("AuditVerification")]
public sealed class ColumnRenameAndDropFindingsTests : WitSqlEngineTestsBase
{
    #region RENAME COLUMN

    [Test]
    public void RenamedColumnKeepsItsCheckWorkingTest()
    {
        m_engine.Execute("CREATE TABLE T (Id INT PRIMARY KEY, Age INT CHECK (Age >= 0))");
        m_engine.Execute("ALTER TABLE T RENAME COLUMN Age TO Years");

        m_engine.Execute("INSERT INTO T (Id, Years) VALUES (1, 5)");

        Assert.That(m_engine.Query("SELECT Years FROM T WHERE Id = 1")[0][0].AsInt64(), Is.EqualTo(5),
            "a renamed column must still be writable");
    }

    #endregion

    #region DROP COLUMN

    [Test]
    public void DroppedColumnTakesTheChecksThatNeedItTest()
    {
        m_engine.Execute("CREATE TABLE U (Id INT PRIMARY KEY, A INT, B INT, CHECK (A > 0))");
        m_engine.Execute("ALTER TABLE U DROP COLUMN A");

        m_engine.Execute("INSERT INTO U (Id, B) VALUES (1, 1)");

        Assert.That(m_engine.Query("SELECT B FROM U WHERE Id = 1")[0][0].AsInt64(), Is.EqualTo(1),
            "a table must still be writable after a column it no longer has is dropped");
    }

    #endregion
}
