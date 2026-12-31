using NUnit.Framework;
using OutWit.Database.Core.Builder;
using OutWit.Database.Engine;

namespace OutWit.Database.Tests.Performance;

/// <summary>
/// Tests to investigate constraint validation performance.
/// These tests verify that implicit PK index provides O(n log n) UNIQUE constraint checking.
/// </summary>
/// <remarks>
/// <b>Nothing here is held to a clock any more.</b> Five cases compared the time of many rows with that
/// of a few, or of one kind of table with that of another, and on a busy machine they failed now and
/// then, whatever the engine did. That the cost of a row does not follow the table, for a table without
/// a key, with a key and with a second index on it, is counted in <see cref="InsertWorkTests"/>. What is
/// left prints times for a reader.
/// </remarks>
[TestFixture]
[Category("Performance")]
public class Level3_ConstraintValidationTests
{
    #region Fields

    private WitSqlEngine m_engine = null!;

    #endregion

    #region Setup

    [SetUp]
    public void Setup()
    {
        var database = WitDatabase.CreateInMemory();
        m_engine = new WitSqlEngine(database, ownsStore: true);
    }

    [TearDown]
    public void TearDown()
    {
        m_engine?.Dispose();
    }

    #endregion

    #region Comparison Test

    /// <summary>
    /// Side-by-side comparison of all scenarios, printed for a reader. The times are not held to a bound:
    /// a pause of the machine in the short first one made the third look ten times as long.
    /// </summary>
    [Test]
    [Category("Performance")]
    public void CompareAllScenariosTest()
    {
        const int rowCount = 500;

        // Scenario 1: No constraints
        m_engine.Execute("CREATE TABLE S1 (Id INT, Name VARCHAR(100), Value DOUBLE)");
        var t1 = MeasureInsertTime("S1", rowCount, includeId: true);
        m_engine.Execute("DROP TABLE S1");

        // Scenario 2: AUTOINCREMENT PK (no implicit index)
        m_engine.Execute("CREATE TABLE S2 (Id BIGINT PRIMARY KEY AUTOINCREMENT, Name VARCHAR(100), Value DOUBLE)");
        var t2 = MeasureInsertTime("S2", rowCount, includeId: false);
        m_engine.Execute("DROP TABLE S2");

        // Scenario 3: Explicit PK (implicit index auto-created)
        m_engine.Execute("CREATE TABLE S3 (Id INT PRIMARY KEY, Name VARCHAR(100), Value DOUBLE)");
        var t3 = MeasureInsertTime("S3", rowCount, includeId: true);
        m_engine.Execute("DROP TABLE S3");

        // Scenario 4: Explicit PK with redundant explicit index (2 indexes)
        m_engine.Execute("CREATE TABLE S4 (Id INT PRIMARY KEY, Name VARCHAR(100), Value DOUBLE)");
        m_engine.Execute("CREATE UNIQUE INDEX IX_S4_Id ON S4(Id)");
        var t4 = MeasureInsertTime("S4", rowCount, includeId: true);
        m_engine.Execute("DROP TABLE S4");

        TestContext.Out.WriteLine($"=== Comparison ({rowCount} rows) ===");
        TestContext.Out.WriteLine($"  No constraints:           {t1,8:F2} ms ({t1 / rowCount:F4} ms/row) [baseline]");
        TestContext.Out.WriteLine($"  AUTOINCREMENT PK:         {t2,8:F2} ms ({t2 / rowCount:F4} ms/row) [{t2 / t1:F2}x baseline]");
        TestContext.Out.WriteLine($"  Explicit PK (auto-idx):   {t3,8:F2} ms ({t3 / rowCount:F4} ms/row) [{t3 / t1:F2}x baseline]");
        TestContext.Out.WriteLine($"  Explicit PK (2 indexes):  {t4,8:F2} ms ({t4 / rowCount:F4} ms/row) [{t4 / t1:F2}x baseline]");
    }

    #endregion

    #region Detailed Constraint Overhead Tests

    /// <summary>
    /// Measure time spent specifically in constraint validation.
    /// </summary>
    [Test]
    public void ConstraintValidationOverheadTest()
    {
        const int rowCount = 200;

        // Insert rows first
        m_engine.Execute("CREATE TABLE CV (Id INT PRIMARY KEY, Name VARCHAR(100))");
        for (int i = 0; i < rowCount; i++)
        {
            m_engine.Execute($"INSERT INTO CV (Id, Name) VALUES ({i}, 'Name{i}')");
        }

        // Now measure time to validate one more insert
        // With implicit index, this should be O(log n), not O(n)
        var sw = System.Diagnostics.Stopwatch.StartNew();
        m_engine.Execute($"INSERT INTO CV (Id, Name) VALUES ({rowCount}, 'Name{rowCount}')");
        sw.Stop();

        TestContext.Out.WriteLine($"Single INSERT after {rowCount} rows: {sw.Elapsed.TotalMilliseconds:F2} ms");
        TestContext.Out.WriteLine("With implicit PK index, UNIQUE check is O(log n) via index seek");
    }

    /// <summary>
    /// Test with multiple UNIQUE constraints (each needs its own index for fast validation).
    /// </summary>
    [Test]
    public void MultipleUniqueConstraintsTest()
    {
        m_engine.Execute(@"
            CREATE TABLE MultiUnique (
                Id INT PRIMARY KEY,
                Code VARCHAR(20) UNIQUE,
                Email VARCHAR(100) UNIQUE,
                Name VARCHAR(100)
            )");

        const int rowCount = 200;

        var sw = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < rowCount; i++)
        {
            m_engine.Execute(
                "INSERT INTO MultiUnique (Id, Code, Email, Name) VALUES (@id, @code, @email, @name)",
                new Dictionary<string, object?>
                {
                    { "@id", i },
                    { "@code", $"CODE{i}" },
                    { "@email", $"user{i}@example.com" },
                    { "@name", $"Name{i}" }
                });
        }
        sw.Stop();

        TestContext.Out.WriteLine($"INSERT with 3 UNIQUE constraints: {sw.Elapsed.TotalMilliseconds:F2} ms for {rowCount} rows");
        TestContext.Out.WriteLine($"Per row: {sw.Elapsed.TotalMilliseconds / rowCount:F4} ms");
        TestContext.Out.WriteLine("(PK has implicit index; Code and Email use full table scan without explicit indexes)");
    }

    #endregion

    #region Helpers

    private double MeasureInsertTime(string tableName, int rowCount, bool includeId)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        
        if (includeId)
        {
            for (int i = 0; i < rowCount; i++)
            {
                m_engine.Execute(
                    $"INSERT INTO {tableName} (Id, Name, Value) VALUES (@id, @name, @value)",
                    new Dictionary<string, object?>
                    {
                        { "@id", i },
                        { "@name", $"Name{i}" },
                        { "@value", i * 1.5 }
                    });
            }
        }
        else
        {
            for (int i = 0; i < rowCount; i++)
            {
                m_engine.Execute(
                    $"INSERT INTO {tableName} (Name, Value) VALUES (@name, @value)",
                    new Dictionary<string, object?>
                    {
                        { "@name", $"Name{i}" },
                        { "@value", i * 1.5 }
                    });
            }
        }
        
        sw.Stop();
        return sw.Elapsed.TotalMilliseconds;
    }

    #endregion
}
