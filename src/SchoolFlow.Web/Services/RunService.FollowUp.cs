using Microsoft.EntityFrameworkCore;
using SchoolFlow.Core;
using SchoolFlow.Core.Expressions;
using SchoolFlow.Core.Forms;
using SchoolFlow.Core.Freshservice;
using SchoolFlow.Core.Workflows;
using SchoolFlow.Web.Data;

namespace SchoolFlow.Web.Services;

/// <summary>Follow-up (reminders, escalation, missed help desk events) and the Freshservice webhook. Split out of RunService.cs (queue #108).</summary>
public sealed partial class RunService
{
    // ---- follow-up: reminders, escalation, missed ticket events ---------------------------

    /// <summary>How many days before a due date the person is given a heads-up.</summary>
    public const int DueSoonDays = 3;

    /// <summary>
    /// Sends reminders for approvals that have sat unanswered and escalates the ones that have sat too
    /// long. Ages are counted in school days. Returns (reminders sent, steps escalated).
    /// </summary>
    public async Task<(int Reminded, int Escalated)> FollowUpApprovalsAsync(DateTime nowUtc, CancellationToken ct)
    {
        int reminded = 0, escalated = 0;
        // Only items that can still get a reminder, an escalation or a due-date notice are read, and in
        // pages, so items that have had everything they will ever get can never crowd out newer ones.
        for (int lastId = 0, page = 0; page < 40; page++)
        {
            var tasks = await _db.ApprovalTasks.Where(t => t.Status == ApprovalStatus.Pending && t.Id > lastId
                    && ((t.RemindDays > 0 && t.ReminderCount < MaxReminders)
                        || (t.EscalateDays > 0 && t.EscalatedAt == null && t.EscalateTo != "")
                        || (t.DueOn != null && t.OverdueSentAt == null)))
                .OrderBy(t => t.Id).Take(500).ToListAsync(ct);
            if (tasks.Count == 0) break;
            lastId = tasks[^1].Id;
            var (r, e) = await FollowUpPageAsync(tasks, nowUtc, ct);
            reminded += r;
            escalated += e;
        }
        return (reminded, escalated);
    }

    private const int MaxReminders = 5;

