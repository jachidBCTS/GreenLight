using Microsoft.EntityFrameworkCore;
using SchoolFlow.Core.Workflows;
using SchoolFlow.Web.Data;

namespace SchoolFlow.Web.Services;

/// <summary>
/// How long requests are kept. The owner's policy: requests and their files for 7 years, the audit
/// log forever. <c>Retention:Years</c> can change the period; 0 switches deletion off.
/// </summary>
public sealed class RetentionService
{
    public const int DefaultYears = 7;
    private const int BatchSize = 100;
    private readonly AppDbContext _db;
    private readonly AttachmentService _files;
    private readonly IConfiguration _config;

    public RetentionService(AppDbContext db, AttachmentService files, IConfiguration config)
    {
        _db = db;
        _files = files;
        _config = config;
    }

    /// <summary>Years a request is kept after its last activity; 0 means requests are never deleted.</summary>
    public int Years => int.TryParse(_config["Retention:Years"], out var years) ? Math.Clamp(years, 0, 100) : DefaultYears;

    public sealed record PurgeResult(int Requests, int Files, int Notifications, int Drafts, int TestRequests = 0, int ReadNotifications = 0)
    {
        public bool Any => Requests + Files + Notifications + Drafts + TestRequests + ReadNotifications > 0;
    }

    /// <summary>
    /// Queue #74 (owner, Dec 4, 2026): a notification is removed this long after it was read (the request keeps its
    /// own history). Unread ones stay, and so do ones whose email has not gone out yet (pending, or held for the
    /// daily summary).
    /// </summary>
    public static readonly TimeSpan KeepReadNotificationsFor = TimeSpan.FromDays(7);

    /// <summary>Test requests (queue #28) are deleted this long after they were started, whatever their state.</summary>
    public static readonly TimeSpan KeepTestRequestsFor = TimeSpan.FromDays(7);

    /// <summary>The app's definition cache, told which shared definitions were removed (null in tests).</summary>
    public DefinitionStore? Definitions { get; init; }

    public sealed record DeleteResult(int Requests, int Files, DateTime? Oldest, DateTime? Newest);

    /// <summary>
    /// Permanently deletes the requests <paramref name="which"/> picks, with their history, approvals,
    /// discussion and uploaded files, then shared definitions no request uses any more. Used by the
    /// retention policy, the test-request clean-up and the go-live clear-out.
    /// </summary>
    public async Task<DeleteResult> DeleteRunsAsync(System.Linq.Expressions.Expression<Func<WorkflowRun, bool>> which, DateTime nowUtc, CancellationToken ct)
    {
        int requests = 0, files = 0;
        DateTime? oldest = null, newest = null;
        while (true)
        {
            var batch = await _db.Runs.Where(which).OrderBy(r => r.Id).Take(BatchSize)
                .Select(r => new { r.Id, r.UpdatedAt }).ToListAsync(ct);
            if (batch.Count == 0) break;
            var ids = batch.Select(r => r.Id).ToList();
            var attachments = await _db.Attachments.Where(a => a.RunId != null && ids.Contains(a.RunId.Value)).ToListAsync(ct);

            _db.RunEvents.RemoveRange(_db.RunEvents.Where(e => ids.Contains(e.RunId)));
            _db.ApprovalTasks.RemoveRange(_db.ApprovalTasks.Where(t => ids.Contains(t.RunId)));
            _db.RunComments.RemoveRange(_db.RunComments.Where(c => ids.Contains(c.RunId)));
            _db.PdfExports.RemoveRange(_db.PdfExports.Where(x => ids.Contains(x.RunId)));
            _db.RunMemos.RemoveRange(_db.RunMemos.Where(x => ids.Contains(x.RunId)));
            _db.Attachments.RemoveRange(attachments);
            _db.Runs.RemoveRange(_db.Runs.Where(r => ids.Contains(r.Id)));
            await _db.SaveChangesAsync(ct);
            _db.ChangeTracker.Clear();
            // Files go only after the database agrees the request is gone, so a failure never leaves
            // a request pointing at a file that no longer exists.
            _files.DeleteFiles(attachments);

            requests += batch.Count;
            files += attachments.Count;
            var min = batch.Min(r => r.UpdatedAt);
            var max = batch.Max(r => r.UpdatedAt);
            if (oldest is null || min < oldest) oldest = min;
            if (newest is null || max > newest) newest = max;
        }

        // Shared definitions no request uses any more (a day's grace, so one being handed to a new request
        // right now is never removed under it).
        if (requests > 0)
        {
            var graceUtc = nowUtc.AddDays(-1);
            var unused = await _db.RunDefinitions.Where(d => d.CreatedAt < graceUtc && !_db.Runs.Any(r => r.DefinitionId == d.Id)).Select(d => d.Id).ToListAsync(ct);
            foreach (var chunk in unused.Chunk(500))
                await _db.RunDefinitions.Where(d => chunk.Contains(d.Id)).ExecuteDeleteAsync(ct);
            Definitions?.Forget(unused);
        }
        return new DeleteResult(requests, files, oldest, newest);
    }

