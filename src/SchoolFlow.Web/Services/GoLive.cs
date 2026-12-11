using Microsoft.EntityFrameworkCore;
using SchoolFlow.Web.Data;

namespace SchoolFlow.Web.Services;

/// <summary>
/// Queue #31 (owner's choice, Nov 29, 2026): a one-way "Go live" step on Admin → Settings. Until it is taken
/// the site is in testing mode; taking it can first clear out the test data, then marks the site live for
/// good, after which the clear-out cannot be used again. Everything set up is always kept (workflows and
/// their versions, departments, teams, rates, locations, categories, calendar, shared chains, groups, roles,
/// student access). The audit log is never cleared, and records the step.
/// </summary>
public sealed class GoLiveService
{
    public const string LiveSinceKey = "site.liveSince";
    /// <summary>What the admin types to confirm.</summary>
    public const string ConfirmWord = "GO LIVE";
    private readonly AppDbContext _db;
    private readonly RetentionService _retention;
    private readonly AttachmentService _files;

    public GoLiveService(AppDbContext db, RetentionService retention, AttachmentService files)
    {
        _db = db;
        _retention = retention;
        _files = files;
    }

    public sealed record Status(bool IsLive, DateTime? LiveSinceUtc, string? By);

    public async Task<Status> StatusAsync(CancellationToken ct = default)
    {
        var row = await _db.Settings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == LiveSinceKey, ct);
        return row is null ? new Status(false, null, null) : new Status(true, row.UpdatedAt, row.UpdatedBy);
    }

    /// <summary>What the clear-out would remove, for the page to show before anyone confirms.</summary>
    public sealed record Counts(int Requests, int TestRequests, int Drafts, int Files, int Notifications, int Signatures, int PersonalChains, int StandIns);

    public async Task<Counts> CountAsync(CancellationToken ct = default) => new(
        await _db.Runs.CountAsync(r => !r.IsTest, ct),
        await _db.Runs.CountAsync(r => r.IsTest, ct),
        await _db.FormDrafts.CountAsync(ct),
        await _db.Attachments.CountAsync(ct),
        await _db.Notifications.CountAsync(ct),
        await _db.SignatureImages.CountAsync(ct),
        await _db.ApprovalChains.CountAsync(c => c.OwnerEmail != "", ct),
        await _db.Delegations.CountAsync(ct));

    public sealed record Choices(bool ClearRequests, bool ClearSignatures, bool ClearPersonalChains, bool ClearStandIns);

    /// <summary>Clears what was chosen, then marks the site live. Refused once the site is live.</summary>
    public async Task<(bool Ok, string Message)> GoLiveAsync(string actorEmail, string actorName, Choices choices, string? typed, CancellationToken ct)
    {
        if ((await StatusAsync(ct)).IsLive) return (false, "The site is already live, so test data can no longer be cleared from here.");
        if (!string.Equals((typed ?? "").Trim(), ConfirmWord, StringComparison.OrdinalIgnoreCase))
            return (false, $"Type {ConfirmWord} in the box to confirm.");

        var done = new List<string>();
        var now = DateTime.UtcNow;
        if (choices.ClearRequests)
        {
            var deleted = await _retention.DeleteRunsAsync(r => true, now, ct);
            // Files still on the server from drafts or forms never sent.
            var leftover = await _db.Attachments.ToListAsync(ct);
            _db.Attachments.RemoveRange(leftover);
            await _db.SaveChangesAsync(ct);
            _files.DeleteFiles(leftover);
            var drafts = await _db.FormDrafts.ExecuteDeleteAsync(ct);
            var notifications = await _db.Notifications.ExecuteDeleteAsync(ct);
            await _db.WebhookLogs.ExecuteDeleteAsync(ct);
            await _db.ServerErrors.ExecuteDeleteAsync(ct);
            done.Add($"{deleted.Requests} request(s) with their history, approvals and discussion, {drafts} draft(s), {deleted.Files + leftover.Count} file(s), {notifications} notification(s), the webhook log and the recent errors list");
        }
        if (choices.ClearSignatures)
        {
            await _db.Users.Where(u => u.SignatureImageId != null).ExecuteUpdateAsync(s => s.SetProperty(u => u.SignatureImageId, (int?)null), ct);
            // Pictures already used on a request stay when the requests are kept, or those requests would lose them.
            done.Add($"{await _db.SignatureImages.Where(i => choices.ClearRequests || i.UsedAt == null).ExecuteDeleteAsync(ct)} signature picture(s)");
        }
        if (choices.ClearPersonalChains) done.Add($"{await _db.ApprovalChains.Where(c => c.OwnerEmail != "").ExecuteDeleteAsync(ct)} personal approval chain(s)");
        if (choices.ClearStandIns) done.Add($"{await _db.Delegations.ExecuteDeleteAsync(ct)} away / stand-in entr(ies)");

        _db.Settings.Add(new AppSetting { Key = LiveSinceKey, Value = now.ToString("o"), UpdatedAt = now, UpdatedBy = actorName.Length > 0 ? actorName : actorEmail });
        _db.AuditEntries.Add(new AuditEntry
        {
            At = now, ActorEmail = actorEmail, ActorName = actorName, Action = "site.live", Target = "Greenlight",
            Detail = "Went live (testing mode ended)." + (done.Count > 0 ? " Cleared: " + string.Join("; ", done) + "." : " No test data was cleared."),
        });
        await _db.SaveChangesAsync(ct);
        return (true, done.Count > 0 ? "Greenlight is live. Cleared " + string.Join("; ", done) + "." : "Greenlight is live. Nothing was cleared.");
    }
}
