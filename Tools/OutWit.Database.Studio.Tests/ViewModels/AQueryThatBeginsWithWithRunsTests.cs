using OutWit.Database.Studio.Services;
using OutWit.Database.Studio.Tests.Helpers;
using OutWit.Database.Studio.ViewModels.Tabs;

namespace OutWit.Database.Studio.Tests.ViewModels;

/// <summary>
/// A query that begins with <c>WITH</c> runs, and is explained, whole.
/// </summary>
/// <remarks>
/// <para>
/// Studio sends a script statement by statement, each cut at the place the parser gives for it. For a
/// query with a <c>WITH</c> that was the place of its <c>SELECT</c>, so <c>WITH Big AS (...) SELECT Id
/// FROM Big</c> reached the engine as <c>SELECT Id FROM Big</c> and came back as "Table 'Big' not
/// found". In the middle of a script it was worse: the head of the <c>WITH</c> went along with the
/// statement before it, and broke that one too.
/// </para>
/// <para>
/// No test of Studio held such a query, which is how it stayed. It was found by reading what the
/// formatter made of one, during a mutation study.
/// </para>
/// </remarks>
[TestFixture]
public class AQueryThatBeginsWithWithRunsTests
{
    #region Constants

    private const string QUERY =
        "WITH Big AS (SELECT Id, Total FROM Orders WHERE Total > 0)\nSELECT COUNT(*) AS N FROM Big";

    #endregion

    #region Fields

    private StudioFixture m_studio = null!;
    private QueryTabViewModel m_tab = null!;

    #endregion

    #region Setup

    [SetUp]
    public async Task SetUp()
    {
        m_studio = await StudioFixture.CreateAsync();
        m_tab = m_studio.FirstQueryTab;
    }

    [TearDown]
    public async Task TearDown()
    {
        await m_studio.DisposeAsync();
    }

    #endregion

    #region Tests

    [Test]
    public async Task ItRunsAloneTest()
    {
        m_tab.SqlText = QUERY;

        await m_tab.ExecuteSqlAsync(m_tab.SqlText);

        Assert.Multiple(() =>
        {
            Assert.That(m_tab.ErrorMessage, Is.Null);
            Assert.That(Convert.ToInt32(m_tab.ResultData!.Rows[0]["N"]), Is.GreaterThan(0));
        });
    }

    [Test]
    public async Task ItRunsInTheMiddleOfAScriptTest()
    {
        m_tab.SqlText = $"SELECT Id FROM Customers;\n{QUERY};\nSELECT 7 AS Last;";

        await m_tab.ExecuteSqlAsync(m_tab.SqlText);

        Assert.Multiple(() =>
        {
            Assert.That(m_tab.ErrorMessage, Is.Null);
            Assert.That(Convert.ToInt32(m_tab.ResultData!.Rows[0]["Last"]), Is.EqualTo(7),
                "and the script went on to its end");
        });
    }

    /// <summary>
    /// The plan is asked for with the statement under the caret, and the caret is most often in the
    /// second half of such a query.
    /// </summary>
    [Test]
    public async Task ItIsExplainedWithTheCaretInItsSelectTest()
    {
        m_tab.SqlText = $"SELECT Id FROM Customers;\n{QUERY};";
        m_tab.CaretOffset = m_tab.SqlText.IndexOf("COUNT", StringComparison.Ordinal);

        await StudioFixture.PressAsync(m_tab.ShowPlanCommand);

        Assert.Multiple(() =>
        {
            Assert.That(m_tab.PlanMessage, Is.Null);
            Assert.That(m_tab.Plan.IsEmpty, Is.False);
            Assert.That(m_tab.PlanStatement, Does.StartWith("WITH Big"));
        });
    }

    #endregion
}