    /// <summary>
    /// Permanently deletes requests whose last activity is older than the retention period (a request still
    /// in progress is never deleted, however old), and notifications and unfinished drafts of that age;
    /// also test requests older than <see cref="KeepTestRequestsFor"/>. The audit log is never touched,
    /// and each purge adds an entry to it.
    /// </summary>
    public async Task<PurgeResult> PurgeAsync(DateTime nowUtc, CancellationToken ct)
    {
        var testCutoff = nowUtc - KeepTestRequestsFor;
        var tests = await DeleteRunsAsync(r => r.IsTest && r.CreatedAt < testCutoff, nowUtc, ct);
        if (tests.Requests > 0)
        {
            _db.AuditEntries.Add(new AuditEntry
            {
                At = nowUtc, ActorEmail = "", ActorName = "Greenlight (automatic)", Action = "retention.tests",
                Target = "Test requests",
                Detail = $"Deleted {tests.Requests} test request(s) and {tests.Files} file(s) started before {testCutoff:yyyy-MM-dd}.",
            });
            await _db.SaveChangesAsync(ct);
        }

        var readCutoff = nowUtc - KeepReadNotificationsFor;
        var read = await _db.Notifications.Where(n => n.ReadAt != null && n.ReadAt < readCutoff
            && n.EmailStatus != EmailStatus.Pending && n.EmailStatus != EmailStatus.Held).ExecuteDeleteAsync(ct);

        if (Years <= 0) return new PurgeResult(0, 0, 0, 0, tests.Requests, read);
        var cutoff = nowUtc.AddYears(-Years);
        var old = await DeleteRunsAsync(r => r.UpdatedAt < cutoff && (r.Status == RunStatus.Completed || r.Status == RunStatus.Rejected || r.Status == RunStatus.Cancelled || r.Status == RunStatus.Failed), nowUtc, ct);
        int requests = old.Requests, files = old.Files;
        DateTime? oldest = old.Oldest, newest = old.Newest;

        var notifications = await _db.Notifications.Where(n => n.CreatedAt < cutoff).ExecuteDeleteAsync(ct);
        // Files uploaded to a draft are cleared by the daily clean-up once no draft mentions them.
        var drafts = await _db.FormDrafts.Where(d => d.UpdatedAt < cutoff).ExecuteDeleteAsync(ct);

        var result = new PurgeResult(requests, files, notifications, drafts, tests.Requests, read);
        if (requests + files + notifications + drafts > 0)
        {
            _db.AuditEntries.Add(new AuditEntry
            {
                At = nowUtc, ActorEmail = "", ActorName = "Greenlight (automatic)", Action = "retention.purged",
                Target = $"Retention policy ({Years} year{(Years == 1 ? "" : "s")})",
                Detail = $"Deleted {requests} request(s) and {files} file(s)"
                    + (oldest is not null ? $" last active between {oldest:yyyy-MM-dd} and {newest:yyyy-MM-dd}" : "")
                    + $", {notifications} notification(s) and {drafts} unfinished draft(s) older than {cutoff:yyyy-MM-dd}.",
            });
            await _db.SaveChangesAsync(ct);
        }
        return result;
    }
}

/// <summary>Applies the retention policy once a day.</summary>
public sealed class RetentionWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<RetentionWorker> _log;
    private readonly DatabaseHealth _health;
    private readonly JobHeartbeats _beats;

    public RetentionWorker(IServiceScopeFactory scopes, ILogger<RetentionWorker> log, DatabaseHealth health, JobHeartbeats beats)
    {
        _scopes = scopes;
        _log = log;
        _health = health;
        _beats = beats;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromMinutes(20), stoppingToken); // not during start-up
                await _health.WaitUntilReadyAsync(stoppingToken);
                while (_health.IsDown) await Task.Delay(TimeSpan.FromMinutes(5), stoppingToken);
                using var scope = _scopes.CreateScope();
                var result = await scope.ServiceProvider.GetRequiredService<RetentionService>().PurgeAsync(DateTime.UtcNow, stoppingToken);
                if (result.Any)
                    _log.LogInformation("Retention: deleted {Requests} request(s), {Files} file(s), {Notifications} notification(s), {Drafts} draft(s), {Tests} test request(s)",
                        result.Requests, result.Files, result.Notifications, result.Drafts, result.TestRequests);
                _beats.Ran(JobHeartbeats.Retention, result.Any ? $"Last run deleted {result.Requests} old and {result.TestRequests} test request(s)." : "");
                await Task.Delay(TimeSpan.FromHours(24), stoppingToken);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                _beats.Failed(JobHeartbeats.Retention, ex);
                _log.LogError(ex, "Retention pass failed");
                try { await Task.Delay(TimeSpan.FromHours(1), stoppingToken); } catch (OperationCanceledException) { break; }
            }
        }
    }
}
