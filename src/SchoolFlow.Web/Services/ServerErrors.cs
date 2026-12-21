using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.EntityFrameworkCore;
using SchoolFlow.Web.Data;

namespace SchoolFlow.Web.Services;

/// <summary>
/// Queue #111–#113 (Dec 11, 2026): what happens when a page fails with an unexpected error.
/// Each error gets a short reference code (shown on the "Something went wrong" page and written to the
/// Windows event log, EventId 2210), a row in the "Recent errors" list on Admin → System check (kept 30
/// days, no student details) and, at most once an hour, an email to the alert address.
/// </summary>
public sealed class ServerErrorLog
{
    public const int EventIdNumber = 2210;
    public static readonly TimeSpan KeepFor = TimeSpan.FromDays(30);
    /// <summary>A crash loop must not fill the database: at most this many rows an hour (the event log still gets every one).</summary>
    public const int MaxRowsPerHour = 60;
    public const string ItemKey = "SchoolFlow.ErrorCode";
    private const string CodeLetters = "ABCDEFGHJKMNPQRSTUVWXYZ23456789"; // no 0/O, 1/I/L: easy to read out over the phone

    private readonly IServiceScopeFactory _scopes;
    private readonly ServerErrorAlert _alert;
    private readonly ILogger<ServerErrorLog> _log;
    private readonly object _gate = new();
    private DateTime _hourStartUtc = DateTime.MinValue;
    private int _rowsThisHour;

    public ServerErrorLog(IServiceScopeFactory scopes, ServerErrorAlert alert, ILogger<ServerErrorLog> log)
    {
        _scopes = scopes;
        _alert = alert;
        _log = log;
    }

    /// <summary>A new reference code, for example "K7Q-4MD".</summary>
    public static string NewCode()
    {
        Span<char> c = stackalloc char[7];
        for (var i = 0; i < 7; i++) c[i] = i == 3 ? '-' : CodeLetters[System.Security.Cryptography.RandomNumberGenerator.GetInt32(CodeLetters.Length)];
        return new string(c);
    }

    /// <summary>
    /// The first line of the error, without anything that could be a student ID or an email address
    /// (long runs of digits and addresses are blanked), at most 300 characters.
    /// </summary>
    public static string Summarize(Exception ex)
    {
        var inner = ex;
        while (inner.InnerException is not null && inner is AggregateException or System.Reflection.TargetInvocationException) inner = inner.InnerException;
        var first = (inner.Message ?? "").Split('\n')[0].Trim();
        first = Redact(first);
        var text = inner.GetType().Name + ": " + first;
        return text.Length > 300 ? text[..300] + "…" : text;
    }

    private static readonly Regex Emails = new(@"[^\s@'""<>()]+@[^\s@'""<>()]+", RegexOptions.Compiled);
    private static readonly Regex LongNumbers = new(@"\d{5,}", RegexOptions.Compiled);
    /// <summary>Scan fix: "token=…", "password=…" and the like in a query string are hidden too.</summary>
    private static readonly Regex Secrets = new(@"(?i)\b(secret|password|passwd|pwd|token|access_token|apikey|api_key|key|sig|signature|code)=[^&\s#]*", RegexOptions.Compiled);
    public static string Redact(string text) => LongNumbers.Replace(Emails.Replace(Secrets.Replace(text, "$1=[hidden]"), "[email]"), "[number]");

    /// <summary>The path as stored: redacted first, then clipped to the column's 200 characters (redacting can make it longer).</summary>
    public static string StoredPath(string path)
    {
        path = Redact(path.Length > 2000 ? path[..2000] : path);
        return path.Length > 200 ? path[..200] : path;
    }

    /// <summary>Records one error; never throws (the error page must still show).</summary>
    public async Task<string> RecordAsync(Exception ex, string method, string path, string? person)
    {
        var code = NewCode();
        var summary = Summarize(ex);
        path = StoredPath(path);
        // The full error (with its stack) goes to the event log with the code, so the two can be matched.
        _log.LogError(new EventId(EventIdNumber, "ServerError"), ex, "Greenlight error {Code} on {Method} {Path} for {Person}", code, method, path, person ?? "(signed out)");
        var atUtc = DateTime.UtcNow;
        bool keepRow;
        lock (_gate)
        {
            if (atUtc - _hourStartUtc >= TimeSpan.FromHours(1)) { _hourStartUtc = atUtc; _rowsThisHour = 0; }
            keepRow = ++_rowsThisHour <= MaxRowsPerHour;
        }
        if (keepRow)
        {
            try
            {
                using var scope = _scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                db.ServerErrors.Add(new ServerError { AtUtc = atUtc, Code = code, Method = method.Length > 10 ? method[..10] : method, Path = path, Person = person is { Length: > 320 } ? person[..320] : person, Summary = summary });
                await db.SaveChangesAsync();
                await db.ServerErrors.Where(e => e.AtUtc < atUtc - KeepFor).ExecuteDeleteAsync();
            }
            catch (Exception saveError)
            {
                _log.LogWarning(saveError, "Could not save error {Code} to the recent errors list", code);
            }
        }
        _alert.ErrorHappened(code, atUtc, method + " " + path, summary);
        return code;
    }
}

