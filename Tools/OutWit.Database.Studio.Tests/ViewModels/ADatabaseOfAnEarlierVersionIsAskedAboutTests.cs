using OutWit.Database.Studio.Models;
using OutWit.Database.Studio.Services;
using OutWit.Database.Studio.Tests.Helpers;
using OutWit.Database.Studio.ViewModels;

namespace OutWit.Database.Studio.Tests.ViewModels;

/// <summary>
/// Studio asks before it opens a database whose indexes the engine would write anew.
/// </summary>
/// <remarks>
/// <para>
/// A database usually belongs to some application, and the person opened it to look inside. The engine writes the old
/// indexes anew while it opens the file, and an application on 15.1.0 cannot open that file any more.
/// </para>
/// <para>
/// The fixture was written by the published 15.1.0 and lives with the ADO.NET tests. It must not be written again.
/// </para>
/// </remarks>
[TestFixture]
public class ADatabaseOfAnEarlierVersionIsAskedAboutTests
{
    #region Constants

    private const string FIXTURE = "15.1.0-old-indexes.witdb";

    private const string INDEX_SUFFIX = "_indexes";

    #endregion

    #region Routes

    public enum Route
    {
        /// <summary>File ▸ Open Database…</summary>
        OpenDialog,

        /// <summary>File ▸ Connections…, pick a row, Connect.</summary>
        ConnectionsWindow,

        /// <summary>The welcome screen's Recent Databases.</summary>
        RecentList
    }

    #endregion

    #region Fields

    private StudioFixture m_studio = null!;

    private string m_path = null!;

    #endregion

    #region Setup

    [SetUp]
    public async Task SetUp()
    {
        m_studio = await StudioFixture.CreateAsync(connect: false);
        m_path = CopyFixture();
    }

    [TearDown]
    public async Task TearDown()
    {
        await m_studio.DisposeAsync();
    }

    #endregion

    #region The question

    [TestCase(Route.OpenDialog)]
    [TestCase(Route.ConnectionsWindow)]
    [TestCase(Route.RecentList)]
    public async Task ANoLeavesTheDatabaseAsItWasTest(Route route)
    {
        m_studio.Confirmations.AllowDestructive = false;

        var before = Contents();
        var said = await OpenThroughAsync(route);

        Assert.Multiple(() =>
        {
            Assert.That(m_studio.Confirmations.DestructiveQuestions, Has.Count.EqualTo(1));
            Assert.That(m_studio.Connections.Sessions, Is.Empty);
            Assert.That(Contents(), Is.EqualTo(before), "not one byte of it");
            Assert.That(said, Is.EqualTo(m_studio.App.Localization["Dialog.Open.LeftAsItIs"]),
                "and the person reads that, not that it could not be opened");
        });
    }

    [TestCase(Route.OpenDialog)]
    [TestCase(Route.ConnectionsWindow)]
    [TestCase(Route.RecentList)]
    public async Task AYesOpensItTest(Route route)
    {
        m_studio.Confirmations.AllowDestructive = true;

        await OpenThroughAsync(route);

        var session = m_studio.Connections.Sessions.SingleOrDefault();
        Assert.That(session, Is.Not.Null);

        var found = await session!.ExecuteQueryAsync("SELECT Name FROM Prices WHERE V > 10 ORDER BY V");

        Assert.Multiple(() =>
        {
            Assert.That(found.Data?.Rows, Has.Count.EqualTo(3));
            Assert.That(m_studio.Confirmations.DestructiveQuestions, Has.Count.EqualTo(1));
        });

        await m_studio.Connections.CloseAsync(session);
        await OpenThroughAsync(route);

        Assert.Multiple(() =>
        {
            Assert.That(m_studio.Connections.Sessions, Has.Count.EqualTo(1));
            Assert.That(m_studio.Confirmations.DestructiveQuestions, Has.Count.EqualTo(1), "once for a database");
        });
    }

    [Test]
    public async Task TheQuestionSaysWhatIsLostTest()
    {
        await OpenThroughAsync(Route.OpenDialog);

        var question = m_studio.Confirmations.DestructiveQuestions.Single();

        Assert.Multiple(() =>
        {
            Assert.That(question.Kind, Is.EqualTo(ConfirmationKind.RewritingOldIndexes));
            Assert.That(question.Headline, Does.Contain(FIXTURE));
            Assert.That(question.Consequences, Has.Some.Contains("IX_Prices_V"));
            Assert.That(question.Consequences, Has.Some.Contains("15.1.0"));
            Assert.That(question.Proceed, Is.EqualTo(m_studio.App.Localization["Confirm.OldIndexes.Proceed"]),
                "the button opens a database, so it must not say Delete");
        });
    }

