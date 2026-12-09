using Microsoft.EntityFrameworkCore;
using SchoolFlow.Core;
using SchoolFlow.Core.Expressions;
using SchoolFlow.Core.Forms;
using SchoolFlow.Core.Freshservice;
using SchoolFlow.Core.Workflows;
using SchoolFlow.Web.Data;

namespace SchoolFlow.Web.Services;

/// <summary>Admin actions: retry, cancel, hand over roles, stand-ins, building fill-in, request groups. Split out of RunService.cs (queue #108).</summary>
public sealed partial class RunService
{
    // ---- admin actions ---------------------------------------------------------------

    public async Task<ActionResult> RetryAsync(int runId, CancellationToken ct)
    {
        var run = await _db.Runs.FirstOrDefaultAsync(r => r.Id == runId, ct);
        await _defs.FillAsync(_db, run, ct);
        if (run is null) return ActionResult.Fail("Request not found.");
        if (run.Status != RunStatus.Failed) return ActionResult.Fail("Only failed requests can be retried.");
        var def = Json.ParseDefinition(run.DefinitionJson);
        var state = await LoadAsync(run, ct);
        await (await EngineAsync(run, ct)).RetryAsync(def.Flow, state, ct);
        return await TrySaveAsync(run, state, ct) ? new ActionResult(true, RunId: run.Id) : ActionResult.Fail("The request changed while retrying. Refresh and try again.");
    }

    public async Task<ActionResult> CancelAsync(int runId, string by, CancellationToken ct)
    {
        var run = await _db.Runs.FirstOrDefaultAsync(r => r.Id == runId, ct);
        await _defs.FillAsync(_db, run, ct);
        if (run is null) return ActionResult.Fail("Request not found.");
        if (RunStatus.IsFinished(run.Status)) return ActionResult.Fail("This request has already finished.");

        var state = await LoadAsync(run, ct);
        state.Status = RunStatus.Cancelled;
        state.PendingApproval = null;
        state.WaitingTicketId = null;
        state.NewEvents.Add(new RunEvent(DateTime.Now, null, "cancelled", $"Cancelled by {by}."));
        await DropUnsavedPdfsAsync(run.Id, ct);
        return await TrySaveAsync(run, state, ct) ? new ActionResult(true, RunId: run.Id) : ActionResult.Fail("The request changed while cancelling. Refresh and try again.");
    }

    /// <summary>Queue #90: set while saving a cancellation whose own email already reached the requester.</summary>
    private bool _submitterAlreadyTold;

    /// <summary>Queue #90: the statuses "Cancel after approval" applies to (approvals before it are done or it has finished).</summary>
    public static bool CanCancelAfterApproval(string status) => status is RunStatus.WaitingTask or RunStatus.WaitingTicket or RunStatus.Completed;

