using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using SchoolFlow.Web.Data;

namespace SchoolFlow.Web.Services;

/// <summary>
/// Queue #45 (Dec 1, 2026): fetches the State Department's foreign per diem rates from its website. The rates page
/// (per_diem_action.asp) shows every place when the form is posted with CountryCode=0000 ("*All Locations*"); with no
/// country it shows "No data found". The page is about 450 KB with about 1,080 rows (checked Dec 1, 2026).
/// </summary>
public sealed class StateDeptPerDiemClient
{
    public const string DefaultUrl = "https://allowances.state.gov/web920/per_diem_action.asp";
    private const int MaxBytes = 20_000_000;
    private readonly HttpClient _http;

    public StateDeptPerDiemClient(HttpClient http, IConfiguration config, bool isDevelopment)
    {
        _http = http;
        var url = config["ForeignPerDiem:Url"];
        Url = string.IsNullOrWhiteSpace(url) ? DefaultUrl : url.Trim();
        // On by default on a real site; off on a development copy (no outside calls while testing).
        var auto = config["ForeignPerDiem:AutoUpdate"];
        AutoUpdate = bool.TryParse(auto, out var on) ? on : !isDevelopment;
    }

    public string Url { get; }
    public bool AutoUpdate { get; }

    public sealed record Fetched(ForeignPerDiemFile.Result Read, DateTime? Published);

    public async Task<Fetched> FetchAsync(CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Url)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["MenuHide"] = "1", ["CountryCode"] = "0000" }),
        };
        request.Headers.UserAgent.ParseAdd("Greenlight-SchoolWorkflow/1.0");
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"The State Department's page answered {(int)response.StatusCode} {response.ReasonPhrase}.");
        await using var body = await response.Content.ReadAsStreamAsync(ct);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int n;
        while ((n = await body.ReadAsync(chunk, ct)) > 0)
        {
            buffer.Write(chunk, 0, n);
            if (buffer.Length > MaxBytes) throw new InvalidDataException("The State Department's page was unexpectedly large; nothing was read.");
        }
        // The page is sent as Windows-1252 text; Latin-1 reads its letters the same way for these names and numbers.
        var html = Encoding.Latin1.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
        return Parse(html);
    }

    public static Fetched Parse(string html) =>
        new(ForeignPerDiemFile.Parse(ForeignPerDiemFile.ParseHtml(html)), PublicationDate(html));

    private static readonly Regex Publication = new(@"Publication\s+Date:\s*(\d{1,2}/\d{1,2}/\d{4})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>"Publication Date: 12/01/2026" on the page → Dec 1, 2026.</summary>
    public static DateTime? PublicationDate(string html)
    {
        var m = Publication.Match(html);
        return m.Success && DateTime.TryParseExact(m.Groups[1].Value, "M/d/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
    }
}

/// <summary>Loads the fetched rates into the table (queue #45); used by the monthly job, "Update now" and nothing else.</summary>
public sealed class ForeignPerDiemUpdater
{
    public const string By = "State Department website";
    private readonly AppDbContext _db;
    private readonly ForeignPerDiemStore _store;
    private readonly StateDeptPerDiemClient _client;
    private readonly AuditService _audit;

    public ForeignPerDiemUpdater(AppDbContext db, ForeignPerDiemStore store, StateDeptPerDiemClient client, AuditService audit)
    {
        _db = db;
        _store = store;
        _client = client;
        _audit = audit;
    }

    public sealed record Outcome(bool Changed, string Message);

    /// <summary>First day of this month, local time.</summary>
    public static DateTime MonthStart(DateTime nowUtc)
    {
        var local = Ui.Local(nowUtc);
        return new DateTime(local.Year, local.Month, 1);
    }

    /// <summary>
    /// True when the rates in use were loaded (fetched or uploaded) before this month began, or were fetched this month
    /// but are still last month's publication (the new one was not out yet).
    /// </summary>
    public async Task<bool> NeedsUpdateAsync(DateTime nowUtc, CancellationToken ct)
    {
        var loaded = await _db.Settings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == ForeignPerDiemStore.UploadedSetting, ct);
        if (loaded is null || Ui.Local(loaded.UpdatedAt) < MonthStart(nowUtc)) return true;
        return await PublishedAsync(ct) is DateTime p && p < MonthStart(nowUtc);
    }

    /// <summary>The publication date of the fetched rates in use, or null after an upload.</summary>
    public async Task<DateTime?> PublishedAsync(CancellationToken ct)
    {
        var stored = await _db.Settings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == ForeignPerDiemStore.PublishedSetting, ct);
        return DateTime.TryParseExact(stored?.Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
    }

    /// <summary>
    /// Fetches the page and replaces the rates. Last month's publication is loaded only when nothing real is loaded yet
    /// (the State Department sometimes publishes a little after the 1st); otherwise the job simply tries again later.
    /// Anything wrong with the page leaves the rates in use as they are.
    /// </summary>
    public async Task<Outcome> UpdateAsync(DateTime nowUtc, string actorEmail, string actorName, CancellationToken ct)
    {
        var fetched = await _client.FetchAsync(ct);
        var (countries, places, effective, error) = ForeignPerDiemFile.Check(fetched.Read);
        if (error is not null) throw new InvalidDataException("The State Department's page could not be read: " + error + " The rates in use were not changed.");

        var storedDate = await PublishedAsync(ct);
        var anyReal = await _db.Settings.AsNoTracking().AnyAsync(s => s.Key == ForeignPerDiemStore.UploadedSetting, ct);
        var published = fetched.Published;
        if (anyReal && published is DateTime p && p < MonthStart(nowUtc) && storedDate is DateTime s0 && p <= s0)
            return new(false, $"The State Department has not published this month's rates yet (latest: {p:MMM d, yyyy}). Will try again later.");

        var summary = $"{By}{(published is DateTime pd ? $" (published {pd:MMM d, yyyy})" : "")}: {places:N0} places in {countries:N0} countries"
            + (effective is DateTime e ? $", latest rates effective {e:MMM d, yyyy}" : "") + ".";
        await _store.ReplaceAsync(fetched.Read.Rows, summary, actorEmail, ct, published);
        _audit.Record(actorEmail, actorName, "rate.foreign_fetched", "International per diem rates",
            summary + (fetched.Read.Skipped > 0 ? $" {fetched.Read.Skipped} incomplete rows skipped." : ""));
        await _db.SaveChangesAsync(ct);
        return new(true, $"Loaded {places:N0} places in {countries:N0} countries" + (published is DateTime p2 ? $" (published {p2:MMM d, yyyy})." : "."));
    }
}