    private async Task<(int Reminded, int Escalated)> FollowUpPageAsync(List<ApprovalTask> tasks, DateTime nowUtc, CancellationToken ct)
    {
        var runIds = tasks.Select(t => t.RunId).Distinct().ToList();
        var runs = await _db.Runs.Where(r => runIds.Contains(r.Id)).ToDictionaryAsync(r => r.Id, ct);
        await _defs.FillAsync(_db, runs.Values, ct);
        int reminded = 0, escalated = 0;

        foreach (var task in tasks)
        {
            if (!runs.TryGetValue(task.RunId, out var run) || !RunStatus.IsWaitingOnPeople(run.Status)) continue;
            var link = $"/Requests/Detail/{run.Id}";
            var label = run.Label;
            var waitingDays = await _calendar.SchoolDaysBetweenAsync(Ui.Local(task.CreatedAt), Ui.Local(nowUtc), ct);

            if (task.EscalateDays > 0 && task.EscalatedAt is null && waitingDays >= task.EscalateDays)
            {
                // The requester never becomes an approver of their own request.
                var targets = task.EscalateToList.Where(e => e != run.SubmitterEmail && !task.CanBeDecidedBy(e)).ToList();
                task.EscalatedAt = nowUtc;
                if (targets.Count > 0)
                {
                    task.Escalated = ApprovalTask.Pack(task.EscalatedList.Concat(targets).Distinct());
                    task.RebuildExtra();
                    _db.RunEvents.Add(new RunEventRow
                    {
                        RunId = run.Id, At = nowUtc, NodeId = task.NodeId, Kind = "waiting",
                        Message = $"No decision after {waitingDays} school day{(waitingDays == 1 ? "" : "s")}: escalated to {string.Join(", ", targets)}, who can now decide this step.",
                    });
                    await NotifyAsync(run, targets, $"Escalated to you: {label}",
                        $"“{task.Title}” has had no decision from {string.Join(", ", task.AssigneeList)} for {waitingDays} school day{(waitingDays == 1 ? "" : "s")}, so it has been escalated to you. You can now approve, reject or send it back.", link, ct, urgent: true,
                        card: Card(run, "Escalated", EmailTones.Red, $"{label} has been escalated to you",
                            $"“{task.Title}” has had no decision for **{waitingDays} school day{(waitingDays == 1 ? "" : "s")}**, so it has been escalated to you. You can now approve, reject or send it back.",
                            "Review and decide", "You got this because this step names you to take over when nobody decides in time.",
                            new[] { new EmailRow("Step", StepText(task.Title, task.Position)), new EmailRow("Waiting on", string.Join(", ", task.AssigneeList)) }));
                    run.UpdatedAt = nowUtc;
                    run.Version++;   // queue #83: escalation changes who may decide, so a decision read before it must refresh
                    escalated++;
                }
            }

            if (task.RemindDays > 0 && task.ReminderCount < MaxReminders)
            {
                var sinceLast = await _calendar.SchoolDaysBetweenAsync(Ui.Local(task.LastReminderAt ?? task.CreatedAt), Ui.Local(nowUtc), ct);
                if (sinceLast >= task.RemindDays)
                {
                    // Only the people who still owe a decision; under "all must approve" that excludes those who have signed.
                    var owing = task.AssigneeList.Where(a => !task.HasApproved(a))
                        .Concat(task.StandInPairs.Where(p => !task.HasApproved(p.For)).Select(p => p.StandIn))
                        .Concat(task.EscalatedList).Distinct().ToList();
                    task.LastReminderAt = nowUtc;
                    task.ReminderCount++;
                    var isTask = task.Kind == TaskKinds.Task;
                    await NotifyAsync(run, owing, isTask ? $"Reminder: task waiting — {label}" : $"Reminder: approval needed — {label}",
                        $"{(string.IsNullOrEmpty(run.SubmitterName) ? "A request" : run.SubmitterName + "’s request")} has been waiting {waitingDays} school day{(waitingDays == 1 ? "" : "s")} for {(isTask ? "you to complete" : "your decision")}: {task.Title}.", link, ct,
                        card: Card(run, "Reminder", EmailTones.Amber, $"{label} is still waiting for you",
                            $"This has been waiting **{waitingDays} school day{(waitingDays == 1 ? "" : "s")}** for {(isTask ? "you to complete it" : "your decision")}.",
                            isTask ? "Open task" : "Review and decide",
                            $"You got this because you are asked to {(isTask ? "complete" : "decide")} this step. Reminders stop once it is done (at most {MaxReminders}).",
                            new[] { new EmailRow("Your step", StepText(task.Title, task.Position)) },
                            new[] { new EmailNote("Instructions for this step", task.Instructions) }));
                    reminded++;
                }
            }

            // Due dates are calendar days ("within 3 weeks of the trip"), not school days.
            if (task.DueOn is DateTime dueOn)
            {
                var today = Ui.Local(nowUtc).Date;
                var owing = task.AssigneeList.Concat(task.StandInPairs.Select(p => p.StandIn)).Concat(task.EscalatedList).Distinct().ToList();
                var what = task.Kind == TaskKinds.Task ? "complete" : "decide";
                if (today >= dueOn && task.OverdueSentAt is null)
                {
                    task.OverdueSentAt = nowUtc;
                    task.DueSoonSentAt ??= nowUtc;
                    // The person who owes it, and whoever the step says should know (they are told it is overdue, not asked to act).
                    await NotifyAsync(run, owing, $"Overdue: {task.Title} — {label}",
                        $"This was due on {dueOn:dddd, MMMM d, yyyy} and is still waiting for you to {what} it: {task.Title}.", link, ct, urgent: true,
                        card: Card(run, "Overdue", EmailTones.Red, $"“{task.Title}” is overdue",
                            $"This was due on **{dueOn:dddd, MMMM d}** and is still waiting for you to {what} it.",
                            what == "complete" ? "Open task" : "Review and decide", "You got this because you are asked to act on this step.",
                            new[] { new EmailRow("Your step", StepText(task.Title, task.Position)), new EmailRow("Was due", $"{dueOn:dddd, MMMM d, yyyy}") }));
                    var others = task.DueNotifyList.Except(owing).Where(e => e != "").ToList();
                    if (others.Count > 0)
                        await NotifyAsync(run, others, $"Overdue: {task.Title} — {label}",
                            $"“{task.Title}” was due on {dueOn:dddd, MMMM d, yyyy} and has not been done yet. It is waiting for {string.Join(", ", task.AssigneeList)}.", link, ct, urgent: true,
                            card: Card(run, "Overdue", EmailTones.Red, $"“{task.Title}” is overdue",
                                $"This was due on **{dueOn:dddd, MMMM d}** and has not been done yet. You do not need to do anything; this is to keep you informed.",
                                "View request", "You got this because this step lists you to be told when it is overdue.",
                                new[] { new EmailRow("Step", task.Title), new EmailRow("Waiting on", string.Join(", ", task.AssigneeList)), new EmailRow("Was due", $"{dueOn:dddd, MMMM d, yyyy}") }));
                    _db.RunEvents.Add(new RunEventRow
                    {
                        RunId = run.Id, At = nowUtc, NodeId = task.NodeId, Kind = "waiting",
                        Message = $"{task.Title}: overdue (was due {dueOn:MMM d, yyyy}). Reminded {string.Join(", ", owing)}" + (others.Count > 0 ? $" and told {string.Join(", ", others)}." : "."),
                    });
                    run.UpdatedAt = nowUtc;
                    run.Version++;
                    reminded++;
                }
                else if (today < dueOn && today >= dueOn.AddDays(-DueSoonDays) && task.DueSoonSentAt is null)
                {
                    task.DueSoonSentAt = nowUtc;
                    await NotifyAsync(run, owing, $"Due {dueOn:MMM d}: {task.Title} — {label}",
                        $"A reminder that this is due on {dueOn:dddd, MMMM d, yyyy}: {task.Title}.", link, ct,
                        card: Card(run, "Due soon", EmailTones.Amber, $"“{task.Title}” is due {dueOn:dddd, MMMM d}",
                            $"A reminder that this is due on **{dueOn:dddd, MMMM d, yyyy}**.",
                            task.Kind == TaskKinds.Task ? "Open task" : "Review and decide", "You got this because you are asked to act on this step.",
                            new[] { new EmailRow("Your step", StepText(task.Title, task.Position)) },
                            new[] { new EmailNote("Instructions for this step", task.Instructions) }));
                    reminded++;
                }
            }
        }
        await _db.SaveChangesAsync(ct);
        return (reminded, escalated);
    }

