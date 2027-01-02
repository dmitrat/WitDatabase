using System.Globalization;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using OutWit.Database.EntityFramework.Extensions;

namespace OutWit.Database.EntityFramework.Tests.Integration;

/// <summary>
/// What .NET answers for a method and what the database answers for its translation, row by row.
/// </summary>
/// <remarks>
/// In 15.1.0 and before <c>Math.Log(x, b)</c> lost its base. It had a test, which asked whether .NET has the
/// method. <c>Math.Min(a, b)</c> had one too, and did not reach the database at all until after 16.0.0.
/// </remarks>
[TestFixture]
public sealed class TranslatedFunctionsTests
{
    #region Constants

    private static readonly Sample[] SAMPLES =
    [
        new()
        {
            Id = 1, N = 7, M = 3, O = 5, L = 5_000_000_000, K = 4, D = 2.5, E = 0.25, C = 12.345m, B = 3.5m, S = "Hello World", T = "lo",
            At = new DateTime(2026, 3, 31, 13, 45, 30, 123), On = new DateOnly(2026, 12, 31), Clock = new TimeOnly(23, 59, 58, 7),
            Span = new TimeSpan(1, 2, 3, 4, 5)
        },
        new()
        {
            Id = 2, N = -7, M = 3, L = -2, K = 9, D = -2.5, E = 8, C = -0.005m, B = -3.5m, S = "  padded  ", T = "d",
            At = new DateTime(2024, 2, 29, 0, 0, 0), On = new DateOnly(2024, 2, 29), Clock = new TimeOnly(0, 0, 0),
            Span = TimeSpan.FromMinutes(-90)
        },
        new()
        {
            Id = 3, N = 0, M = 1, O = -4, L = 0, K = 1, D = 1000, E = 10, C = 100m, B = 100m, S = "a_b%c", T = "_",
            At = new DateTime(1999, 12, 31, 23, 59, 59, 999), On = new DateOnly(2000, 1, 1), Clock = new TimeOnly(12, 0, 0),
            Span = TimeSpan.Zero
        },
        new()
        {
            Id = 4, N = 12, M = -5, L = 12, K = -12, D = 0.1, E = 0.3, C = 2.675m, B = 2.5m, S = "", T = "",
            At = new DateTime(2027, 1, 2, 3, 4, 5), On = new DateOnly(2027, 1, 2), Clock = new TimeOnly(3, 4, 5, 600),
            Span = TimeSpan.FromDays(2)
        }
    ];

    #endregion

    #region Fields

    private string m_path = null!;

    #endregion

    #region Setup

    [OneTimeSetUp]
    public async Task OneTimeSetUpAsync()
    {
        m_path = Path.Combine(Path.GetTempPath(), $"WitDbEf_Translated_{Guid.NewGuid():N}.witdb");

        await using var context = Open();
        await context.Database.EnsureCreatedAsync();

        context.Samples.AddRange(SAMPLES);
        await context.SaveChangesAsync();
    }

    [OneTimeTearDown]
    public void OneTimeTearDown()
    {
        if (File.Exists(m_path))
            File.Delete(m_path);
    }

    #endregion

    #region Numbers Tests