    /// <summary>
    /// Queue #90 (feature review, Dec 5, 2026): "the trip is off" after approval. The requester or someone who
    /// manages the request cancels it with a reason; everyone who acted on it, anyone still asked, and anyone it
    /// was shared with is told. The record is kept (status Cancelled). A help desk ticket is left as it is and the
    /// message says so. The caller checks who may cancel.
    /// </summary>
    public async Task<ActionResult> CancelAfterApprovalAsync(int runId, string email, string name, string? reason, CancellationToken ct)
    {
        var run = await _db.Runs.FirstOrDefaultAsync(r => r.Id == runId, ct);
        await _defs.FillAsync(_db, run, ct);
        if (run is null) return ActionResult.Fail("Request not found.");
        if (!CanCancelAfterApproval(run.Status)) return ActionResult.Fail("This request cannot be cancelled this way now. Refresh to see where it is.");
        reason = (reason ?? "").Trim();
        if (reason.Length == 0) return ActionResult.Fail("Say why it is being cancelled (for example “The conference was called off”).");
        if (reason.Length > 500) reason = reason[..500];
        var by = string.IsNullOrWhiteSpace(name) ? email : name;

        var tasks = await _db.ApprovalTasks.AsNoTracking().Where(t => t.RunId == run.Id).ToListAsync(ct);
        var told = tasks.SelectMany(t => t.Status == ApprovalStatus.Pending
                ? t.AssigneeList.Concat(t.StandInPairs.Select(p => p.StandIn)).Concat(t.EscalatedList)
                : t.ApprovedByList.Append(t.DecidedBy ?? ""))
            .Concat(run.SharedWith.Split(';', StringSplitOptions.RemoveEmptyEntries))
            .Append(run.SubmitterEmail)
            .Select(e => e.Trim().ToLowerInvariant()).Where(e => e.Contains('@') && e != email.ToLowerInvariant()).Distinct().ToList();
        var ticketNote = run.TicketId is long ticket ? $" Help desk ticket #{ticket} was not changed: close it in Freshservice if it is no longer needed." : "";

        var state = await LoadAsync(run, ct);
        state.Status = RunStatus.Cancelled;
        state.PendingApproval = null;
        state.WaitingTicketId = null;
        state.NewEvents.Add(new RunEvent(DateTime.Now, null, "cancelled", $"Cancelled after approval by {by}: “{reason}”.{ticketNote}"));
        await NotifyAsync(run, told, $"Cancelled: {run.Label}",
            $"{by} cancelled this request after it was approved. Reason: {reason}{ticketNote} Anything arranged for it (purchase order, registration, booking) may need undoing.",
            $"/Requests/Detail/{run.Id}", ct,
            card: Card(run, "Cancelled", EmailTones.Grey, $"{run.Label} was cancelled",
                $"**{by}** cancelled this request after it was approved. Anything already arranged for it (a purchase order, a registration, a booking) may need undoing.{ticketNote}",
                "View request", "You got this because you approved, worked on or were sent this request.",
                notes: new[] { new EmailNote("Reason", reason) }));
        await DropUnsavedPdfsAsync(run.Id, ct);
        // Saved with the cancellation (and dropped with it if the save loses a race).
        _db.AuditEntries.Add(new AuditEntry { At = DateTime.UtcNow, ActorEmail = email, ActorName = name, Action = "request.cancelled-after-approval",
            Target = $"{run.WorkflowName} #{run.Id}", Detail = $"Submitted by {run.SubmitterName}. Reason: {reason}" });
        // The requester was just told (with the reason) above, or cancelled it themselves: no second "was cancelled" email.
        _submitterAlreadyTold = true;
        bool saved;
        try { saved = await TrySaveAsync(run, state, ct); }
        finally { _submitterAlreadyTold = false; }
        if (!saved) return ActionResult.Fail("The request changed at the same moment. Refresh to see the latest.");
        return new ActionResult(true, RunId: run.Id);
    }

    /// <summary>
    /// Review fix (PR #22): a cancelled request's PDFs (printout and memos) that are not on the share yet are never
    /// written there, and no "save it again" prompt stays behind. PDFs already saved are left (the timeline says it
    /// was cancelled). Removed in the same save as the cancellation.
    /// </summary>
    private async Task DropUnsavedPdfsAsync(int runId, CancellationToken ct)
    {
        _db.PdfExports.RemoveRange(await _db.PdfExports
            .Where(x => x.RunId == runId && (x.Status == PdfExportStatus.Pending || x.Status == PdfExportStatus.Failed)).ToListAsync(ct));
    }

