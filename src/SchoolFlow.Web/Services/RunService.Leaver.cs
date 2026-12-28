using Microsoft.EntityFrameworkCore;
using SchoolFlow.Core;
using SchoolFlow.Core.Workflows;
using SchoolFlow.Web.Data;

namespace SchoolFlow.Web.Services;

/// <summary>Queue #156 and #158: a leaver's own requests (cancel, or give to someone), and steps stuck on people who are away.</summary>
public sealed partial class RunService
{
    /// <summary>
    /// Queue #156: an admin gives a leaver's open request to someone else, who becomes its requester (updates, changes
    /// asked for, tasks for the requester). Refused when that person is asked to approve it. The caller checks the admin.
    /// </summary>
    public async Task<ActionResult> ChangeRequesterAsync(int runId, string from, string to, string adminEmail, string adminName, CancellationToken ct)
    {
        (from, to) = (from.Trim().ToLowerInvariant(), to.Trim().ToLowerInvariant());
        var run = await _db.Runs.FirstOrDefaultAsync(r => r.Id == runId, ct);
        await _defs.FillAsync(_db, run, ct);
        if (run is null || run.IsTest || !string.Equals(run.SubmitterEmail, from, StringComparison.OrdinalIgnoreCase)) return ActionResult.Fail("Request not found.");
        if (RunStatus.IsFinished(run.Status)) return ActionResult.Fail("This request has already finished.");
        if (!EmailShape.IsMatch(to) || to.Length > 254 || !Emails.DomainAllowed(to, _domains)) return ActionResult.Fail("Enter a district email address.");
        if (to == from) return ActionResult.Fail("Choose a different person.");

        var pending = await _db.ApprovalTasks.Where(t => t.RunId == run.Id && t.Status == ApprovalStatus.Pending).ToListAsync(ct);
        // Nobody becomes the requester of something they are deciding.
        if (pending.Any(t => t.Kind != TaskKinds.Task && t.CanBeDecidedBy(to)))
            return ActionResult.Fail($"{to} is asked to approve this request, so it cannot become theirs. Choose someone else, or pass that approval on first.");
        // A task for the requester ("upload the receipts") goes with the request.
        foreach (var task in pending.Where(t => t.Kind == TaskKinds.Task && t.IsAssignedTo(from)))
        {
            task.Assignees = ApprovalTask.Pack(task.AssigneeList.Select(a => a == from ? to : a).Distinct());
            task.StandIns = "";
            task.RebuildExtra();
        }

        var known = await _db.Users.AsNoTracking().Where(u => u.Email == to).Select(u => u.Name).FirstOrDefaultAsync(ct);
        var name = _staff is not null && await _staff.FindAsync(to, ct) is { Name.Length: > 0 } person ? PersonName.Tidy(person.Name)
            : string.IsNullOrWhiteSpace(known) ? to : known;
        var before = run.SubmitterName.Length > 0 ? run.SubmitterName : from;
        var state = await LoadAsync(run, ct);
        state.Context["submitter"] = SubmitterRecord(to, name);
        (run.SubmitterEmail, run.SubmitterName) = (to, name);
        run.Buildings = null;   // worked out again for the new requester (FillBuildingsAsync)
        // Files they sent with it can be kept or taken off by the new requester if it is sent back.
        foreach (var file in await _db.Attachments.Where(a => a.RunId == run.Id && a.OwnerEmail == from).ToListAsync(ct)) file.OwnerEmail = to;
        var by = string.IsNullOrWhiteSpace(adminName) ? adminEmail : adminName;
        state.NewEvents.Add(new RunEvent(state.CurrentNodeId, "info", $"The requester is now {name} ({to}) instead of {before}, who left or changed role (changed by {by})."));
        _db.AuditEntries.Add(new AuditEntry { At = DateTime.UtcNow, ActorEmail = adminEmail, ActorName = adminName, Action = "request.requester-changed",
            Target = $"{run.WorkflowName} #{run.Id}", Detail = $"From {from} to {to}." });
        var sentBack = run.Status == RunStatus.ChangesRequested;
        await NotifyAsync(run, new[] { to }, $"Now yours: {run.Label}",
            $"{before} left or changed role, so {by} made you the requester of this request. You will get its updates." + (sentBack ? " It was sent back for changes and is waiting for you." : ""), run.Url, ct,
            card: Card(run, "Now yours", EmailTones.Brand, $"{run.Label} is now yours",
                $"**{before}** left or changed role, so **{by}** made you the requester. You will get this request's updates." + (sentBack ? " It was sent back for changes and is waiting for you." : ""),
                "View request", "You got this because an admin gave you this request."));
        return await TrySaveAsync(run, state, ct) ? new ActionResult(true, RunId: run.Id) : ActionResult.Fail(Raced);
    }

    /// <summary>Queue #156: cancels a leaver's open request without emailing the leaver.</summary>
    public async Task<ActionResult> CancelForLeaverAsync(int runId, string from, string adminEmail, string adminName, CancellationToken ct)
    {
        var run = await _db.Runs.AsNoTracking().FirstOrDefaultAsync(r => r.Id == runId, ct);
        if (run is null || run.IsTest || !string.Equals(run.SubmitterEmail, from.Trim(), StringComparison.OrdinalIgnoreCase)) return ActionResult.Fail("Request not found.");
        _db.AuditEntries.Add(new AuditEntry { At = DateTime.UtcNow, ActorEmail = adminEmail, ActorName = adminName, Action = "request.cancelled",
            Target = $"{run.WorkflowName} #{run.Id}", Detail = $"Submitted by {run.SubmitterName}, who left or changed role." });
        _submitterAlreadyTold = true;
        try { return await CancelAsync(runId, $"{(string.IsNullOrWhiteSpace(adminName) ? adminEmail : adminName)} ({run.SubmitterName} left or changed role)", ct); }
        finally { _submitterAlreadyTold = false; }
    }