/// <summary>Every 6 hours: when the rates in use are from before this month, fetch the new ones (queue #45).</summary>
public sealed class ForeignPerDiemWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<ForeignPerDiemWorker> _log;
    private readonly DatabaseHealth _health;
    private readonly JobHeartbeats _beats;
    private readonly StateDeptPerDiemClient _client;

    public ForeignPerDiemWorker(IServiceScopeFactory scopes, ILogger<ForeignPerDiemWorker> log, DatabaseHealth health, JobHeartbeats beats, StateDeptPerDiemClient client)
    {
        _scopes = scopes;
        _log = log;
        _health = health;
        _beats = beats;
        _client = client;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_client.AutoUpdate)
        {
            _beats.Off(JobHeartbeats.ForeignRates, "Off (ForeignPerDiem:AutoUpdate): upload the rates on Admin → Rates each month.");
            return;
        }
        var first = JobHeartbeats.Jobs.First(j => j.Key == JobHeartbeats.ForeignRates);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(first.FirstAfter, stoppingToken);
                await _health.WaitUntilReadyAsync(stoppingToken);
                while (_health.IsDown) await Task.Delay(TimeSpan.FromMinutes(5), stoppingToken);
                using var scope = _scopes.CreateScope();
                var updater = scope.ServiceProvider.GetRequiredService<ForeignPerDiemUpdater>();
                var now = DateTime.UtcNow;
                if (!await updater.NeedsUpdateAsync(now, stoppingToken))
                    _beats.Ran(JobHeartbeats.ForeignRates, "This month's rates are loaded.");
                else
                {
                    var outcome = await updater.UpdateAsync(now, "system", ForeignPerDiemUpdater.By, stoppingToken);
                    if (outcome.Changed) _log.LogInformation("International per diem rates updated: {Message}", outcome.Message);
                    _beats.Ran(JobHeartbeats.ForeignRates, outcome.Message);
                }
                await Task.Delay(first.Every - first.FirstAfter, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                _beats.Failed(JobHeartbeats.ForeignRates, ex);
                _log.LogWarning(ex, "International per diem update failed");
                try { await Task.Delay(TimeSpan.FromHours(1), stoppingToken); } catch (OperationCanceledException) { break; }
            }
        }
    }
}