    private static IEnumerable<TestCaseData> Numbers()
    {
        yield return Of(x => Math.Min(x.N, x.M));
        yield return Of(x => Math.Max(x.N, x.M));
        yield return Of(x => Math.Min(x.L, x.K));
        yield return Of(x => Math.Max(x.L, x.K));
        yield return Of(x => Math.Min(x.D, x.E));
        yield return Of(x => Math.Max(x.D, x.E));
        yield return Of(x => Math.Min(x.C, x.B));
        yield return Of(x => Math.Max(x.C, x.B));
        yield return Of(x => Math.Max(0, Math.Min(x.N, 10)));
        yield return Of(x => Math.Min(x.N, x.M) + x.Id);
        yield return Of(x => new[] { x.N, x.M }.Min());
        yield return Of(x => new[] { x.N, x.M, x.Id }.Max());
        yield return Of(x => new[] { x.D, x.E, 1.5 }.Min());
        yield return Of(x => new[] { x.O, x.N }.Min());
        yield return Of(x => new[] { x.O, null, x.N }.Max());
        yield return Of(x => new[] { x.O, null }.Max());
        yield return Of(x => Math.Min(x.O ?? 0, x.N));
        yield return Of(x => Math.Abs(x.N));
        yield return Of(x => Math.Abs(x.C));
        yield return Of(x => Math.Sign(x.D));
        yield return Of(x => Math.Sign(x.C));
        yield return Of(x => Math.Floor(x.D));
        yield return Of(x => Math.Ceiling(x.D));
        yield return Of(x => Math.Truncate(x.D));
        yield return Of(x => Math.Round(x.D));
        yield return Of(x => Math.Round(x.D, 1));
        yield return Of(x => Math.Sqrt(x.E));
        yield return Of(x => Math.Pow(x.D, 2));
        yield return Of(x => Math.Exp(x.E));
        yield return Of(x => Math.Log(x.E));
        yield return Of(x => Math.Log10(x.E));
        yield return Of(x => Math.Log(x.E, 2));
        yield return Of(x => Math.Log(x.E, x.M + 10));
        yield return Of(x => Math.Sin(x.D));
        yield return Of(x => Math.Cos(x.D));
        yield return Of(x => Math.Tan(x.D));
        yield return Of(x => Math.Atan(x.D));
        yield return Of(x => Math.Atan2(x.D, x.E));
        yield return Of(x => x.N % x.M);
        yield return Of(x => x.N / x.M);
        yield return Of(x => x.C % x.B);
        yield return Of(x => x.C / x.B);
        yield return Of(x => x.D % x.E);
        yield return Of(x => x.D / x.E);
        yield return Of(x => Math.Floor(x.C));
        yield return Of(x => Math.Ceiling(x.C));
        yield return Of(x => Math.Truncate(x.C));
        yield return Of(x => Math.Round(x.C));
        yield return Of(x => Math.Round(x.C, 1));
        yield return Of(x => x.N & x.M);
        yield return Of(x => x.N | x.M);
        yield return Of(x => ~x.N);
        yield return Of(x => -x.C);
        yield return Of(x => x.N > 3 ? x.D : x.E);
    }

    #endregion

    #region Text Tests

    private static IEnumerable<TestCaseData> Texts()
    {
        yield return Of(x => x.S.Length);
        yield return Of(x => x.S.ToUpper());
        yield return Of(x => x.S.ToLower());
        yield return Of(x => x.S.Trim());
        yield return Of(x => x.S.TrimStart());
        yield return Of(x => x.S.TrimEnd());
        yield return Of(x => x.S.Contains(x.T));
        yield return Of(x => x.S.Contains("LO"));
        yield return Of(x => x.S.StartsWith(x.T));
        yield return Of(x => x.S.StartsWith("a_"));
        yield return Of(x => x.S.EndsWith(x.T));
        yield return Of(x => x.S.IndexOf(x.T));
        yield return Of(x => x.S.Replace(" ", "-"));
        yield return Of(x => x.S.Replace("o", ""));
        yield return Of(x => (x.S + "0123456789").Substring(3));
        yield return Of(x => (x.S + "0123456789").Substring(0, 4));
        yield return Of(x => (x.S + "0123456789").Substring(2, 3));
        yield return Of(x => string.IsNullOrEmpty(x.S));
        yield return Of(x => string.IsNullOrWhiteSpace(x.S));
        yield return Of(x => string.Concat(x.S, x.T));
        yield return Of(x => string.Concat(x.S, "/", x.T));
        yield return Of(x => x.S + x.N);
    }

    #endregion

    #region Time Tests

