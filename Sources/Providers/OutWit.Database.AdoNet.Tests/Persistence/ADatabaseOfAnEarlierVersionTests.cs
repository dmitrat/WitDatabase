using OutWit.Database.Exceptions;

namespace OutWit.Database.AdoNet.Tests.Persistence;

/// <summary>
/// A database written by 15.1.0, whose index over a <c>DECIMAL</c> column holds keys in the form of that version.
/// </summary>
/// <remarks>
/// The fixture was written by the published 15.1.0 and must not be written again by a later build. It is one table
/// <c>Prices</c> of five rows with an index over <c>V</c> and one over <c>Name</c>; only the first has other keys now.
/// </remarks>
[TestFixture]
public sealed class ADatabaseOfAnEarlierVersionTests
{
    #region Constants

    private const string FIXTURE = "15.1.0-old-indexes.witdb";

    private const string INDEX_SUFFIX = "_indexes";

    #endregion

    #region Fields

    private string m_directory = null!;

    private string m_path = null!;

    #endregion

    #region Setup

    [SetUp]
    public void SetUp()
    {
        m_directory = Path.Combine(Path.GetTempPath(), $"witdb_earlier_{Guid.NewGuid():N}");
        m_path = Path.Combine(m_directory, FIXTURE);

        var source = Path.Combine(AppContext.BaseDirectory, "Fixtures", FIXTURE);

        Directory.CreateDirectory(m_path + INDEX_SUFFIX);
        File.Copy(source, m_path);

        foreach (var file in Directory.EnumerateFiles(source + INDEX_SUFFIX))
            File.Copy(file, Path.Combine(m_path + INDEX_SUFFIX, Path.GetFileName(file)));
    }

    [TearDown]
    public void TearDown()
    {
        Directory.Delete(m_directory, recursive: true);
    }

    #endregion

    #region Opening

    [Test]
    public void ItOpensAndAnswersRightTest()
    {
        using var connection = Open(string.Empty);

        Assert.Multiple(() =>
        {
            Assert.That(Ask(connection, "SELECT COUNT(*) FROM Prices WHERE V > 10"), Is.EqualTo(3));
            Assert.That(Ask(connection, "SELECT COUNT(*) FROM Prices WHERE V BETWEEN 9 AND 11"), Is.EqualTo(2));
            Assert.That(Ask(connection, "SELECT COUNT(*) FROM Prices WHERE V = 120.00"), Is.EqualTo(1));
        });
    }

    [TestCase("")]
    [TestCase(";Read Only=true")]
    public void WhoAskedForNoRewritingIsRefusedAndTheFilesStayAsTheyWereTest(string options)
    {
        var before = Contents();

        var refused = Assert.Throws<WitOldIndexesException>(() => Open(options + ";Rewrite Old Indexes=false"));

        Assert.Multiple(() =>
        {
            Assert.That(refused!.Indexes, Is.EqualTo(new[] { "IX_Prices_V" }));
            Assert.That(Contents(), Is.EqualTo(before));
        });
    }

    [Test]
    public void ARefusedDatabaseIsLetGoTest()
    {
        Assert.Throws<WitOldIndexesException>(() => Open(";Rewrite Old Indexes=false"));

        using var connection = Open(string.Empty);

        Assert.That(Ask(connection, "SELECT COUNT(*) FROM Prices"), Is.EqualTo(5));
    }

    [Test]
    public void AfterTheRewritingNobodyIsRefusedTest()
    {
        using (Open(string.Empty))
        {
            using var beside = Open(";Rewrite Old Indexes=false");

            Assert.That(Ask(beside, "SELECT COUNT(*) FROM Prices"), Is.EqualTo(5), "one engine, whoever asked for what");
        }

        Assert.DoesNotThrow(() => Open(";Rewrite Old Indexes=false").Dispose());
    }

    #endregion

    #region Tools

    private WitDbConnection Open(string options)
    {
        var connection = new WitDbConnection($"Data Source={m_path}{options}");

        try
        {
            connection.Open();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private static long Ask(WitDbConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;

        return Convert.ToInt64(command.ExecuteScalar());
    }

    /// <summary>
    /// The database and its indexes, file by file. The lock file is no part of it: every version makes one.
    /// </summary>
    private Dictionary<string, string> Contents()
    {
        return Directory.EnumerateFiles(m_directory, "*", SearchOption.AllDirectories)
            .Where(file => !file.EndsWith(".lock", StringComparison.Ordinal))
            .ToDictionary(file => Path.GetRelativePath(m_directory, file), file => Convert.ToHexString(File.ReadAllBytes(file)));
    }

    #endregion
}
