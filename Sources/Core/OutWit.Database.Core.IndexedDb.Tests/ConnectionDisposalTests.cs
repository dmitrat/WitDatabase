using Microsoft.JSInterop;
using NUnit.Framework;
using OutWit.Database.Core.IndexedDb.Indexes;
using OutWit.Database.Core.IndexedDb.Tests.Mocks;

namespace OutWit.Database.Core.IndexedDb.Tests;

/// <summary>
/// Whoever is disposed closes the browser's database. It was marked disposed first, and closing returns at
/// once for one that is, so the connection stayed open for the life of the page and another tab could
/// neither upgrade nor delete the database.
/// </summary>
[TestFixture]
public class ConnectionDisposalTests
{
    #region Constants

    private const string CLOSE_PAGES = "witDb.close(Db)";
    private const string CLOSE_INDEXES = "witDbIndex.close(Db)";

    #endregion

    #region Pages Tests

    [Test]
    public async Task DisposeAsyncOfTheInteropClosesTheDatabaseOnceTest()
    {
        var js = new RecordingJSRuntime();
        var interop = new IndexedDbInterop(js, "Db");

        await interop.DisposeAsync();
        await interop.DisposeAsync();
        interop.Dispose();

        Assert.That(js.Calls, Is.EqualTo(new[] { CLOSE_PAGES }));
    }

    [Test]
    public async Task DisposeOfTheInteropClosesTheDatabaseOnceTest()
    {
        var js = new RecordingJSRuntime();
        var interop = new IndexedDbInterop(js, "Db");

        interop.Dispose();
        interop.Dispose();
        await interop.DisposeAsync();

        Assert.That(js.Calls, Is.EqualTo(new[] { CLOSE_PAGES }));
    }

    [Test]
    public async Task CloseAsyncAfterDisposeAsksForNothingTest()
    {
        var js = new RecordingJSRuntime();
        var interop = new IndexedDbInterop(js, "Db");
        await interop.DisposeAsync();
        js.Calls.Clear();

        await interop.CloseAsync();

        Assert.That(js.Calls, Is.Empty);
    }

    [Test]
    public async Task DisposeOfTheStorageClosesTheDatabaseItOwnsTest()
    {
        var js = new RecordingJSRuntime();

        new StorageIndexedDb("Db", js).Dispose();
        Assert.That(js.Calls, Is.EqualTo(new[] { CLOSE_PAGES }));

        js.Calls.Clear();
        await new StorageIndexedDb("Db", js).DisposeAsync();
        Assert.That(js.Calls, Is.EqualTo(new[] { CLOSE_PAGES }));

        js.Calls.Clear();
        new StorageIndexedDb(new IndexedDbInterop(js, "Db"), ownsInterop: false).Dispose();
        Assert.That(js.Calls, Is.Empty);
    }

    #endregion

    #region Indexes Tests

    [Test]
    public async Task DisposeAsyncOfTheIndexInteropClosesTheDatabaseOnceTest()
    {
        var js = new RecordingJSRuntime();
        var interop = new IndexedDbIndexInterop(js, "Db", "Store");

        await interop.DisposeAsync();
        await interop.DisposeAsync();
        interop.Dispose();

        Assert.That(js.Calls, Is.EqualTo(new[] { CLOSE_INDEXES }));
    }

    [Test]
    public async Task DisposeOfTheIndexInteropClosesTheDatabaseOnceTest()
    {
        var js = new RecordingJSRuntime();
        var interop = new IndexedDbIndexInterop(js, "Db", "Store");

        interop.Dispose();
        interop.Dispose();
        await interop.DisposeAsync();

        Assert.That(js.Calls, Is.EqualTo(new[] { CLOSE_INDEXES }));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void DisposeOfTheIndexClosesTheDatabaseItOwnsTest(bool ownsInterop)
    {
        var js = new RecordingJSRuntime();
        var index = new SecondaryIndexIndexedDb("Index", new IndexedDbIndexInterop(js, "Db", "Store"), isUnique: true, ownsInterop);
        js.Calls.Clear();

        index.Dispose();

        Assert.That(js.Calls, Is.EqualTo(ownsInterop ? new[] { CLOSE_INDEXES } : []));
    }

    #endregion

    #region Browser That Does Not Help Tests

    [Test]
    public void DisposeDoesNotWaitForTheBrowserTest()
    {
        // In the browser the answer comes on the very thread a wait would block.
        var never = new TaskCompletionSource();
        var js = new RecordingJSRuntime(() => never.Task);

        var disposal = Task.Run(() =>
        {
            new IndexedDbInterop(js, "Db").Dispose();
            new StorageIndexedDb("Db", js).Dispose();
            new IndexedDbIndexInterop(js, "Db", "Store").Dispose();
        });

        Assert.That(disposal.Wait(TimeSpan.FromSeconds(10)), Is.True);
        Assert.That(js.Calls, Is.EqualTo(new[] { CLOSE_PAGES, CLOSE_PAGES, CLOSE_INDEXES }));
    }

    [Test]
    public async Task DisposeAsyncWaitsForTheBrowserTest()
    {
        var answer = new TaskCompletionSource();
        var js = new RecordingJSRuntime(() => answer.Task);

        var pages = new IndexedDbInterop(js, "Db").DisposeAsync().AsTask();
        var indexes = new IndexedDbIndexInterop(js, "Db", "Store").DisposeAsync().AsTask();
        Assert.That(pages.IsCompleted || indexes.IsCompleted, Is.False);

        answer.SetResult();
        await Task.WhenAll(pages, indexes);
    }

    [Test]
    public void DisposalDoesNotThrowWhenTheScriptIsNotThereTest()
    {
        var js = new RecordingJSRuntime(() => Task.FromException(new JSException("Could not find 'witDb.close'")));

        Assert.DoesNotThrow(() => new IndexedDbInterop(js, "Db").Dispose());
        Assert.DoesNotThrow(() => new IndexedDbIndexInterop(js, "Db", "Store").Dispose());
        Assert.DoesNotThrowAsync(async () => await new IndexedDbInterop(js, "Db").DisposeAsync());
        Assert.DoesNotThrowAsync(async () => await new IndexedDbIndexInterop(js, "Db", "Store").DisposeAsync());
    }

    #endregion
}
