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

    /// <summary>
    /// Queue #161 (owner, Dec 22, 2026): <paramref name="RunIds"/> and <paramref name="DraftOwners"/> set, with ClearRequests off,
    /// delete just those requests (with their files, memos and notifications) and those people's unsent drafts.
    /// </summary>
    public sealed record Choices(bool ClearRequests, bool ClearSignatures, bool ClearPersonalChains, bool ClearStandIns,
        IReadOnlyCollection<int>? RunIds = null, IReadOnlyCollection<string>? DraftOwners = null);

    /// <summary>One person's requests and drafts, for ticking what to delete.</summary>
    public sealed record PersonGroup(string Email, string Name, List<WorkflowRun> Runs, int Drafts);

    /// <summary>Every request, by who sent it: <paramref name="me"/> first, then by name.</summary>
    public async Task<List<PersonGroup>> ByPersonAsync(string me, CancellationToken ct = default)
    {
        var runs = await _db.Runs.AsNoTracking().OrderByDescending(r => r.Id).Select(WorkflowRun.ListColumns).ToListAsync(ct);
        var drafts = await _db.FormDrafts.AsNoTracking().GroupBy(d => d.OwnerEmail).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        var byPerson = runs.ToLookup(r => r.SubmitterEmail);
        return byPerson.Select(g => g.Key).Union(drafts.Keys).Select(email => new PersonGroup(email,
                byPerson[email].Select(r => r.SubmitterName).FirstOrDefault(n => n.Length > 0) ?? (email.Length > 0 ? email : "No requester (help desk tickets)"),
                byPerson[email].ToList(), drafts.GetValueOrDefault(email)))
            .OrderByDescending(p => p.Email == me).ThenBy(p => p.Name).ToList();
    }

    /// <summary>Deletes the chosen requests and drafts, and what belongs to them.</summary>
    private async Task<string?> ClearChosenAsync(Choices choices, DateTime now, CancellationToken ct)
    {
        var parts = new List<string>();
        var ids = (choices.RunIds ?? Array.Empty<int>()).Distinct().ToList();
        int requests = 0, files = 0, notes = 0;
        foreach (var chunk in ids.Chunk(100))
        {
            var codes = await _db.Runs.AsNoTracking().Where(r => chunk.Contains(r.Id)).Select(r => new { r.Id, r.PublicId }).ToListAsync(ct);
            var links = codes.SelectMany(c => new[] { WorkflowRun.UrlOf(c.PublicId), WorkflowRun.UrlOf(c.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)) }).ToList();
            var deleted = await _retention.DeleteRunsAsync(r => chunk.Contains(r.Id), now, ct);
            requests += deleted.Requests;
            files += deleted.Files;
            notes += await _db.Notifications.Where(n => links.Contains(n.Link)).ExecuteDeleteAsync(ct);
        }
        if (requests > 0) parts.Add($"{requests} chosen request(s) with their history, approvals and discussion, {files} file(s) and {notes} notification(s)");
        var owners = (choices.DraftOwners ?? Array.Empty<string>()).Select(o => o.Trim().ToLowerInvariant()).Where(o => o.Length > 0).Distinct().ToList();
        if (owners.Count > 0)
        {
            var unsent = await _db.Attachments.Where(a => a.RunId == null && owners.Contains(a.OwnerEmail)).ToListAsync(ct);
            _db.Attachments.RemoveRange(unsent);
            await _db.SaveChangesAsync(ct);
            _files.DeleteFiles(unsent);
            var drafts = await _db.FormDrafts.Where(d => owners.Contains(d.OwnerEmail)).ExecuteDeleteAsync(ct);
            parts.Add($"{drafts} draft(s) and {unsent.Count} unsent file(s) of {string.Join(", ", owners)}");
        }
        return parts.Count == 0 ? null : string.Join(", ", parts);
    }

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
        else if (await ClearChosenAsync(choices, now, ct) is string chosen) done.Add(chosen);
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