    private static IEnumerable<TestCaseData> Times()
    {
        yield return Of(x => x.At.Year);
        yield return Of(x => x.At.Month);
        yield return Of(x => x.At.Day);
        yield return Of(x => x.At.Hour);
        yield return Of(x => x.At.Minute);
        yield return Of(x => x.At.Second);
        yield return Of(x => x.At.Millisecond);
        yield return Of(x => x.At.DayOfYear);
        yield return Of(x => x.At.DayOfWeek);
        yield return Of(x => x.At.Date);
        yield return Of(x => x.At.TimeOfDay);
        yield return Of(x => x.At.Date == new DateTime(2024, 2, 29));
        yield return Of(x => x.At.Date < x.At);
        yield return Of(x => x.At.Date.AddDays(1));
        yield return Of(x => x.At.Date.AddHours(1.5));
        yield return Of(x => x.At.AddDays(1));
        yield return Of(x => x.At.AddDays(1.5));
        yield return Of(x => x.At.AddHours(-0.5));
        yield return Of(x => x.At.AddMinutes(90));
        yield return Of(x => x.At.AddSeconds(0.25));
        yield return Of(x => x.At.AddMilliseconds(5));
        yield return Of(x => x.At.AddMonths(1));
        yield return Of(x => x.At.AddYears(-1));
        yield return Of(x => x.At.AddDays(x.M));
        yield return Of(x => x.On.Year);
        yield return Of(x => x.On.DayOfYear);
        yield return Of(x => x.On.DayOfWeek);
        yield return Of(x => x.On.Month);
        yield return Of(x => x.On.Day);
        yield return Of(x => x.Clock.Hour);
        yield return Of(x => x.Clock.Minute);
        yield return Of(x => x.Clock.Millisecond);
        yield return Of(x => x.Clock.Second);
        yield return Of(x => x.Span.Hours);
        yield return Of(x => x.Span.Minutes);
        yield return Of(x => x.Span.Seconds);
        yield return Of(x => x.Span.Milliseconds);
        yield return Of(x => x.Span.TotalDays);
        yield return Of(x => x.Span.TotalHours);
        yield return Of(x => x.Span.TotalMinutes);
        yield return Of(x => x.Span.TotalSeconds);
    }

    #endregion

    #region Not Translated Tests

    private static IEnumerable<TestCaseData> NotTranslated()
    {
        yield return Refused(x => x.On.AddDays(1));
        yield return Refused(x => x.On.AddMonths(-1));
        yield return Refused(x => x.On.AddYears(1));
        yield return Refused(x => DateOnly.FromDateTime(x.At));
        yield return Refused(x => x.Clock.AddHours(1));
        yield return Refused(x => x.Clock.AddMinutes(-90));
        yield return Refused(x => TimeOnly.FromDateTime(x.At));
        yield return Refused(x => x.Span.TotalMilliseconds);
        yield return Refused(x => x.Span.Days);
    }

    #endregion

    #region Tests

    [TestCaseSource(nameof(Numbers))]
    [TestCaseSource(nameof(Texts))]
    [TestCaseSource(nameof(Times))]
    public async Task TheDatabaseAnswersWhatDotNetAnswersTestAsync(Func<TranslatedFunctionsTests, Task> check)
    {
        await check(this);
    }

    /// <summary>
    /// What the provider does not translate is refused by EF where the database would need it, and not
    /// answered wrongly. Whoever adds a translation moves the line to the lists above.
    /// </summary>
    [TestCaseSource(nameof(NotTranslated))]
    public async Task WhatIsNotTranslatedIsRefusedTestAsync(Func<TranslatedFunctionsTests, Task> check)
    {
        await check(this);
    }

    [Test]
    public async Task TheLeastOfARowIsAskedOfTheDatabaseTestAsync()
    {
        await using var context = Open();

        var query = context.Samples
            .Where(sample => Math.Min(sample.N, sample.M) < EF.Functions.Greatest(sample.Id, 0, -5))
            .Select(sample => sample.Id);

        Assert.That(query.ToQueryString(), Does.Contain("LEAST(").And.Contain("GREATEST("));
        Assert.That(
            await query.ToListAsync(),
            Is.EquivalentTo(SAMPLES.Where(sample => Math.Min(sample.N, sample.M) < sample.Id).Select(sample => sample.Id)));
    }

    /// <summary>
    /// Where the answers differ: <c>StartsWith</c> and <c>EndsWith</c> are a <c>LIKE</c>, which takes an upper
    /// case letter for a lower case one, and <c>Contains</c> is an <c>INSTR</c>, which does not.
    /// </summary>
    [Test]
    public async Task TheBeginningIsFoundInAnyCaseAndThePartIsNotTestAsync()
    {
        await using var context = Open();

        var written = SAMPLES.Count(sample => sample.S.StartsWith("hello"));
        var inAnyCase = SAMPLES.Count(sample => sample.S.StartsWith("hello", StringComparison.OrdinalIgnoreCase));

        Assert.That(inAnyCase, Is.GreaterThan(written));
        Assert.That(await context.Samples.CountAsync(sample => sample.S.StartsWith("hello")), Is.EqualTo(inAnyCase));
        Assert.That(
            await context.Samples.CountAsync(sample => sample.S.Contains("hello")),
            Is.EqualTo(SAMPLES.Count(sample => sample.S.Contains("hello"))));
    }

