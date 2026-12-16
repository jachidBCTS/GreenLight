using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using SchoolFlow.Core.Freshservice;
using SchoolFlow.Web.Data;
using SchoolFlow.Web.Services;

namespace SchoolFlow.Web.Pages.Admin;

public class SettingsModel : PageModel
{
    private readonly AppDbContext _db;
    private readonly IFreshserviceClient _freshservice;
    private readonly IConfiguration _config;

    private readonly EmailSettings _email;
    private readonly IEmailSender _sender;
    private readonly AuditService _audit;


    public SettingsModel(AppDbContext db, IFreshserviceClient freshservice, IConfiguration config,
        EmailSettings email, IEmailSender sender, AuditService audit)
    {
        _audit = audit;
        _email = email;
        _sender = sender;
        _db = db;
        _freshservice = freshservice;
        _config = config;
    }

    public bool IsLive => _freshservice.IsLive;
    public string Domain => _config["Freshservice:Domain"] ?? "";
    public bool WebhookEnabled => (_config["Freshservice:WebhookSecret"] ?? "").Length >= 16;
    public string WebhookUrl => $"{Request.Scheme}://{Request.Host}/api/webhooks/freshservice";
    public List<WebhookLog> WebhookLogs { get; private set; } = new();
    public EmailSettings Email => _email;
    public List<Notification> FailedEmails { get; private set; } = new();
    public int PendingEmails { get; private set; }
    public int FailedTotal { get; private set; }
    /// <summary>District name, default email choice and reminder defaults (queue #35/#36).</summary>
    public SiteSettings.Values Site { get; private set; } = new("", null, 2, 0);
    public string? EmailTestResult { get; private set; }
    public bool EmailTestOk { get; private set; }
    public string? TestResult { get; private set; }
    /// <summary>The Freshservice ticket form's fields, when an admin asked to see them.</summary>
    public IReadOnlyList<SchoolFlow.Core.Freshservice.TicketField>? TicketFields { get; private set; }
    public string? TicketFieldsError { get; private set; }
    public IReadOnlyList<(int Value, string Label)>? TicketStatuses { get; private set; }

    public async Task OnPostTicketFieldsAsync(CancellationToken ct)
    {
        try
        {
            TicketFields = await _freshservice.TicketFieldsAsync(ct);
            if (TicketFields.Count == 0) TicketFieldsError = "Freshservice returned no ticket fields.";
            // Also refresh the status names the rest of the site uses.
            var names = HttpContext.RequestServices.GetRequiredService<TicketStatusNames>();
            names.Forget();
            TicketStatuses = await names.AllAsync(ct);
        }
        catch (Exception ex) when (ex is FreshserviceException or HttpRequestException or TaskCanceledException)
        {
            TicketFieldsError = ex is FreshserviceException ? ex.Message : "Could not reach Freshservice. " + ConnectionProblem.LogAndDescribe(Log, "Freshservice", ex);
        }
        await LoadAsync();
    }
    public bool TestOk { get; private set; }
    private ILogger Log => HttpContext.RequestServices.GetRequiredService<ILogger<SettingsModel>>();

    private async Task LoadAsync()
    {
        WebhookLogs = await _db.WebhookLogs.AsNoTracking().OrderByDescending(l => l.Id).Take(10).ToListAsync();
        FailedEmails = await _db.Notifications.AsNoTracking().Where(n => n.EmailStatus == EmailStatus.Failed)
            .OrderByDescending(n => n.Id).Take(8).ToListAsync();
        FailedTotal = await _db.Notifications.CountAsync(n => n.EmailStatus == EmailStatus.Failed);
        PendingEmails = await _db.Notifications.CountAsync(n => n.EmailStatus == EmailStatus.Pending);
        Site = await SiteSettings.LoadAsync(_db);
    }

