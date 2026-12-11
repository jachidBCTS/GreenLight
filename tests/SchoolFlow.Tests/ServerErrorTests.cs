using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using SchoolFlow.Web.Data;
using SchoolFlow.Web.Services;

namespace SchoolFlow.Tests;

/// <summary>Queue #111–#113 (Dec 11, 2026): error reference code, Recent errors list, error alert email.</summary>
public sealed class ServerErrorTests : IDisposable
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly ServiceProvider _services;
    private readonly FakeSender _sender = new();

    public ServerErrorTests()
    {
        _connection.Open();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Email:Mode"] = "Graph", ["Email:From"] = "no-reply@school.org", ["Email:BaseUrl"] = "https://flow.school.org/",
            ["AzureAd:TenantId"] = "tenant-1", ["AzureAd:ClientId"] = "client-1", ["AzureAd:ClientSecret"] = "secret-1",
            ["Alerts:DatabaseDownEmail"] = "alerts@school.org",
        }).Build();
        var services = new ServiceCollection();
        services.AddDbContext<AppDbContext>(o => o.UseSqlite(_connection));
        services.AddSingleton<IConfiguration>(config);
        services.AddSingleton(new EmailSettings(config));
        services.AddSingleton<IEmailSender>(_sender);
        services.AddLogging();
        services.AddSingleton<ServerErrorAlert>();
        services.AddSingleton<ServerErrorLog>();
        _services = services.BuildServiceProvider();
        using var scope = _services.CreateScope();
        scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreated();
    }

    public void Dispose()
    {
        _services.Dispose();
        _connection.Dispose();
    }

    [Fact]
    public void Code_IsShortAndEasyToReadOut()
    {
        var codes = Enumerable.Range(0, 200).Select(_ => ServerErrorLog.NewCode()).ToList();
        Assert.All(codes, c => Assert.Matches("^[A-HJKMNP-Z2-9]{3}-[A-HJKMNP-Z2-9]{3}$", c));
        Assert.True(codes.Distinct().Count() > 190);
    }

    [Fact]
    public void Summary_BlanksStudentNumbersAndEmails_AndKeepsTheFirstLine()
    {
        var text = ServerErrorLog.Summarize(new InvalidOperationException("Student 1234567 for someone@school.org failed\n   at Somewhere()"));
        Assert.Equal("InvalidOperationException: Student [number] for [email] failed", text);
        Assert.Equal("/Requests/42", ServerErrorLog.Redact("/Requests/42"));
    }

    [Fact]
    public async Task Record_SavesARow_DropsOldOnes_AndEmailsOnceAnHour()
    {
        using (var scope = _services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.ServerErrors.Add(new ServerError { AtUtc = DateTime.UtcNow.AddDays(-31), Code = "OLD-OLD", Method = "GET", Path = "/", Summary = "old" });
            await db.SaveChangesAsync();
        }
        var log = _services.GetRequiredService<ServerErrorLog>();
        var first = await log.RecordAsync(new InvalidOperationException("Boom"), "POST", "/Requests/7", "teacher@school.org");
        var second = await log.RecordAsync(new InvalidOperationException("Boom again"), "GET", "/", null);

        using (var scope = _services.CreateScope())
        {
            var rows = await scope.ServiceProvider.GetRequiredService<AppDbContext>().ServerErrors.OrderBy(e => e.Id).ToListAsync();
            Assert.Equal(new[] { first, second }, rows.Select(r => r.Code));
            Assert.Equal("teacher@school.org", rows[0].Person);
            Assert.Equal("/Requests/7", rows[0].Path);
            Assert.Null(rows[1].Person);
        }
        await Task.Delay(200); // the alert is sent in the background
        var sent = Assert.Single(_sender.Sent);
        Assert.Equal("alerts@school.org", sent.To);
        Assert.Contains(first, sent.Subject);

        // The second error in the hour is counted and goes in the next email.
        var alert = _services.GetRequiredService<ServerErrorAlert>();
        Assert.False(alert.ErrorHappened("AAA-AAA", DateTime.UtcNow, "GET /", "x"));
        Assert.True(alert.ErrorHappened("BBB-BBB", DateTime.UtcNow.AddHours(2), "GET /", "x"));
        await Task.Delay(200);
        Assert.Contains("2 more errors", _sender.Sent.Last().Html);
    }

    private sealed class FakeSender : IEmailSender
    {
        public List<(string To, string Subject, string Html)> Sent { get; } = new();
        public Task SendAsync(string to, string subject, string htmlBody, CancellationToken ct)
        {
            lock (Sent) Sent.Add((to, subject, htmlBody));
            return Task.CompletedTask;
        }
    }
}
