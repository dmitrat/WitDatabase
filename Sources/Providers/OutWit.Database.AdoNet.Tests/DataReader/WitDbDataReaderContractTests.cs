using System.Data;
using NUnit.Framework;

namespace OutWit.Database.AdoNet.Tests.DataReader;

/// <summary>
/// What code written for any ADO.NET provider counts on in a reader: how reading a value in parts ends,
/// and what <see cref="WitDbDataReader.RecordsAffected"/> says of a query, of a change, and after Close.
/// </summary>
[TestFixture]
public class WitDbDataReaderContractTests
{
    #region Fields

    private WitDbConnection m_connection = null!;

    #endregion

    #region Setup/TearDown

    [SetUp]
    public void Setup()
    {
        m_connection = new WitDbConnection("Data Source=:memory:");
        m_connection.Open();

        Execute("CREATE TABLE Test (Id INT PRIMARY KEY, Name VARCHAR(100), Data BLOB)");
        Execute("INSERT INTO Test VALUES (1, 'First', X'0102030405')");
        Execute("INSERT INTO Test VALUES (2, 'Second', X'0A0B')");
    }

    [TearDown]
    public void TearDown()
    {
        m_connection.Dispose();
    }

    #endregion

    #region Reading in Parts Tests

    [TestCase(5L)]
    [TestCase(6L)]
    [TestCase(1000L)]
    [TestCase(4294967296L)]
    public void GetBytesReturnsZeroFromTheEndOnTest(long offset)
    {
        using var command = CreateCommand("SELECT Data FROM Test WHERE Id = 1");
        using var reader = command.ExecuteReader();
        reader.Read();
        var buffer = new byte[4];

        Assert.That(reader.GetBytes(0, offset, buffer, 0, buffer.Length), Is.Zero);
        Assert.That(buffer, Is.All.Zero);
    }

    [TestCase(5L)]
    [TestCase(6L)]
    [TestCase(1000L)]
    [TestCase(4294967296L)]
    public void GetCharsReturnsZeroFromTheEndOnTest(long offset)
    {
        using var command = CreateCommand("SELECT Name FROM Test WHERE Id = 1");
        using var reader = command.ExecuteReader();
        reader.Read();
        var buffer = new char[4];

        Assert.That(reader.GetChars(0, offset, buffer, 0, buffer.Length), Is.Zero);
        Assert.That(buffer, Is.All.EqualTo('\0'));
    }

    [Test]
    public void GetBytesStillReturnsTheRestOfTheValueTest()
    {
        using var command = CreateCommand("SELECT Data FROM Test WHERE Id = 1");
        using var reader = command.ExecuteReader();
        reader.Read();
        var buffer = new byte[6];

        Assert.That(reader.GetBytes(0, 3, buffer, 1, 5), Is.EqualTo(2));
        Assert.That(buffer, Is.EqualTo(new byte[] { 0, 4, 5, 0, 0, 0 }));
    }

    [Test]
    public void GetCharsStillReturnsTheRestOfTheValueTest()
    {
        using var command = CreateCommand("SELECT Name FROM Test WHERE Id = 1");
        using var reader = command.ExecuteReader();
        reader.Read();
        var buffer = new char[6];

        Assert.That(reader.GetChars(0, 3, buffer, 1, 5), Is.EqualTo(2));
        Assert.That(buffer, Is.EqualTo(new[] { '\0', 's', 't', '\0', '\0', '\0' }));
    }

    #endregion

    #region Missing Column Tests

    [Test]
    public void IndexerByNameThrowsForUnknownColumnTest()
    {
        using var command = CreateCommand("SELECT Id FROM Test");
        using var reader = command.ExecuteReader();
        reader.Read();

        Assert.Throws<IndexOutOfRangeException>(() => _ = reader["Unknown"]);
    }

    #endregion

    #region RecordsAffected Tests

    [TestCase("SELECT * FROM Test")]
    [TestCase("SELECT * FROM Test WHERE Id = 1")]
    [TestCase("SELECT * FROM Test WHERE Id = 100")]
    [TestCase("SELECT COUNT(*) FROM Test")]
    [TestCase("SELECT 1")]
    [TestCase("EXPLAIN SELECT * FROM Test")]
    public void RecordsAffectedIsMinusOneForWhatOnlyReadsTest(string sql)
    {
        using var command = CreateCommand(sql);
        using var reader = command.ExecuteReader();

        Assert.That(reader.RecordsAffected, Is.EqualTo(-1));

        while (reader.Read())
        {
        }

        reader.Close();

        Assert.That(reader.RecordsAffected, Is.EqualTo(-1));
    }

    [TestCase("INSERT INTO Test VALUES (3, 'Third', NULL)", 1)]
    [TestCase("INSERT INTO Test VALUES (3, 'Third', NULL), (4, 'Fourth', NULL)", 2)]
    [TestCase("INSERT INTO Test VALUES (3, 'Third', NULL) RETURNING Id", 1)]
    [TestCase("UPDATE Test SET Name = 'Same'", 2)]
    [TestCase("UPDATE Test SET Name = 'Same' WHERE Id = 100", 0)]
    [TestCase("UPDATE Test SET Name = 'Same' WHERE Id = 100 RETURNING Id", 0)]
    [TestCase("UPDATE Test SET Name = 'Same' WHERE Name = 'Nobody' RETURNING Id", 0)]
    [TestCase("DELETE FROM Test WHERE Id = 2", 1)]
    [TestCase("DELETE FROM Test WHERE Name = 'Nobody' RETURNING Id", 0)]
    public void RecordsAffectedCountsTheChangedRowsAlsoAfterCloseTest(string sql, int expected)
    {
        using var command = CreateCommand(sql);
        using var reader = command.ExecuteReader();

        Assert.That(reader.RecordsAffected, Is.EqualTo(expected));

        reader.Close();

        Assert.That(reader.RecordsAffected, Is.EqualTo(expected));
    }

    #endregion

    #region Tools

    private WitDbCommand CreateCommand(string sql)
    {
        var command = m_connection.CreateCommand();
        command.CommandText = sql;
        return command;
    }

    private void Execute(string sql)
    {
        using var command = CreateCommand(sql);
        command.ExecuteNonQuery();
    }

    #endregion
}
