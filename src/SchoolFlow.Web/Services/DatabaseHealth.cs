using System.Data.Common;
using System.Net;
using SchoolFlow.Web.Data;

namespace SchoolFlow.Web.Services;

/// <summary>
/// Queue #22 (owner, Nov 25, 2026): the site keeps answering when the database is unreachable. It starts
/// even if the database is down (setup is retried in the background by <see cref="DatabaseStartupWorker"/>),
/// and while it is down every page is replaced by a plain, database-free page with a red banner
/// (<see cref="DatabaseOutagePage"/>). Technology is told once per outage by <see cref="DatabaseOutageAlert"/>.
/// </summary>
public sealed class DatabaseHealth
{
    /// <summary>While down, how often a request may ask the database again whether it is back.</summary>
    public static readonly TimeSpan RecheckEvery = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(5);

    private readonly IServiceScopeFactory _scopes;
    private readonly DatabaseOutageAlert _alert;
    private readonly ILogger<DatabaseHealth> _log;
    private readonly SemaphoreSlim _checking = new(1, 1);
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private volatile bool _down;
    private DateTime _lastCheckUtc;

    public DatabaseHealth(IServiceScopeFactory scopes, DatabaseOutageAlert alert, ILogger<DatabaseHealth> log)
    {
        _scopes = scopes;
        _alert = alert;
        _log = log;
    }

    /// <summary>Whether start-up setup (migrations, starter workflows) has finished.</summary>
    public bool Ready => _ready.Task.IsCompleted;
    /// <summary>True while setup has not finished or the last database call failed to connect.</summary>
    public bool IsDown => !Ready || _down;
    public DateTime? DownSinceUtc { get; private set; }
    /// <summary>The last connection error, for admins (System check). Never shown on the public outage page.</summary>
    public string? LastError { get; private set; }

    /// <summary>Background work waits here until the database has been set up.</summary>
    public Task WaitUntilReadyAsync(CancellationToken ct) => _ready.Task.WaitAsync(ct);

    public void MarkReady()
    {
        _ready.TrySetResult();
        MarkUp();
    }

    /// <summary>Asked on every request: cheap while the database is up (no call at all).</summary>
    public async Task<bool> IsDownNowAsync(CancellationToken ct)
    {
        if (!IsDown) return false;
        if (!Ready) return true; // the start-up worker retries setup itself
        if (DateTime.UtcNow - _lastCheckUtc < RecheckEvery) return true;
        if (!await _checking.WaitAsync(0, ct)) return true; // someone else is already asking
        try
        {
            if (DateTime.UtcNow - _lastCheckUtc >= RecheckEvery) await CheckAsync(ct);
        }
        finally { _checking.Release(); }
        return IsDown;
    }

    /// <summary>Asks the database whether it answers, and records the result.</summary>
    public async Task<bool> CheckAsync(CancellationToken ct)
    {
        _lastCheckUtc = DateTime.UtcNow;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(CheckTimeout);
            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            if (await db.Database.CanConnectAsync(timeout.Token))
            {
                MarkUp();
                return true;
            }
            ReportFailure(new InvalidOperationException("The database did not accept a connection."));
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            ReportFailure(ex);
        }
        return false;
    }

    /// <summary>
    /// A page threw something that looks like a database error. Returns true if the database really is
    /// unreachable (show the outage page); false if it answers, so the error was something else.
    /// </summary>
    public async Task<bool> ConfirmFailureAsync(CancellationToken ct) => !await CheckAsync(ct);

    public void ReportFailure(Exception ex)
    {
        LastError = Describe(ex);
        _lastCheckUtc = DateTime.UtcNow;
        if (_down) return;
        _down = true;
        DownSinceUtc = DateTime.UtcNow;
        // EventId 2201: the Windows Application event log gets this (the default Windows logging provider
        // records warnings and errors), so the outage is on record even though the database is not.
        _log.LogError(new EventId(2201, "DatabaseDown"), ex, "Greenlight cannot reach its database. Pages show the outage banner until it is back.");
        _alert.OutageStarted(LastError);
    }

    private void MarkUp()
    {
        if (!_down) return;
        _down = false;
        var since = DownSinceUtc;
        DownSinceUtc = null;
        _log.LogWarning(new EventId(2202, "DatabaseBack"), "Greenlight can reach its database again (it was down since {Since:u}).", since);
        _alert.OutageEnded(since);
    }

    /// <summary>Whether an exception came from the database layer (so it is worth asking whether the database is up).</summary>
    public static bool LooksLikeDatabase(Exception? ex)
    {
        for (var e = ex; e is not null; e = e.InnerException)
        {
            if (e is DbException or TimeoutException or System.Net.Sockets.SocketException) return true;
            if (e.GetType().FullName is "Microsoft.EntityFrameworkCore.Storage.RetryLimitExceededException") return true;
        }
        return false;
    }

    private static string Describe(Exception ex)
    {
        var inner = ex;
        while (inner.InnerException is not null && inner is not DbException) inner = inner.InnerException;
        var text = inner.Message;
        return text.Length > 500 ? text[..500] : text;
    }
}