/// <summary>
/// Queue #113: emails the alert address (<c>Alerts:DatabaseDownEmail</c>, the same Technology contact as the
/// database alert) when server errors happen, at most once an hour. Errors in between are counted and the
/// count goes in the next email. Sent directly through Microsoft 365, like the database alert, because the
/// error may be in the email outbox itself.
/// </summary>
public sealed class ServerErrorAlert
{
    public static readonly TimeSpan AtMostEvery = TimeSpan.FromHours(1);
    private readonly IEmailSender _sender;
    private readonly EmailSettings _email;
    private readonly ILogger<ServerErrorAlert> _log;
    private readonly string[] _to;
    private readonly object _gate = new();
    private DateTime _lastSentUtc = DateTime.MinValue;
    private int _missed;

    public ServerErrorAlert(IEmailSender sender, EmailSettings email, IConfiguration config, ILogger<ServerErrorAlert> log)
    {
        _sender = sender;
        _email = email;
        _log = log;
        _to = (config["Alerts:DatabaseDownEmail"] ?? "")
            .Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(a => a.Contains('@')).ToArray();
    }

    public bool CanSend => _to.Length > 0 && _email.IsEnabled;

    /// <summary>For tests: whether an email went out for this error.</summary>
    public bool ErrorHappened(string code, DateTime atUtc, string where, string summary)
    {
        int earlier;
        lock (_gate)
        {
            if (!CanSend) return false;
            if (atUtc - _lastSentUtc < AtMostEvery) { _missed++; return false; }
            _lastSentUtc = atUtc;
            earlier = _missed;
            _missed = 0;
        }
        var rows = new List<EmailRow>
        {
            new("When", Ui.Local(atUtc).ToString("ddd, MMM d 'at' h:mm tt")),
            new("Reference", code),
            new("Page", where),
            new("Error", summary),
        };
        if (earlier > 0) rows.Add(new("Since the last alert", $"{earlier} more error{(earlier == 1 ? "" : "s")} (not emailed one by one)"));
        var link = _email.BaseUrl.Length > 0 ? _email.BaseUrl + "/Admin/SystemCheck#errors" : null;
        var body = EmailLayout.Alert("Site alert", EmailTones.Red, "Greenlight had a server error",
            "Someone saw the “Something went wrong” page. More errors in the next hour are counted but not emailed one by one; System check lists them all.",
            rows,
            new EmailNote("What to check", "Admin → System check → Recent errors lists each one. The Windows Application event log on the web server has the full error: search for the reference code.", EmailTones.Red),
            link, "Open System check", SiteSettings.LastDistrictName);
        _ = Task.Run(async () =>
        {
            foreach (var to in _to)
            {
                try
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                    await _sender.SendAsync(to, "Greenlight alert: server error " + code, body, timeout.Token);
                }
                catch (Exception ex)
                {
                    _log.LogError(ex, "Could not send the server error alert email");
                }
            }
        });
        return true;
    }
}

/// <summary>Runs before the "Something went wrong" page: records the error and hands the code to the page.</summary>
public sealed class ServerErrorHandler : IExceptionHandler
{
    private readonly ServerErrorLog _errors;
    public ServerErrorHandler(ServerErrorLog errors) => _errors = errors;

    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken ct)
    {
        if (context.RequestAborted.IsCancellationRequested) return false;
        var person = context.User.Identity?.IsAuthenticated == true ? context.User.Email() : null;
        // By now the request already points at /Error; the page that failed is kept on the exception feature.
        var path = context.Features.Get<IExceptionHandlerPathFeature>()?.Path ?? context.Request.Path.Value ?? "/";
        context.Items[ServerErrorLog.ItemKey] = await _errors.RecordAsync(exception, context.Request.Method, path, person);
        context.Items[ServerErrorLog.ItemKey + ".At"] = DateTime.UtcNow;
        return false; // the exception handler then shows /Error as before
    }
}