    /// <summary>
    /// Queue #88, review fix (PR #22): <paramref name="from"/> left or changed role. Waiting steps they could act on only
    /// as a stand-in or by escalation drop them; an escalation goes to <paramref name="to"/>, who is told — unless
    /// <paramref name="to"/> sent that request (never an approver of their own) or can already decide it. Test requests
    /// are left alone. Each changed request gets a timeline line and a new version. The caller saves.
    /// Returns what could not be handed over, for the admin.
    /// </summary>
    public async Task<List<string>> HandOverSideRolesAsync(string from, string to, CancellationToken ct)
    {
        var problems = new List<string>();
        var needle = ";" + from + ";";
        var tasks = await _db.ApprovalTasks.Where(t => t.Status == ApprovalStatus.Pending && t.Extra.Contains(needle)).ToListAsync(ct);
        var runIds = tasks.Select(t => t.RunId).Distinct().ToList();
        var runs = await _db.Runs.Where(r => runIds.Contains(r.Id) && !r.IsTest).ToDictionaryAsync(r => r.Id, ct);
        await _defs.FillAsync(_db, runs.Values, ct);
        var now = DateTime.UtcNow;
        foreach (var task in tasks)
        {
            if (!runs.TryGetValue(task.RunId, out var run)) continue;
            var changes = new List<string>();
            var pairs = task.StandInPairs.Where(p => !p.StandIn.Equals(from, StringComparison.OrdinalIgnoreCase)).ToList();
            if (pairs.Count != task.StandInPairs.Count())
            {
                task.StandIns = pairs.Count == 0 ? "" : ";" + string.Join(";", pairs.Select(p => $"{p.StandIn}={p.For}")) + ";";
                changes.Add($"{from} no longer stands in on this step");
            }
            var notify = false;
            if (task.IsEscalatedTo(from))
            {
                var keep = task.EscalatedList.Where(e => !e.Equals(from, StringComparison.OrdinalIgnoreCase)).ToList();
                var ownRequest = to.Equals(run.SubmitterEmail, StringComparison.OrdinalIgnoreCase);
                notify = !ownRequest && !task.CanBeDecidedBy(to);
                if (notify) keep.Add(to);
                task.Escalated = keep.Count == 0 ? "" : ApprovalTask.Pack(keep.Distinct(StringComparer.OrdinalIgnoreCase));
                changes.Add(notify ? $"the escalation to {from} now goes to {to}" : $"{from} no longer has the escalated step");
                if (ownRequest)
                    problems.Add($"{run.WorkflowName} #{run.Id} — {task.Title}: it was escalated to {from}, but {to} sent this request, so it was not handed to them.");
            }
            if (changes.Count == 0) continue;
            task.RebuildExtra();
            _db.RunEvents.Add(new RunEventRow { RunId = run.Id, At = now, NodeId = task.NodeId, Kind = "info",
                Message = $"“{task.Title}”: {string.Join("; ", changes)} ({from} left or changed role)." });
            run.UpdatedAt = now;
            run.Version++;   // who may decide changed, so a decision read before it must refresh
            if (notify)
                await NotifyAsync(run, new[] { to }, $"Escalated to you: {run.Label}",
                    $"“{task.Title}” had been escalated to {from}, who left or changed role, so it now comes to you. You can approve, reject or send it back.",
                    $"/Requests/Detail/{run.Id}", ct, urgent: true,
                    card: Card(run, "Escalated", EmailTones.Red, $"{run.Label} has been escalated to you",
                        $"“{task.Title}” had been escalated to **{from}**, who left or changed role, so it now comes to you. You can approve, reject or send it back.",
                        "Review and decide", "You got this because you took over from someone who left or changed role.",
                        new[] { new EmailRow("Step", StepText(task.Title, task.Position)), new EmailRow("Waiting on", string.Join(", ", task.AssigneeList)) }));
        }
        return problems;
    }

    /// <summary>
    /// Audit fix (Dec 7, 2026), run by FollowUpWorker: stand-ins whose time is over come off every waiting step, with a
    /// timeline line, so they lose the step (deciding, passing on, seeing its students) after their last day.
    /// </summary>
    public async Task<int> DropEndedStandInsAsync(CancellationToken ct)
    {
        var tasks = await _db.ApprovalTasks.Where(t => t.Status == ApprovalStatus.Pending && t.StandIns != "").ToListAsync(ct);
        var dropped = 0;
        var now = DateTime.UtcNow;
        foreach (var task in tasks)
        {
            var before = task.StandInPairs.Select(p => p.StandIn).ToList();
            if (!await StandIns.PruneAsync(_db, task, ct)) continue;
            var gone = before.Except(task.StandInPairs.Select(p => p.StandIn)).Distinct().ToList();
            _db.RunEvents.Add(new RunEventRow { RunId = task.RunId, At = now, NodeId = task.NodeId, Kind = "info",
                Message = $"“{task.Title}”: the stand-in time of {string.Join(", ", gone)} is over, so they can no longer decide this step." });
            if (await _db.Runs.FirstOrDefaultAsync(r => r.Id == task.RunId, ct) is { } run)
            {
                run.Version++;
                run.UpdatedAt = now;
            }
            // Saved one step at a time, so a request changed at the same moment waits for the next pass on its own.
            try
            {
                await _db.SaveChangesAsync(ct);
                dropped++;
            }
            catch (DbUpdateConcurrencyException)
            {
                foreach (var entry in _db.ChangeTracker.Entries().Where(e => e.State != EntityState.Unchanged).ToList())
                    entry.State = EntityState.Detached;
            }
        }
        return dropped;
    }