    // ---- queue #158: steps waiting only on people who are away --------------------------------

    /// <summary>School days without signing in after which someone counts as away.</summary>
    public const int AwaySchoolDays = 10;
    /// <summary>A step is only listed once it has itself waited this long, so an approver who rarely signs in is not flagged the moment one arrives.</summary>
    public const int AwayStepWaitedDays = 2;

    /// <summary>A waiting step nobody asked is around to do. LastSeen null: that person never signed in.</summary>
    public sealed record StuckStep(ApprovalTask Task, WorkflowRun Run, List<(string Email, DateTime? LastSeenUtc)> People, int WaitedDays);

    public async Task<List<StuckStep>> StuckOnAwayAsync(DateTime nowUtc, CancellationToken ct)
    {
        var closed = await _calendar.ClosedDaysAsync(ct);
        int Days(DateTime fromUtc) => SchoolCalendar.SchoolDaysBetween(Ui.Local(fromUtc), Ui.Local(nowUtc), closed);
        var oldEnough = nowUtc.AddDays(-AwayStepWaitedDays);
        var tasks = (await _db.ApprovalTasks.AsNoTracking().Where(t => t.Status == ApprovalStatus.Pending && t.CreatedAt <= oldEnough).OrderBy(t => t.CreatedAt).ToListAsync(ct))
            .Where(t => Days(t.CreatedAt) >= AwayStepWaitedDays).ToList();
        if (tasks.Count == 0) return new();
        var runs = new Dictionary<int, WorkflowRun>();
        foreach (var chunk in tasks.Select(t => t.RunId).Distinct().Chunk(500))
            foreach (var run in await _db.Runs.AsNoTracking().Where(r => chunk.Contains(r.Id) && !r.IsTest).Select(WorkflowRun.ListColumns).ToListAsync(ct)) runs[run.Id] = run;
        var seen = await _db.Users.AsNoTracking().Select(u => new { u.Email, u.LastSeenAt }).ToDictionaryAsync(u => u.Email, u => u.LastSeenAt, ct);

        var stuck = new List<StuckStep>();
        foreach (var task in tasks)
        {
            if (!runs.TryGetValue(task.RunId, out var run) || !RunStatus.IsWaitingOnPeople(run.Status) || run.CurrentNodeId != task.NodeId) continue;
            // Someone who never signed in counts from when this step reached them.
            bool Away(string email) => Days(seen.TryGetValue(email, out var last) && last > task.CreatedAt.AddYears(-20) ? last : task.CreatedAt) >= AwaySchoolDays;
            if (task.EscalatedList.Any(e => !Away(e))) continue;   // they can decide the whole step
            var owing = task.AssigneeList.Where(a => !task.HasApproved(a)).ToList();
            var gone = owing.Where(a => Away(a) && !task.StandInPairs.Any(p => p.For == a && !Away(p.StandIn))).ToList();
            // "All must approve": one missing person holds it up. Otherwise anyone who is around can do it.
            if (gone.Count == 0 || (task.Rule != "all" && gone.Count < owing.Count)) continue;
            stuck.Add(new StuckStep(task, run, gone.Select(g => (g, seen.TryGetValue(g, out var at) ? at : (DateTime?)null)).ToList(), Days(task.CreatedAt)));
        }
        return stuck;
    }

    /// <summary>Run by FollowUpWorker: tells the admins about newly stuck steps, in one message, once per step.</summary>
    public async Task<int> AlertStuckOnAwayAsync(DateTime nowUtc, CancellationToken ct)
    {
        var fresh = (await StuckOnAwayAsync(nowUtc, ct)).Where(s => s.Task.AwayAlertAt is null).ToList();
        if (fresh.Count == 0) return 0;
        var lines = fresh.Take(20).Select(s => $"{s.Run.Label} — {s.Task.Title}: waiting {s.WaitedDays} school days on {string.Join(", ", s.People.Select(p => p.Email))}").ToList();
        if (fresh.Count > 20) lines.Add($"and {fresh.Count - 20} more");
        var title = fresh.Count == 1 ? "A request is waiting on someone who is away" : $"{fresh.Count} requests are waiting on people who are away";
        await _notifications.NotifyAsync(await _notifications.AdminEmailsAsync(ct), title,
            $"Nobody asked on these steps has signed in for {AwaySchoolDays} school days or more:\n\n{string.Join("\n", lines)}\n\nOpen the list to set a stand-in, pass a step on, or replace someone who left.",
            "/Admin/SystemCheck#away", ct);
        var ids = fresh.Select(s => s.Task.Id).ToList();
        await _db.SaveChangesAsync(ct);
        foreach (var chunk in ids.Chunk(500))
            await _db.ApprovalTasks.Where(t => chunk.Contains(t.Id)).ExecuteUpdateAsync(s => s.SetProperty(t => t.AwayAlertAt, nowUtc), ct);
        return fresh.Count;
    }
}
