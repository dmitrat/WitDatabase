using System.Data;
using NUnit.Framework;

namespace OutWit.Database.AdoNet.Tests.DataReader;

/// <summary>
/// The types a reader gives for columns that are worked out, and the <see cref="DataTable"/> made of them.
/// </summary>
[TestFixture]
public sealed class WitDbDataReaderExpressionTypeTests
{
    #region Fields

    private WitDbConnection m_connection = null!;

    #endregion

    #region Initialization

    [SetUp]
    public void Setup()
    {
        m_connection = new WitDbConnection("Data Source=:memory:");
        m_connection.Open();
    }

    [TearDown]
    public void TearDown()
    {
        m_connection.Dispose();
    }

    #endregion

    #region Tests

    [TestCase("MOD(7, 2)", typeof(long), 1L)]
    [TestCase("LOG2(8)", typeof(double), 3.0)]
    [TestCase("COALESCE(NULL, 5)", typeof(long), 5L)]
    [TestCase("CASE WHEN 1 = 2 THEN NULL ELSE 'a' END", typeof(string), "a")]
    [TestCase("CASE WHEN 1 = 2 THEN 1 ELSE CAST(2.5 AS DOUBLE) END", typeof(double), 2.5)]
    [TestCase("5 & 4", typeof(long), 4L)]
    [TestCase("'x.txt' GLOB '*.txt'", typeof(bool), true)]
    public void ADataTableHoldsTheValueInItsOwnTypeTest(string expression, Type type, object value)
    {
        var table = Load($"SELECT {expression} AS Answer");

        Assert.That(table.Columns[0].DataType, Is.EqualTo(type));
        Assert.That(table.Rows[0][0], Is.EqualTo(value));
    }

    /// <summary>
    /// The type of such a column was <see cref="DBNull"/>, and a table has none: "Invalid storage type".
    /// </summary>
    [Test]
    public void AColumnOfNothingButNullIsLoadedTest()
    {
        var table = Load("SELECT NULL AS Answer UNION ALL SELECT NULL");

        Assert.That(table.Rows, Has.Count.EqualTo(2));
        Assert.That(table.Rows[0][0], Is.EqualTo(DBNull.Value));
    }

    #endregion

    #region Tools

    private DataTable Load(string sql)
    {
        using var command = m_connection.CreateCommand();
        command.CommandText = sql;

        using var reader = command.ExecuteReader();

        var table = new DataTable();
        table.Load(reader);

        return table;
    }

    #endregion
}