    /// <summary>Saves the district name, the Help page contact, the email choice new people start with, and the reminder defaults.</summary>
    public async Task<IActionResult> OnPostSiteAsync(string? districtName, string? helpContact, string? defaultDigest, int? remindDays, int? escalateDays, CancellationToken ct)
    {
        var before = await SiteSettings.LoadAsync(_db, ct);
        var after = new SiteSettings.Values((districtName ?? "").Trim(), SiteSettings.ParseDigest(defaultDigest),
            Math.Clamp(remindDays ?? before.RemindDays, 0, 60), Math.Clamp(escalateDays ?? before.EscalateDays, 0, 60), (helpContact ?? "").Trim());
        await SiteSettings.SaveAsync(_db, after, User.DisplayName(), ct);
        after = await SiteSettings.LoadAsync(_db, ct);
        if (after != before)
        {
            _audit.Record(User, "settings.changed", "Emails and reminders",
                $"District name “{after.DistrictName}”, help contact “{after.HelpContact}”, new people get emails {Describe(after.DefaultDigestMinute)}, " +
                $"remind every {after.RemindDays} school day(s), escalate after {(after.EscalateDays == 0 ? "never" : after.EscalateDays + " school day(s)")}.");
            await _db.SaveChangesAsync(ct);
        }
        TempData["Flash"] = "Saved. New emails use these settings.";
        return RedirectToPage(null, null, "site");

        static string Describe(int? minute) => minute is int m ? $"once a day at {DateTime.Today.AddMinutes(m):h:mm tt}" : "right away";
    }

    public async Task OnPostTestEmailAsync(CancellationToken ct)
    {
        var to = User.Email();
        if (!_email.IsEnabled)
        {
            EmailTestResult = "Email is not switched on, so nothing was sent.";
        }
        else
        {
            try
            {
                var card = new EmailCard
                {
                    Tag = "Test email", Tone = EmailTones.Green, Headline = "Greenlight can send email",
                    Intro = "If you are reading this, Greenlight can send email through Microsoft 365. This is how every Greenlight email looks.",
                    Rows = new() { new("Sent by", User.DisplayName()), new("Sent", Ui.Local(DateTime.UtcNow).ToString("ddd, MMM d 'at' h:mm tt")) },
                    Button = "Open Greenlight", Preview = "Greenlight can send email through Microsoft 365.",
                    Why = "You got this because you clicked “Send me a test email” on Admin → Settings.",
                };
                await _sender.SendAsync(to, "Greenlight test email",
                    EmailLayout.Render(card, _email.BaseUrl + "/", _email.BaseUrl, await SiteSettings.DistrictNameAsync(_db, ct)), ct);
                EmailTestResult = $"Sent a test email to {to}. Check the inbox (and junk folder).";
                EmailTestOk = true;
            }
            catch (Exception ex) when (ex is EmailException or HttpRequestException or TaskCanceledException)
            {
                EmailTestResult = ex is EmailException ? ex.Message : "Could not reach Microsoft 365. " + ConnectionProblem.LogAndDescribe(Log, "Email", ex);
            }
        }
        await LoadAsync();
    }

    public Task OnGetAsync() => LoadAsync();

    public async Task OnPostTestAsync(CancellationToken ct)
    {
        try
        {
            TestResult = await _freshservice.TestConnectionAsync(ct);
            TestOk = true;
        }
        catch (Exception ex) when (ex is FreshserviceException or HttpRequestException or TaskCanceledException)
        {
            TestResult = ex is FreshserviceException ? ex.Message : "Could not reach Freshservice. " + ConnectionProblem.LogAndDescribe(Log, "Freshservice", ex);
        }
        await LoadAsync();
    }

    /// <summary>
    /// Queue #123: clears the list of emails that could not be sent. The notifications stay in each person's
    /// Greenlight list; only their email is given up on (marked Cleared, so System check stops counting them).
    /// </summary>
    public async Task<IActionResult> OnPostClearFailedAsync(CancellationToken ct)
    {
        var failed = await _db.Notifications.Where(n => n.EmailStatus == EmailStatus.Failed).ToListAsync(ct);
        foreach (var n in failed) n.EmailStatus = EmailStatus.Cleared;
        if (failed.Count > 0)
            _audit.Record(User, "emails.cleared", "Emails that could not be sent", $"Cleared {failed.Count} email(s) from the list; the notifications stay in Greenlight.");
        await _db.SaveChangesAsync(ct);
        TempData["Flash"] = failed.Count == 0 ? "There were no unsent emails to clear." : $"Cleared {failed.Count} unsent email{(failed.Count == 1 ? "" : "s")}.";
        return RedirectToPage(null, null, "email");
    }
}
