using OutWit.Database.Studio.Models;
using OutWit.Database.Studio.Tests.Helpers;

namespace OutWit.Database.Studio.Tests.ViewModels;

/// <summary>
/// What was open in the tree before a refresh is open after it.
/// </summary>
/// <remarks>
/// The explorer refreshes itself after every statement that changes the schema, so this is what a
/// person meets while they work, and not only when they press Refresh. The open folders were remembered
/// by the caption drawn on them and looked up by the catalogue's key of that caption, and the two are
/// never equal: every folder closed, every time, in every language. An open table was remembered and
/// never looked up at all.
/// </remarks>
[TestFixture]
public class TheTreeStaysOpenAfterARefreshTests
{
    #region Fields

    private StudioFixture m_studio = null!;

    #endregion

    #region Setup

    [SetUp]
    public async Task SetUp()
    {
        m_studio = await StudioFixture.CreateAsync();

        await m_studio.Explorer.RefreshAsync();
    }

    [TearDown]
    public async Task TearDown()
    {
        await m_studio.DisposeAsync();
    }

    #endregion

    #region Tests

    [TestCase(DatabaseNodeType.ViewsFolder)]
    [TestCase(DatabaseNodeType.IndexesFolder)]
    [TestCase(DatabaseNodeType.TriggersFolder)]
    [TestCase(DatabaseNodeType.SequencesFolder)]
    [TestCase(DatabaseNodeType.RoutinesFolder)]
    public async Task AnOpenFolderStaysOpenTest(DatabaseNodeType opened)
    {
        var folder = Folder(opened);

        Assume.That(folder.IsExpanded, Is.False, "only the tables are open to begin with");

        folder.IsExpanded = true;

        await m_studio.Explorer.RefreshAsync();

        Assert.Multiple(() =>
        {
            Assert.That(Folder(opened), Is.Not.SameAs(folder), "the branch was built anew");

            Assert.That(OpenFolders(), Is.EquivalentTo(new[] { DatabaseNodeType.TablesFolder, opened }),
                "the one that was opened, the one that was open, and no other");
        });
    }

    /// <summary>
    /// The control: the folder that is open on the first load stays closed once somebody closed it.
    /// </summary>
    [Test]
    public async Task AClosedFolderStaysClosedTest()
    {
        Folder(DatabaseNodeType.TablesFolder).IsExpanded = false;

        await m_studio.Explorer.RefreshAsync();

        Assert.That(OpenFolders(), Is.Empty);
    }

    /// <summary>
    /// The caption changes with the language, and what was open does not.
    /// </summary>
    [Test]
    public async Task AnotherLanguageClosesNothingTest()
    {
        Folder(DatabaseNodeType.ViewsFolder).IsExpanded = true;

        var before = Folder(DatabaseNodeType.ViewsFolder).Name;

        m_studio.App.Localization.SetLanguage("ru");

        await m_studio.Explorer.RefreshAsync();

        Assert.Multiple(() =>
        {
            Assert.That(Folder(DatabaseNodeType.ViewsFolder).Name, Is.Not.EqualTo(before));
            Assert.That(OpenFolders(),
                Is.EquivalentTo(new[] { DatabaseNodeType.TablesFolder, DatabaseNodeType.ViewsFolder }));
        });
    }

    [Test]
    public async Task AnOpenTableStaysOpenWithItsColumnsTest()
    {
        Table("Orders").IsExpanded = true;

        await WaitForColumnsAsync("Orders", 4);

        await m_studio.Database.ExecuteNonQueryAsync("ALTER TABLE Orders ADD COLUMN Note VARCHAR(50)");

        await m_studio.Explorer.RefreshAsync();

        await WaitForColumnsAsync("Orders", 5);

        Assert.Multiple(() =>
        {
            Assert.That(Table("Orders").IsExpanded, Is.True);

            Assert.That(Table("Orders").Children.Select(column => column.Name), Does.Contain("Note"),
                "and its columns are those it has now");

            Assert.That(Table("Customers").IsExpanded, Is.False, "the one beside it was not open");
            Assert.That(Table("Customers").ChildrenLoaded, Is.False, "and nobody read its columns");
        });
    }

    #endregion

    #region Tools

    private DatabaseNode Folder(DatabaseNodeType type) =>
        m_studio.Explorer.Nodes.Single().Children.Single(folder => folder.NodeType == type);

    private DatabaseNode Table(string name) =>
        Folder(DatabaseNodeType.TablesFolder).Children.Single(table => table.Name == name);

    private IReadOnlyList<DatabaseNodeType> OpenFolders() =>
        m_studio.Explorer.Nodes.Single().Children
            .Where(folder => folder.IsExpanded)
            .Select(folder => folder.NodeType)
            .ToList();

    /// <summary>
    /// Opening a table starts a read nobody can wait for, so its result is waited for instead. By the
    /// number of the columns and not by looking through them: there is no window here to own the list,
    /// so it fills on another thread.
    /// </summary>
    private async Task WaitForColumnsAsync(string table, int count)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);

        while (Table(table).Children.Count < count && DateTime.UtcNow < deadline)
            await Task.Delay(10);
    }

    #endregion
}