/// <summary>Runs the start-up database setup; if the database was down at start, keeps retrying until it is back.</summary>
public sealed class DatabaseStartupWorker : BackgroundService
{
    private static readonly TimeSpan RetryEvery = TimeSpan.FromSeconds(15);
    private readonly IServiceProvider _services;
    private readonly DatabaseHealth _health;
    private readonly ILogger<DatabaseStartupWorker> _log;

    public DatabaseStartupWorker(IServiceProvider services, DatabaseHealth health, ILogger<DatabaseStartupWorker> log)
    {
        _services = services;
        _health = health;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!_health.Ready && !stoppingToken.IsCancellationRequested)
        {
            try { await Task.Delay(RetryEvery, stoppingToken); }
            catch (OperationCanceledException) { break; }
            try
            {
                DatabaseSetup.Initialize(_services);
                _health.MarkReady();
                _log.LogWarning("Database setup finished after the database came back");
            }
            catch (Exception ex) when (DatabaseHealth.LooksLikeDatabase(ex))
            {
                _health.ReportFailure(ex);
            }
            catch (Exception ex)
            {
                // Not a connection problem (for example a database from an early build): keep the banner up and log it.
                _health.ReportFailure(ex);
                _log.LogError(ex, "Database setup failed");
            }
        }
    }
}

/// <summary>
/// Emails Technology when an outage starts (and when it ends). It cannot use the email outbox, which lives
/// in the database, so it calls Microsoft 365 directly. At most one alert an hour, however often the
/// connection flaps. The address is set only on the server: <c>Alerts:DatabaseDownEmail</c>.
/// </summary>
public sealed class DatabaseOutageAlert
{
    public static readonly TimeSpan AtMostEvery = TimeSpan.FromHours(1);
    private readonly IEmailSender _sender;
    private readonly EmailSettings _email;
    private readonly ILogger<DatabaseOutageAlert> _log;
    private readonly string[] _to;
    private readonly object _gate = new();
    private DateTime _lastSentUtc = DateTime.MinValue;
    private bool _sentForThisOutage;

    public DatabaseOutageAlert(IEmailSender sender, EmailSettings email, IConfiguration config, ILogger<DatabaseOutageAlert> log)
    {
        _sender = sender;
        _email = email;
        _log = log;
        _to = (config["Alerts:DatabaseDownEmail"] ?? "")
            .Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(a => a.Contains('@')).ToArray();
    }

    /// <summary>Whether an alert address is set and email is switched on.</summary>
    public bool CanSend => _to.Length > 0 && _email.IsEnabled;
    public int RecipientCount => _to.Length;