    /// <summary>
    /// Queue #105, run by FollowUpWorker: fills in the requester's building(s) on requests that do not have them yet
    /// (sent before building viewers existed, or while the staff list could not be read). A few requesters per pass.
    /// Only the Buildings column is written, so nobody's change to the request is held up (no Version change: it is
    /// not part of the request's state).
    /// </summary>
    public async Task<int> FillBuildingsAsync(CancellationToken ct, int people = 50)
    {
        if (_staff is null || !_staff.IsConfigured) return 0;
        // Test requests are never shown to building viewers.
        var filled = await _db.Runs.Where(r => r.Buildings == null && r.IsTest).ExecuteUpdateAsync(s => s.SetProperty(r => r.Buildings, ""), ct);
        var emails = await _db.Runs.AsNoTracking().Where(r => r.Buildings == null).Select(r => r.SubmitterEmail).Distinct().Take(people).ToListAsync(ct);
        foreach (var email in emails)
        {
            // null: the staff list could not be read. The rest would fail (and time out) the same way, so
            // stop here and try again on the next pass.
            if (await _staff.BuildingsOfAsync(email, ct) is not { } buildings) break;
            filled += await _db.Runs.Where(r => r.Buildings == null && r.SubmitterEmail == email)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.Buildings, buildings), ct);
        }
        return filled;
    }

    /// <summary>Queue #94: at most this many requests in one group.</summary>
    public const int MaxGroupSize = 40;

    /// <summary>
    /// Queue #94 (feature review, Dec 5, 2026): links this request to request #<paramref name="otherId"/> (same trip,
    /// same purchase…), merging their groups. The caller checks the person may change <paramref name="runId"/>.
    /// Linking shows nothing new to anyone: a group lists only the requests each viewer may already open.
    /// The caller also checks the person may change <paramref name="otherId"/> (review fix, PR #22).
    /// </summary>
    public async Task<ActionResult> LinkGroupAsync(int runId, int otherId, string name, CancellationToken ct)
    {
        if (otherId == runId) return ActionResult.Fail("Enter the number of a different request.");
        var run = await _db.Runs.FirstOrDefaultAsync(r => r.Id == runId, ct);
        var other = await _db.Runs.FirstOrDefaultAsync(r => r.Id == otherId, ct);
        if (run is null) return ActionResult.Fail("Request not found.");
        // A test request, or one that does not exist, reads the same, so numbers reveal nothing.
        if (other is null || other.IsTest || run.IsTest) return ActionResult.Fail($"There is no request #{otherId} that can be linked.");
        if (run.GroupId is int g0 && g0 == other.GroupId) return ActionResult.Fail($"#{otherId} is already in this group.");
        var group = other.GroupId ?? run.GroupId ?? other.Id;
        var moving = new List<WorkflowRun> { run, other };
        foreach (var old in new[] { run.GroupId, other.GroupId }.OfType<int>().Distinct().Where(g => g != group))
            moving.AddRange(await _db.Runs.Where(r => r.GroupId == old).ToListAsync(ct));
        var size = await _db.Runs.CountAsync(r => r.GroupId == group, ct) + moving.Count(r => r.GroupId != group);
        if (size > MaxGroupSize) return ActionResult.Fail($"A group can hold at most {MaxGroupSize} requests.");
        var who = string.IsNullOrWhiteSpace(name) ? "someone" : name;
        foreach (var r in moving.DistinctBy(r => r.Id).Where(r => r.GroupId != group))
        {
            r.GroupId = group;
            r.Version++;
            r.UpdatedAt = DateTime.UtcNow;
        }
        _db.RunEvents.Add(new RunEventRow { RunId = run.Id, At = DateTime.UtcNow, Kind = "info", Message = $"{who} linked this request with #{other.Id} (group #{group})." });
        _db.RunEvents.Add(new RunEventRow { RunId = other.Id, At = DateTime.UtcNow, Kind = "info", Message = $"{who} linked request #{run.Id} with this one (group #{group})." });
        try { await _db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { _db.ChangeTracker.Clear(); return ActionResult.Fail(Raced); }
        return new ActionResult(true, RunId: run.Id);
    }

    /// <summary>Queue #94: takes this request out of its group. The caller checks the person may change it.</summary>
    public async Task<ActionResult> UnlinkGroupAsync(int runId, string name, CancellationToken ct)
    {
        var run = await _db.Runs.FirstOrDefaultAsync(r => r.Id == runId, ct);
        if (run?.GroupId is not int group) return ActionResult.Fail("This request is not in a group.");
        run.GroupId = null;
        run.Version++;
        run.UpdatedAt = DateTime.UtcNow;
        _db.RunEvents.Add(new RunEventRow { RunId = run.Id, At = DateTime.UtcNow, Kind = "info", Message = $"{(string.IsNullOrWhiteSpace(name) ? "Someone" : name)} took this request out of group #{group}." });
        // A group of one is no group.
        var left = await _db.Runs.Where(r => r.GroupId == group && r.Id != run.Id).ToListAsync(ct);
        if (left.Count == 1) { left[0].GroupId = null; left[0].Version++; }
        try { await _db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { _db.ChangeTracker.Clear(); return ActionResult.Fail(Raced); }
        return new ActionResult(true, RunId: run.Id);
    }
}
