using System.Data;
using System.Transactions;
using Microsoft.EntityFrameworkCore;
using OutWit.Database.AdoNet;
using OutWit.Database.EntityFramework.Extensions;

namespace OutWit.Database.EntityFramework.Tests.Storage;

/// <summary>
/// <c>EnsureDeleted</c> of a database in memory: it said the database was deleted and left every row in
/// place, so the usual first two lines of a test, EnsureDeleted and EnsureCreated, cleared nothing.
/// </summary>
[TestFixture]
public class WitDatabaseCreatorInMemoryTests
{
    #region Tests

    [Test]
    public void EnsureDeletedRemovesTheRowsTest()
    {
        using var context = new ProbeContext(CreateOptions());
        AddRow(context);

        Assert.That(context.Database.EnsureDeleted(), Is.True);
        Assert.That(context.Database.EnsureCreated(), Is.True, "the tables are gone, so they are created again");
        Assert.That(context.Probes.Count(), Is.Zero);
    }

    [Test]
    public async Task EnsureDeletedAsyncRemovesTheRowsTest()
    {
        await using var context = new ProbeContext(CreateOptions());
        AddRow(context);

        Assert.That(await context.Database.EnsureDeletedAsync(), Is.True);
        Assert.That(await context.Database.EnsureCreatedAsync(), Is.True, "the tables are gone, so they are created again");
        Assert.That(await context.Probes.CountAsync(), Is.Zero);
    }

    [Test]
    public void TheNewDatabaseOutlivesTheContextThatDeletedTheOldOneTest()
    {
        var options = CreateOptions();

        using (var context = new ProbeContext(options))
        {
            AddRow(context);
            context.Database.EnsureDeleted();
            context.Database.EnsureCreated();
            context.Add(new Probe { Id = 7, Name = "New" });
            context.SaveChanges();
        }

        using (var context = new ProbeContext(options))
        {
            Assert.That(context.Probes.Select(probe => probe.Id), Is.EqualTo(new[] { 7 }));
        }
    }

    [Test]
    public void ConnectionOfTheCallerStaysOpenTest()
    {
        using var connection = new WitDbConnection("Data Source=:memory:");
        using var context = new ProbeContext(
            new DbContextOptionsBuilder<ProbeContext>().UseWitDbInMemory(connection).Options);
        AddRow(context);

        context.Database.EnsureDeleted();

        Assert.That(connection.State, Is.EqualTo(ConnectionState.Open));
        Assert.That(context.Database.EnsureCreated(), Is.True);
        Assert.That(context.Probes.Count(), Is.Zero);
    }

    [Test]
    public void ConnectionOpenedThroughTheContextStaysOpenTest()
    {
        using var context = new ProbeContext(
            new DbContextOptionsBuilder<ProbeContext>().UseWitDb("Data Source=:memory:").Options);
        context.Database.OpenConnection();
        AddRow(context);

        context.Database.EnsureDeleted();

        Assert.That(context.Database.GetDbConnection().State, Is.EqualTo(ConnectionState.Open));
        Assert.That(context.Database.EnsureCreated(), Is.True);
        Assert.That(context.Probes.Count(), Is.Zero);

        context.Database.CloseConnection();

        Assert.That(context.Database.GetDbConnection().State, Is.EqualTo(ConnectionState.Closed));
    }

    [Test]
    public void EnsureDeletedLeavesAClosedConnectionClosedTest()
    {
        using var context = new ProbeContext(
            new DbContextOptionsBuilder<ProbeContext>().UseWitDb("Data Source=:memory:").Options);

        Assert.DoesNotThrow(() => context.Database.EnsureDeleted());
        Assert.That(context.Database.GetDbConnection().State, Is.EqualTo(ConnectionState.Closed));
    }

    [Test]
    public void EnsureDeletedInsideAnAmbientTransactionDoesNotPretendTest()
    {
        using var scope = new TransactionScope();
        using var connection = new WitDbConnection("Data Source=:memory:");
        using var context = new ProbeContext(
            new DbContextOptionsBuilder<ProbeContext>().UseWitDbInMemory(connection).Options);

        Assert.Throws<InvalidOperationException>(() => context.Database.EnsureDeleted());
    }

    #endregion

    #region Tools

    private static DbContextOptions<ProbeContext> CreateOptions()
    {
        return new DbContextOptionsBuilder<ProbeContext>().UseWitDbInMemory().Options;
    }

    private static void AddRow(ProbeContext context)
    {
        context.Database.EnsureCreated();
        context.Add(new Probe { Id = 1, Name = "Old" });
        context.SaveChanges();

        Assert.That(context.Probes.Count(), Is.EqualTo(1));
    }

    #endregion

    #region Model

    private sealed class Probe
    {
        public int Id { get; set; }

        public string? Name { get; set; }
    }

    private sealed class ProbeContext(DbContextOptions options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Probe>().Property(probe => probe.Id).ValueGeneratedNever();

        public DbSet<Probe> Probes => Set<Probe>();
    }

    #endregion
}
