using System.Data;
using NUnit.Framework;

namespace OutWit.Database.AdoNet.Tests.DataAdapter;

/// <summary>
/// A data adapter notices that somebody else has changed or deleted its row by the count of changed rows,
/// and it asks the reader for that count after closing it, unless the command says that it returns nothing.
/// </summary>
[TestFixture]
public class WitDbDataAdapterConcurrencyTests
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

        Execute("CREATE TABLE Test (Id INT PRIMARY KEY, Name VARCHAR(100))");
        Execute("INSERT INTO Test VALUES (1, 'First')");
    }

    [TearDown]
    public void TearDown()
    {
        m_connection.Dispose();
    }

    #endregion

    #region Tests

    [TestCase(UpdateRowSource.None)]
    [TestCase(UpdateRowSource.Both)]
    public void UpdateOfAChangedRowIsSavedTest(UpdateRowSource source)
    {
        using var adapter = CreateAdapter(source);
        var table = new DataTable();
        adapter.Fill(table);
        table.Rows[0]["Name"] = "Mine";

        Assert.That(adapter.Update(table), Is.EqualTo(1));
        Assert.That(ReadName(), Is.EqualTo("Mine"));
    }

    [TestCase(UpdateRowSource.None)]
    [TestCase(UpdateRowSource.Both)]
    public void UpdateOfARowSomebodyElseDeletedThrowsTest(UpdateRowSource source)
    {
        using var adapter = CreateAdapter(source);
        var table = new DataTable();
        adapter.Fill(table);
        table.Rows[0]["Name"] = "Mine";

        Execute("DELETE FROM Test WHERE Id = 1");

        Assert.Throws<DBConcurrencyException>(() => adapter.Update(table));
    }

    [TestCase(UpdateRowSource.None)]
    [TestCase(UpdateRowSource.Both)]
    public void DeletionOfARowSomebodyElseDeletedThrowsTest(UpdateRowSource source)
    {
        using var adapter = CreateAdapter(source);
        var table = new DataTable();
        adapter.Fill(table);
        table.Rows[0].Delete();

        Execute("DELETE FROM Test WHERE Id = 1");

        Assert.Throws<DBConcurrencyException>(() => adapter.Update(table));
    }

    #endregion

    #region Tools

    private WitDbDataAdapter CreateAdapter(UpdateRowSource source)
    {
        var update = m_connection.CreateCommand();
        update.CommandText = "UPDATE Test SET Name = @Name WHERE Id = @Id";
        update.UpdatedRowSource = source;
        update.Parameters.Add(new WitDbParameter { ParameterName = "@Name", SourceColumn = "Name" });
        update.Parameters.Add(new WitDbParameter { ParameterName = "@Id", SourceColumn = "Id", SourceVersion = DataRowVersion.Original });

        var delete = m_connection.CreateCommand();
        delete.CommandText = "DELETE FROM Test WHERE Id = @Id";
        delete.UpdatedRowSource = source;
        delete.Parameters.Add(new WitDbParameter { ParameterName = "@Id", SourceColumn = "Id", SourceVersion = DataRowVersion.Original });

        return new WitDbDataAdapter("SELECT Id, Name FROM Test", m_connection)
        {
            UpdateCommand = update,
            DeleteCommand = delete
        };
    }

    private object? ReadName()
    {
        using var command = m_connection.CreateCommand();
        command.CommandText = "SELECT Name FROM Test WHERE Id = 1";
        return command.ExecuteScalar();
    }

    private void Execute(string sql)
    {
        using var command = m_connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    #endregion
}