    [Test]
    public async Task AReadOnlyConnectionAsksTooTest()
    {
        var session = await m_studio.App.OpenDatabaseAsync(new ConnectionInfo { FilePath = m_path, IsReadOnly = true });

        Assert.Multiple(() =>
        {
            Assert.That(session, Is.Null);
            Assert.That(m_studio.Confirmations.DestructiveQuestions, Has.Count.EqualTo(1));
        });
    }

    /// <summary>The control: a question about every database would be read by nobody.</summary>
    [Test]
    public async Task ADatabaseThatNeedsNoRewritingOpensWithoutAQuestionTest()
    {
        var path = Path.Combine(m_studio.Root, "new.witdb");
        StudioFixture.CreateDatabaseOnDisk(path);

        var session = await m_studio.App.OpenDatabaseAsync(new ConnectionInfo { FilePath = path });

        Assert.Multiple(() =>
        {
            Assert.That(session, Is.Not.Null);
            Assert.That(m_studio.Confirmations.DestructiveQuestions, Is.Empty);
        });
    }

    #endregion

    #region The setting

    /// <summary>
    /// The real service without a window: a question that is asked is refused, one that is switched off is allowed.
    /// </summary>
    [TestCase(true, false)]
    [TestCase(false, true)]
    public async Task TheQuestionCanBeSwitchedOffTest(bool ask, bool expected)
    {
        var service = new ConfirmationService(() => null, () => new Settings { AskBeforeRewritingOldIndexes = ask });

        var allowed = await service.AskAboutDestructiveActionAsync(
            new DestructiveAction(ConfirmationKind.RewritingOldIndexes, "?", null, []));

        Assert.That(allowed, Is.EqualTo(expected));
    }

    [Test]
    public void TheQuestionIsAskedUntilItIsSwitchedOffTest()
    {
        Assert.That(new Settings().AskBeforeRewritingOldIndexes, Is.True);
    }

    #endregion

    #region Tools

    /// <summary>Opens the database by one of the three ways and returns what the person reads there afterwards.</summary>
    private async Task<string?> OpenThroughAsync(Route route)
    {
        switch (route)
        {
            case Route.OpenDialog:
                m_studio.Connection.ResetForNewDialog();
                m_studio.Connection.ConnectionInfo.FilePath = m_path;

                await StudioFixture.PressAsync(m_studio.Connection.ConnectCommand);

                return m_studio.Connection.ErrorMessage;

            case Route.ConnectionsWindow:
                await m_studio.Profiles.SaveAsync(new ConnectionProfile { Name = "earlier", Path = m_path });

                using (var window = new ConnectionsViewModel(m_studio.App))
                {
                    await window.RefreshAsync();
                    window.Selected = window.Rows.Single(row => row.Path == m_path);

                    await StudioFixture.PressAsync(window.ConnectCommand);

                    return window.ErrorMessage;
                }

            default:
                await m_studio.Settings.AddRecentFileAsync(m_path);
                await StudioFixture.PressAsync(m_studio.App.MainWindowVm.OpenRecentCommand, m_path);

                return m_studio.App.MainWindowVm.StatusText;
        }
    }

    private Dictionary<string, string> Contents()
    {
        return Directory.EnumerateFiles(Path.GetDirectoryName(m_path)!, "*", SearchOption.AllDirectories)
            .Where(file => !file.EndsWith(".lock", StringComparison.Ordinal))
            .ToDictionary(file => file, file => Convert.ToHexString(File.ReadAllBytes(file)));
    }

    private string CopyFixture()
    {
        var source = Path.Combine(FixturesFolder(), FIXTURE);
        var folder = Path.Combine(m_studio.Root, "earlier");
        var target = Path.Combine(folder, FIXTURE);

        Directory.CreateDirectory(target + INDEX_SUFFIX);
        File.Copy(source, target);

        foreach (var file in Directory.EnumerateFiles(source + INDEX_SUFFIX))
            File.Copy(file, Path.Combine(target + INDEX_SUFFIX, Path.GetFileName(file)));

        return target;
    }

    private static string FixturesFolder()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "Sources", "Providers", "OutWit.Database.AdoNet.Tests",
                "Fixtures");

            if (File.Exists(Path.Combine(candidate, FIXTURE)))
                return candidate;
        }

        throw new DirectoryNotFoundException($"{FIXTURE} was not found from {AppContext.BaseDirectory}");
    }

    #endregion
}
