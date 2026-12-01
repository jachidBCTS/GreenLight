using System.Net;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using SchoolFlow.Web.Data;
using SchoolFlow.Web.Services;

namespace SchoolFlow.Tests;

/// <summary>Queue #45/#46: the State Department's per diem page (a trimmed copy of the real page, saved Dec 1, 2026).</summary>
public sealed class StateDeptPerDiemTests : IDisposable
{
    private static readonly string SamplePath = Path.Combine(AppContext.BaseDirectory, "Fixtures", "state-perdiem-sample.html");
    private static string Sample => File.ReadAllText(SamplePath, System.Text.Encoding.Latin1);

    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly DbContextOptions<AppDbContext> _options;

    public StateDeptPerDiemTests()
    {
        _connection.Open();
        _options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options;
        using var db = new AppDbContext(_options);
        db.Database.EnsureCreated();
    }

    public void Dispose() => _connection.Dispose();

    [Fact]
    public void ThePage_IsReadRowByRow_WithItsPublicationDate()
    {
        var fetched = StateDeptPerDiemClient.Parse(Sample);
        Assert.Null(fetched.Read.Error);
        Assert.Equal(new DateTime(2026, 12, 1), fetched.Published);
        Assert.Equal(140, fetched.Read.Rows.Count);
        var kabul = fetched.Read.Rows.First(r => r.Location == "Kabul");
        Assert.Equal("AFGHANISTAN", kabul.Country);
        Assert.Equal(0m, kabul.Lodging);
        Assert.Equal(78m, kabul.Meals);
        Assert.Equal(101, kabul.SeasonStart);
        Assert.Equal(1231, kabul.SeasonEnd);
        Assert.Equal(new DateTime(2019, 11, 1), kabul.EffectiveDate);
        var tirana = fetched.Read.Rows.First(r => r.Location == "Tirana");
        Assert.Equal(223m, tirana.Lodging);
        Assert.Equal(126m, tirana.Meals);
        var (countries, _, _, error) = ForeignPerDiemFile.Check(fetched.Read);
        Assert.Null(error);
        Assert.Equal(36, countries);
    }

    [Fact]
    public void TheSavedPage_CanBeUploaded_AsHtml()
    {
        using var stream = new MemoryStream(System.Text.Encoding.Latin1.GetBytes(Sample));
        var read = ForeignPerDiemFile.Read(stream, "per_diem_action.html");
        Assert.Null(read.Error);
        Assert.Equal(140, read.Rows.Count);
    }

    [Fact]
    public void ThePageWithoutAnyRates_IsRefused()
    {
        // What the page shows when no country is chosen.
        var html = "<table><tr><th>Country Name</th><th>Post Name</th><th>Season Begin</th><th>Season End</th><th>Maximum Lodging Rate</th>"
            + "<th>M &amp; IE Rate</th><th>Maximum Per Diem Rate</th><th>Footnote</th><th>Effective Date</th></tr>"
            + "<tr><td colspan='9'>No data found.</td></tr></table>";
        Assert.NotNull(ForeignPerDiemFile.Check(StateDeptPerDiemClient.Parse(html).Read).Error);
    }

    private sealed class PageHandler : HttpMessageHandler
    {
        public string? Body { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Sample) };
        }
    }

    [Fact]
    public async Task TheMonthlyUpdate_LoadsNewRates_AndWaitsForNextMonthsPublication()
    {
        var handler = new PageHandler();
        var client = new StateDeptPerDiemClient(new HttpClient(handler), new ConfigurationBuilder().Build(), isDevelopment: false);
        Assert.True(client.AutoUpdate);
        var cache = new MemoryCache(new MemoryCacheOptions());
        ForeignPerDiemUpdater Updater(AppDbContext db) => new(db, new ForeignPerDiemStore(db, cache), client, new AuditService(db));

        var december = new DateTime(2026, 12, 5, 15, 0, 0, DateTimeKind.Utc);
        using (var db = new AppDbContext(_options))
        {
            Assert.True(await Updater(db).NeedsUpdateAsync(december, default));
            var outcome = await Updater(db).UpdateAsync(december, "system", ForeignPerDiemUpdater.By, default);
            Assert.True(outcome.Changed);
            Assert.Contains("CountryCode=0000", handler.Body);
        }
        using (var db = new AppDbContext(_options))
        {
            Assert.Equal(140, await db.ForeignPerDiemRates.CountAsync());
            Assert.False(await Updater(db).NeedsUpdateAsync(december, default));
            Assert.Equal(new DateTime(2026, 12, 1), await Updater(db).PublishedAsync(default));
            var table = await new ForeignPerDiemStore(db, new MemoryCache(new MemoryCacheOptions())).LoadAsync();
            Assert.NotNull(table.Find("Tirana, Albania"));
            Assert.Contains(await db.AuditEntries.Select(a => a.Action).ToListAsync(), a => a == "rate.foreign_fetched");
        }

        // January: the page still shows December's rates, so nothing is replaced and the job tries again later.
        var january = new DateTime(2027, 1, 2, 15, 0, 0, DateTimeKind.Utc);
        using (var db = new AppDbContext(_options))
        {
            Assert.True(await Updater(db).NeedsUpdateAsync(january, default));
            var outcome = await Updater(db).UpdateAsync(january, "system", ForeignPerDiemUpdater.By, default);
            Assert.False(outcome.Changed);
            Assert.Contains("not published", outcome.Message);
        }
    }

    /// <summary>Like SQL Server's EnableRetryOnFailure: refuses a transaction started outside the strategy.</summary>
    private sealed class RetryingStrategy : ExecutionStrategy
    {
        public RetryingStrategy(ExecutionStrategyDependencies d) : base(d, 3, TimeSpan.FromMilliseconds(10)) { }
        protected override bool ShouldRetryOn(Exception exception) => false;
    }

    [Fact]
    public async Task ReplacingTheRates_WorksOnARetryingDatabaseConnection()
    {
        // Dec 1, 2026: "Update now" failed on the live site ("SqlServerRetryingExecutionStrategy does not support
        // user-initiated transactions").
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(_connection, o => o.ExecutionStrategy(d => new RetryingStrategy(d))).Options;
        var rows = StateDeptPerDiemClient.Parse(Sample).Read.Rows;
        using (var db = new AppDbContext(options))
            await new ForeignPerDiemStore(db, new MemoryCache(new MemoryCacheOptions())).ReplaceAsync(rows, "test", "admin@school.org", default, new DateTime(2026, 12, 1));
        using (var db = new AppDbContext(options))
            Assert.Equal(140, await db.ForeignPerDiemRates.CountAsync());
    }

    [Fact]
    public void AutomaticUpdates_AreOffOnADevelopmentCopy_UnlessSwitchedOn()
    {
        var none = new ConfigurationBuilder().Build();
        Assert.False(new StateDeptPerDiemClient(new HttpClient(), none, isDevelopment: true).AutoUpdate);
        var on = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ForeignPerDiem:AutoUpdate"] = "true" }).Build();
        Assert.True(new StateDeptPerDiemClient(new HttpClient(), on, isDevelopment: true).AutoUpdate);
    }
}