    public void OutageStarted(string error)
    {
        lock (_gate)
        {
            _sentForThisOutage = false;
            if (!CanSend || DateTime.UtcNow - _lastSentUtc < AtMostEvery) return;
            _lastSentUtc = DateTime.UtcNow;
            _sentForThisOutage = true;
        }
        var link = _email.BaseUrl.Length > 0 ? _email.BaseUrl + "/Admin/SystemCheck" : null;
        Send("Greenlight alert: database connection failed", EmailLayout.Alert("Site alert", EmailTones.Red,
            "Greenlight cannot reach its database",
            "Everyone who opens the site sees a red “Database connection failed” banner instead of their pages. It checks again every few seconds and goes back to normal on its own once the database answers.",
            new List<EmailRow> { new("Started", Ui.Local(DateTime.UtcNow).ToString("ddd, MMM d 'at' h:mm tt")), new("Error", error.Length > 600 ? error[..600] + "…" : error) },
            new EmailNote("What to check", "Is SQL Server running, and can the site's app pool account still sign in to it? The Windows Application event log on the web server has the full error.", EmailTones.Red),
            link, "Open System check", SiteSettings.LastDistrictName));
    }

    public void OutageEnded(DateTime? sinceUtc)
    {
        lock (_gate)
        {
            if (!_sentForThisOutage || !CanSend) return;
            _sentForThisOutage = false;
        }
        var since = sinceUtc is DateTime s ? " (down since " + Ui.Local(s).ToString("h:mm tt") + ")" : "";
        Send("Greenlight: database connection is back", EmailLayout.Alert("All clear", EmailTones.Green,
            "Greenlight can reach its database again", $"Greenlight can reach its database again{since}. Pages are back to normal.",
            Array.Empty<EmailRow>(), null, _email.BaseUrl.Length > 0 ? _email.BaseUrl + "/" : null, "Open Greenlight", SiteSettings.LastDistrictName));
    }

    private void Send(string subject, string body)
    {
        _ = Task.Run(async () =>
        {
            foreach (var to in _to)
            {
                try
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                    await _sender.SendAsync(to, subject, body, timeout.Token);
                }
                catch (Exception ex)
                {
                    _log.LogError(ex, "Could not send the database alert email");
                }
            }
        });
    }
}

/// <summary>The page shown instead of any other while the database is down. Uses nothing from the database.</summary>
public static class DatabaseOutagePage
{
    public const string Message = "Database connection failed. Technology has been notified.";

    public static async Task WriteAsync(HttpContext context)
    {
        var response = context.Response;
        response.Clear();
        response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        response.Headers.RetryAfter = "30";
        response.Headers.CacheControl = "no-store";
        if (context.Request.Path.StartsWithSegments("/api"))
        {
            response.ContentType = "application/json; charset=utf-8";
            await response.WriteAsync("{\"error\":\"" + Message + "\"}");
            return;
        }
        if (context.Request.Path.StartsWithSegments("/healthz"))
        {
            response.ContentType = "text/plain; charset=utf-8";
            await response.WriteAsync("database down");
            return;
        }
        response.ContentType = "text/html; charset=utf-8";
        // No scripts (CSP) and no database: the page reloads itself every 30 seconds, so people see the
        // site come back without doing anything.
        await response.WriteAsync("""
            <!DOCTYPE html>
            <html lang="en">
            <head>
            <meta charset="utf-8" />
            <meta name="viewport" content="width=device-width, initial-scale=1" />
            <meta http-equiv="refresh" content="30" />
            <title>Database connection failed · Greenlight</title>
            <link rel="stylesheet" href="/css/app.css" />
            </head>
            <body class="outage">
            <div class="outage-banner" role="alert">
              <svg viewBox="0 0 24 24" aria-hidden="true"><path d="M12 3 2 21h20L12 3Zm0 6v5m0 3v.5" fill="none" stroke="currentColor" stroke-width="2.4" stroke-linecap="round" stroke-linejoin="round"/></svg>
              <span>Database connection failed. Technology has been notified.</span>
            </div>
            <main class="outage-main">
              <h1>Greenlight is temporarily unavailable</h1>
              <p>Your requests and approvals are safe. Nothing you have already sent is lost.</p>
              <p>This page checks again every 30 seconds and opens Greenlight as soon as the database is back.
              If you were in the middle of a form, wait a few minutes before sending it again.</p>
              <p><a class="btn primary" href="/">Try again now</a></p>
            </main>
            </body>
            </html>
            """);
    }
}