    #endregion

    #region Tools

    private static TestCaseData Of<T>(Expression<Func<Sample, T>> expression)
    {
        return new TestCaseData((Func<TranslatedFunctionsTests, Task>)(tests => tests.CompareAsync(expression)))
            .SetArgDisplayNames(expression.Body.ToString());
    }

    private static TestCaseData Refused<T>(Expression<Func<Sample, T>> expression)
    {
        return new TestCaseData((Func<TranslatedFunctionsTests, Task>)(tests => tests.RefusedAsync(expression)))
            .SetArgDisplayNames(expression.Body.ToString());
    }

    private async Task RefusedAsync<T>(Expression<Func<Sample, T>> expression)
    {
        await using var context = Open();

        Assert.That(
            async () => await context.Samples.OrderBy(expression).ToListAsync(),
            Throws.InvalidOperationException.With.Message.Contains("could not be translated"));
    }

    private async Task CompareAsync<T>(Expression<Func<Sample, T>> expression)
    {
        await using var context = Open();

        // The rows are sorted by the value, which is the database's work. Without that EF works out what it
        // cannot translate by itself, after the rows have come, and .NET would be compared with .NET
        var answered = (await context.Samples
                .OrderBy(expression)
                .Select(Beside(expression))
                .ToListAsync())
            .ToDictionary(answer => answer.Id, answer => answer.Value);

        var expected = SAMPLES.ToDictionary(sample => sample.Id, expression.Compile());

        Assert.That(answered.Keys, Is.EquivalentTo(expected.Keys));
        Assert.Multiple(() =>
        {
            foreach (var (id, value) in expected)
                Assert.That(Shown(answered[id]), Is.EqualTo(Shown(value)), $"row {id}");
        });
    }

    /// <summary>
    /// A value for the comparison: a DOUBLE to twelve digits, for two ways of counting differ behind them.
    /// </summary>
    private static object? Shown(object? value)
    {
        return value is double number ? number.ToString("G12", CultureInfo.InvariantCulture) : value;
    }

    private static Expression<Func<Sample, Answer<T>>> Beside<T>(Expression<Func<Sample, T>> expression)
    {
        var sample = expression.Parameters[0];

        return Expression.Lambda<Func<Sample, Answer<T>>>(
            Expression.MemberInit(
                Expression.New(typeof(Answer<T>)),
                Expression.Bind(typeof(Answer<T>).GetProperty(nameof(Answer<T>.Id))!, Expression.Property(sample, nameof(Sample.Id))),
                Expression.Bind(typeof(Answer<T>).GetProperty(nameof(Answer<T>.Value))!, expression.Body)),
            sample);
    }

    private SampleDbContext Open()
    {
        var options = new DbContextOptionsBuilder<SampleDbContext>()
            .UseWitDb($"Data Source={m_path}")
            .Options;

        return new SampleDbContext(options);
    }

    private sealed class Answer<T>
    {
        public int Id { get; set; }

        public T Value { get; set; } = default!;
    }

    private sealed class Sample
    {
        public int Id { get; set; }

        public int N { get; set; }

        public int M { get; set; }

        public int? O { get; set; }

        public long L { get; set; }

        public long K { get; set; }

        public double D { get; set; }

        public double E { get; set; }

        public decimal C { get; set; }

        public decimal B { get; set; }

        public string S { get; set; } = string.Empty;

        public string T { get; set; } = string.Empty;

        public DateTime At { get; set; }

        public DateOnly On { get; set; }

        public TimeOnly Clock { get; set; }

        public TimeSpan Span { get; set; }
    }

    private sealed class SampleDbContext(DbContextOptions options) : DbContext(options)
    {
        public DbSet<Sample> Samples => Set<Sample>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Sample>(entity =>
            {
                entity.HasKey(sample => sample.Id);
                entity.Property(sample => sample.Id).ValueGeneratedNever();
            });
        }
    }

    #endregion
}