    /// <summary>
    /// The safety net for a missed webhook: asks Freshservice directly about tickets that requests are
    /// waiting on, and moves on any request whose condition is now met. Returns how many moved on.
    /// </summary>
    public async Task<int> CheckWaitingTicketsAsync(DateTime nowUtc, CancellationToken ct)
    {
        if (!_freshservice.IsLive) return 0; // simulated tickets never change on their own
        var recently = nowUtc.AddMinutes(-10);
        var waiting = await _db.Runs.Where(r => !r.IsTest && r.Status == RunStatus.WaitingTicket && r.WaitingTicketId != null && (r.LastPolledAt == null || r.LastPolledAt < recently))
            .OrderBy(r => r.LastPolledAt).ThenBy(r => r.Id).Take(40).ToListAsync(ct);
        await _defs.FillAsync(_db, waiting, ct);
        var moved = 0;
        foreach (var run in waiting)
        {
            Dictionary<string, object?>? ticket;
            try
            {
                ticket = await _freshservice.GetTicketAsync(run.WaitingTicketId!.Value, ct);
            }
            catch (Exception ex) when (ex is FreshserviceException or HttpRequestException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
            {
                _log.LogWarning("Could not check ticket {TicketId} for request {RunId}: {Message}", run.WaitingTicketId, run.Id, ex.Message);
                break; // Freshservice is unreachable or throttling; try again on the next pass
            }

            var state = await LoadAsync(run, ct);
            if (ticket is null)
            {
                // Deleted in Freshservice: nothing will ever arrive, so say so instead of waiting forever.
                state.Status = RunStatus.Failed;
                state.Error = $"Freshservice ticket #{run.WaitingTicketId} no longer exists, so this request cannot continue. Cancel it, or retry after restoring the ticket.";
                state.NewEvents.Add(new RunEvent(DateTime.Now, run.CurrentNodeId, "error", state.Error));
                if (await TrySaveAsync(run, state, ct)) moved++;
                continue;
            }
            ticket["id"] = (decimal)run.WaitingTicketId!.Value;
            var def = Json.ParseDefinition(run.DefinitionJson);
            var resumed = await (await EngineAsync(run, ct)).ResumeWithTicketEventAsync(def.Flow, state, ticket, ct);
            if (!resumed)
            {
                // Still waiting: remember that we looked, without disturbing anything else about the run. No
                // Version++ on purpose (queue #83): a webhook arriving for the same run at that moment must still win.
                run.LastPolledAt = nowUtc;
                try { await _db.SaveChangesAsync(ct); }
                catch (DbUpdateConcurrencyException) { DetachChanges(); }
                continue;
            }
            run.LastPolledAt = nowUtc;
            if (await TrySaveAsync(run, state, ct)) moved++;
        }
        return moved;
    }

    // ---- Freshservice webhook --------------------------------------------------------

    /// <summary>
    /// Handles a ticket event: resumes runs waiting on that ticket and starts ticket-triggered workflows.
    /// Returns a short description of what happened, for the webhook log.
    /// </summary>
    public async Task<string> HandleTicketEventAsync(Dictionary<string, object?> payload, CancellationToken ct)
    {
        var ticket = payload.GetValueOrDefault("ticket") as Dictionary<string, object?> ?? Values.NewDict();
        var ticketId = ParseTicketId(ticket.GetValueOrDefault("id"));
        if (ticketId is null) return "Ignored: the payload has no ticket.id.";

        // Placeholders in Freshservice webhooks give display values ("Closed", "INC-12"); the API gives
        // the numeric fields formulas expect. Prefer the API copy and keep any extra payload fields.
        var merged = Values.NewDict();
        foreach (var kv in ticket) merged[kv.Key] = kv.Value;
        if (_freshservice.IsLive)
        {
            try
            {
                var fresh = await _freshservice.GetTicketAsync(ticketId.Value, ct);
                if (fresh is not null) foreach (var kv in fresh) merged[kv.Key] = kv.Value;
            }
            catch (Exception ex) when (ex is FreshserviceException or HttpRequestException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
            {
                _log.LogWarning(ex, "Could not refresh ticket {TicketId} from Freshservice; using webhook payload only", ticketId);
            }
        }
        merged["id"] = (decimal)ticketId.Value;

        var resumed = 0;
        // Test requests wait on pretend tickets, so a real ticket's event never moves one on.
        var waiting = await _db.Runs.Where(r => !r.IsTest && r.Status == RunStatus.WaitingTicket && r.WaitingTicketId == ticketId).ToListAsync(ct);
        await _defs.FillAsync(_db, waiting, ct);
        foreach (var run in waiting)
        {
            var def = Json.ParseDefinition(run.DefinitionJson);
            var state = await LoadAsync(run, ct);
            if (payload.TryGetValue("event", out var ev)) state.Context["event"] = ev;
            var moved = await (await EngineAsync(run, ct)).ResumeWithTicketEventAsync(def.Flow, state, merged, ct);
            if (await TrySaveAsync(run, state, ct) && moved) resumed++;
        }

        var started = 0;
        var candidates = await _db.Workflows
            .Where(w => w.PublishedJson != null && w.IsEnabled && w.TriggerType == TriggerTypes.Ticket).ToListAsync(ct);
        foreach (var workflow in candidates)
        {
            var def = Json.ParseDefinition(workflow.PublishedJson!);
            var context = Values.NewDict();
            foreach (var kv in payload) if (!DefinitionValidator.Reserved.Contains(kv.Key) || kv.Key.Equals("event", StringComparison.OrdinalIgnoreCase)) context[kv.Key] = kv.Value;
            context["ticket"] = merged;

            if (!string.IsNullOrWhiteSpace(def.Trigger.Condition))
            {
                try
                {
                    if (!Values.ToBool(Formula.Evaluate(def.Trigger.Condition, new Scope(context)))) continue;
                }
                catch (ExpressionException ex)
                {
                    _log.LogWarning("Trigger condition of workflow {Id} failed: {Message}", workflow.Id, ex.Message);
                    continue;
                }
            }

            // One run per ticket per workflow: without this, a workflow that updates the ticket it was
            // triggered by would re-trigger itself through the webhook forever.
            if (await _db.Runs.AnyAsync(r => r.WorkflowId == workflow.Id && r.TriggerTicketId == ticketId, ct)) continue;

            var run = NewRun(workflow, "", "Freshservice");
            run.TriggerTicketId = ticketId;
            run.TicketId = ticketId;
            await StartAsync(run, def, context, ct);
            started++;
        }

        return $"Ticket #{ticketId}: resumed {resumed} waiting request(s), started {started} workflow(s).";
    }

    public static long? ParseTicketId(object? value)
    {
        if (value is decimal d && d > 0 && d == Math.Floor(d) && d < long.MaxValue) return (long)d;
        // Display IDs look like "INC-123" or "SR-45".
        var digits = new string(Values.ToText(value).Where(char.IsDigit).ToArray());
        return digits.Length is > 0 and <= 18 && long.TryParse(digits, out var id) && id > 0 ? id : null;
    }
}
