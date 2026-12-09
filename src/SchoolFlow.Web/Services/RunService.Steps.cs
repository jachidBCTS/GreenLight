using Microsoft.EntityFrameworkCore;
using SchoolFlow.Core;
using SchoolFlow.Core.Expressions;
using SchoolFlow.Core.Forms;
using SchoolFlow.Core.Freshservice;
using SchoolFlow.Core.Workflows;
using SchoolFlow.Web.Data;

namespace SchoolFlow.Web.Services;

/// <summary>Approval and task steps: deciding, completing, returning and forwarding a step. Split out of RunService.cs (queue #108).</summary>
public sealed partial class RunService
{
    // ---- approvals -------------------------------------------------------------------

    public Task<ActionResult> DecideAsync(int taskId, string email, string name, bool isAdmin, bool approved, string? comment, CancellationToken ct) =>
        DecideAsync(taskId, email, name, isAdmin, approved ? ApprovalAction.Approve : ApprovalAction.Reject, comment, ct);

    // ---- task steps ------------------------------------------------------------------------

    /// <summary>The pending task, its request and its fields, if this person may work on it.</summary>
    private async Task<(ApprovalTask Task, WorkflowRun Run, NodeDef Node, bool OnBehalf)?> OpenTaskAsync(int taskId, string email, bool isAdmin, CancellationToken ct)
    {
        var task = await _db.ApprovalTasks.FirstOrDefaultAsync(t => t.Id == taskId && t.Kind == TaskKinds.Task, ct);
        if (task is null || task.Status != ApprovalStatus.Pending) return null;
        await StandIns.PruneAsync(_db, task, ct);   // an ended stand-in no longer works on it
        if (!task.CanBeDecidedBy(email) && !isAdmin) return null;
        var run = await _db.Runs.FirstOrDefaultAsync(r => r.Id == task.RunId, ct);
        await _defs.FillAsync(_db, run, ct);
        if (run is null || run.Status != RunStatus.WaitingTask || run.CurrentNodeId != task.NodeId) return null;
        if (run.IsTest && run.SubmitterEmail != email) return null; // only the person testing works on a test request
        var node = Json.ParseDefinition(run.DefinitionJson).Flow.Nodes.FirstOrDefault(n => n.Id == task.NodeId && n.Type is NodeTypes.Task or NodeTypes.Memo);
        return node is null ? null : (task, run, node, !task.CanBeDecidedBy(email));
    }

    private static FormDefinition TaskForm(NodeDef node) => new() { Fields = node.Fields ?? new List<FieldDef>(), SubmitLabel = "Complete task" };

    /// <summary>
    /// Audit fix (Dec 7, 2026): whether a task's fields may be worked out with the request's student details. Never
    /// while viewing as someone; otherwise as on the request page: people asked to act on it, the requester with
    /// student access, or someone whose student access covers every student on it (an admin doing it for someone).
    /// Returns the students looked up, or null when they may not be used.
    /// </summary>
    private async Task<IReadOnlyDictionary<string, StudentInfo>?> StudentsForTaskAsync(WorkflowRun run, WorkflowDefinition def, Dictionary<string, object?> context, string email, CancellationToken ct)
    {
        if (ViewAsService.Active) return null;
        var ids = StudentAnswers.IdsOf(def, context).ToList();
        if (ids.Count == 0) return new Dictionary<string, StudentInfo>();
        // A roster outage fails the check as before, rather than working the fields out without the students.
        var known = await Students.LookupAsync(ids, ct);
        var standingInFor = await StandIns.ActiveForAsync(_db, email, ct);
        var actsOnIt = email.Length > 0 && (await _db.ApprovalTasks.AsNoTracking().Where(t => t.RunId == run.Id).ToListAsync(ct)).Any(t => StudentVisibility.Involves(t, email, standingInFor));
        var filter = actsOnIt || _scope is null ? null : await _scope.FilterForAsync(email, ct);
        var isRequester = email.Length > 0 && string.Equals(run.SubmitterEmail, email, StringComparison.OrdinalIgnoreCase);
        return StudentVisibility.MaySee(actsOnIt, isRequester, filter, ids, known) ? known : null;
    }

    private async Task<FormResult> EvaluateTaskAsync(WorkflowRun run, NodeDef node, IDictionary<string, object?> input, string email, bool applyDefaults, CancellationToken ct)
    {
        // Formulas in the task's fields can use everything already on the request (the form's answers,
        // earlier steps), so "required when total >= 150" works here too.
        var ambient = Json.ToValues(run.ContextJson);
        var def = Json.ParseDefinition(run.DefinitionJson);
        var students = await StudentsForTaskAsync(run, def, ambient, email, ct);
        if (students is not null) await Students.RestoreAsync(def, ambient, students, ct);
        ambient["rates"] = await _calendar.RatesAsync(ct);
        // Files already on the request stay usable whoever uploaded them: a task done again by a stand-in
        // or an admin must be able to keep the receipts the first person attached.
        var usable = await _attachments.UsableForRunAsync(email, run, ct);
        foreach (var a in await _db.Attachments.AsNoTracking().Where(a => a.RunId == run.Id)
                     .Select(a => new { a.PublicId, a.FileName, a.Size }).ToListAsync(ct))
            usable.TryAdd(a.PublicId, new AttachmentInfo(a.PublicId, a.FileName, a.Size));
        var result = FormEvaluator.Evaluate(TaskForm(node), input, ambient, applyDefaults: applyDefaults,
            attachments: usable, closedDays: await _calendar.ClosedDaysAsync(ct),
            staff: await StaffForAsync(TaskForm(node).Fields, input, ct, email, run.SubmitterEmail), places: await _calendar.PlacesAsync(ct),
            locked: ambient);   // a task done again keeps its read-only answers
        DistrictAddresses.Check(def, result, _domains);
        // Without student access, nothing worked out from a student goes back to the browser.
        if (students is null)
            foreach (var key in StudentData.KeysOf(def).Where(k => TaskForm(node).Fields.Any(f => f.Type == FieldTypes.Calculated && string.Equals(f.Key, k, StringComparison.OrdinalIgnoreCase))))
                if (result.Values.ContainsKey(key)) result.Values[key] = null;
        return result;
    }

    public async Task<FormResult?> EvaluateTaskAsync(int taskId, IDictionary<string, object?> input, string email, bool isAdmin, bool applyDefaults, CancellationToken ct) =>
        await OpenTaskAsync(taskId, email, isAdmin, ct) is { } open ? await EvaluateTaskAsync(open.Run, open.Node, input, email, applyDefaults, ct) : null;

    /// <summary>The request a pending task belongs to, if this person may upload a file to it.</summary>
    public async Task<(WorkflowRun Run, FormDefinition Form)?> TaskUploadTargetAsync(int taskId, string email, bool isAdmin, CancellationToken ct) =>
        await OpenTaskAsync(taskId, email, isAdmin, ct) is { } open ? (open.Run, TaskForm(open.Node)) : null;

    /// <summary>Completes a task: checks its fields, adds the answers (and any files) to the request, and moves on.</summary>
    public async Task<(FormResult? Form, ActionResult Result)> CompleteTaskAsync(int taskId, IDictionary<string, object?> input, string email, string name, bool isAdmin, CancellationToken ct)
    {
        if (await OpenTaskAsync(taskId, email, isAdmin, ct) is not { } open)
            return (null, ActionResult.Fail("This task is no longer waiting for you. Refresh to see the latest."));
        var (task, run, node, onBehalf) = open;
        var form = await EvaluateTaskAsync(run, node, input, email, applyDefaults: false, ct);
        if (!form.IsValid) return (form, ActionResult.Fail("Please fix the highlighted fields."));
        // Checking a memo's wording (queue #59): the reviewer's paragraphs replace the draft's, and it becomes final.
        RunMemo? reviewed = null;
        if (node.Type == NodeTypes.Memo)
        {
            reviewed = await _db.RunMemos.Where(m => m.RunId == run.Id && m.NodeId == node.Id && m.Status == RunMemoStatus.Draft)
                .OrderByDescending(m => m.Id).FirstOrDefaultAsync(ct);
            if (reviewed is null) return (null, ActionResult.Fail("The memo to check was not found. Refresh to see the latest."));
            var content = System.Text.Json.JsonSerializer.Deserialize<FrozenMemo>(reviewed.ContentJson, Json.Options) ?? new FrozenMemo();
            var edited = (input.TryGetValue("_memo", out var raw) ? raw as List<object?> : null)?.Select(Values.ToText).ToList();
            if (edited is null) return (form, ActionResult.Fail("The memo's paragraphs were not sent. Refresh and try again."));
            if (Memos.ApplyEdits(content, edited) is { } problem) return (form, ActionResult.Fail(problem));
            content.Draft = false;
            reviewed.ContentJson = Json.Serialize(content);
            reviewed.Status = RunMemoStatus.Final;
            reviewed.ReviewedBy = email;
            reviewed.ReviewedAt = DateTime.UtcNow;
        }

        var who = string.IsNullOrWhiteSpace(name) ? email : $"{name} ({email})";
        if (task.StandsInFor(email) is { } original) who += $", standing in for {original}";
        else if (task.IsEscalatedTo(email)) who += ", after the step was escalated";
        else if (onBehalf)
        {
            who += ", an admin acting on behalf of " + string.Join(", ", task.AssigneeList);
            _db.AuditEntries.Add(new AuditEntry
            {
                At = DateTime.UtcNow, ActorEmail = email, ActorName = name, Action = "task.override-completed",
                Target = $"{run.WorkflowName} #{run.Id}", Detail = $"Task “{task.Title}”, on behalf of {string.Join(", ", task.AssigneeList)}.",
            });
        }
        task.Status = ApprovalStatus.Done;
        task.DecidedBy = email;
        task.DecidedAt = DateTime.UtcNow;

        var def = Json.ParseDefinition(run.DefinitionJson);
        var state = await LoadAsync(run, ct);
        // A task done before (and sent back since) shows what changed, like a resubmitted form.
        var doneBefore = await _db.ApprovalTasks.AnyAsync(t => t.RunId == run.Id && t.NodeId == node.Id && t.Id != task.Id && t.Kind == TaskKinds.Task
            && t.Status == ApprovalStatus.Done, ct);
        if (doneBefore)
        {
            var fields = node.Fields ?? new List<FieldDef>();
            var (adjusted, previous) = Changes(fields, state.Context, form.Values, StudentData.KeysOf(def));
            RememberPrevious(state.Context, fields, previous);
            if (adjusted.Count > 0)
                state.NewEvents.Add(new RunEvent(DateTime.Now, node.Id, "info", $"{task.Title}: answers updated{Adjusted(adjusted)}."));
        }
        // The request's files, worked out again from the form and every task (with this task's new
        // answers), so a task done twice never lists a file twice. New uploads now belong to the request.
        var answers = new Dictionary<string, object?>(state.Context, StringComparer.OrdinalIgnoreCase);
        foreach (var field in (node.Fields ?? new List<FieldDef>()).Where(f => !FieldTypes.IsLayout(f.Type) && !string.IsNullOrWhiteSpace(f.Key)))
            answers[field.Key] = form.Values.TryGetValue(field.Key, out var v) ? v : null;
        var files = AllFiles(def, answers);
        state.Context["attachments"] = files;
        var fileIds = files.OfType<Dictionary<string, object?>>().Select(f => Values.ToText(f.GetValueOrDefault("id"))).ToList();
        foreach (var attachment in await _db.Attachments.Where(a => fileIds.Contains(a.PublicId) && a.OwnerEmail == email && a.RunId == null).ToListAsync(ct))
            attachment.RunId = run.Id;
        // Done again after being sent back: files taken off the task are deleted, not left downloadable.
        var removedFiles = doneBefore
            ? await _db.Attachments.Where(a => a.RunId == run.Id && !fileIds.Contains(a.PublicId)).ToListAsync(ct)
            : new List<Attachment>();
        if (removedFiles.Count > 0)
        {
            _db.Attachments.RemoveRange(removedFiles);
            state.NewEvents.Add(new RunEvent(DateTime.Now, node.Id, "info",
                $"Removed {removedFiles.Count} file{(removedFiles.Count == 1 ? "" : "s")} taken off the task: {string.Join(", ", removedFiles.Select(f => f.FileName))}."));
        }
        await Signatures.MarkUsedAsync(_db, Signatures.Stamp(state.Context, node.Fields ?? new List<FieldDef>(), form.Values,
            new Dictionary<string, object?>(state.Context, StringComparer.OrdinalIgnoreCase), name, await Signatures.CurrentAsync(_db, email, ct)), ct);
        await (await EngineAsync(run, ct)).ResumeWithTaskAsync(def.Flow, state, who, form.Values, ct);
        if (reviewed is not null && !Memos.WaitsForApproval(System.Text.Json.JsonSerializer.Deserialize<FrozenMemo>(reviewed.ContentJson, Json.Options) ?? new FrozenMemo()))
            EnqueueMemoPdf(run, reviewed, DateTime.UtcNow);
        if (!await TrySaveAsync(run, state, ct))
            return (form, ActionResult.Fail(Raced));
        _attachments.DeleteFiles(removedFiles);   // only once the database agrees they are gone
        return (form, new ActionResult(true, RunId: run.Id));
    }

    /// <summary>
    /// Records an approver's decision. The person may be one of the step's approvers, someone standing
    /// in for one, someone the step was escalated to, or an admin acting on their behalf.
    /// </summary>
    public async Task<ActionResult> DecideAsync(int taskId, string email, string name, bool isAdmin, ApprovalAction action, string? comment, CancellationToken ct,
        bool restartApprovals = false)
    {
        var task = await _db.ApprovalTasks.FirstOrDefaultAsync(t => t.Id == taskId, ct);
        if (task is null) return ActionResult.Fail("That approval no longer exists.");
        if (task.Kind == TaskKinds.Task) return ActionResult.Fail("This is a task to complete, not an approval.");
        if (task.Status == ApprovalStatus.Pending) await StandIns.PruneAsync(_db, task, ct);   // an ended stand-in no longer decides
        if (!task.CanBeDecidedBy(email) && !isAdmin) return ActionResult.Fail("This approval is not assigned to you.");
        if (task.Status != ApprovalStatus.Pending) return ActionResult.Fail($"This was already {task.Status.ToLowerInvariant()} by {task.DecidedBy}.");

        var run = await _db.Runs.FirstOrDefaultAsync(r => r.Id == task.RunId, ct);
        await _defs.FillAsync(_db, run, ct);
        if (run is null || run.Status != RunStatus.WaitingApproval || run.CurrentNodeId != task.NodeId)
            return ActionResult.Fail("The request is no longer waiting on this approval.");
        if (run.IsTest && run.SubmitterEmail != email) return ActionResult.Fail("This approval is not assigned to you.");
        // Audit fix (Dec 7, 2026): an admin cannot use the admin override on a request they sent themselves.
        if (!run.IsTest && !task.CanBeDecidedBy(email) && string.Equals(email, run.SubmitterEmail, StringComparison.OrdinalIgnoreCase))
            return ActionResult.Fail("You cannot decide your own request. Ask another administrator.");

        comment = string.IsNullOrWhiteSpace(comment) ? null : comment.Trim();
        if (comment?.Length > 2000) comment = comment[..2000];
        if (action == ApprovalAction.Return && comment is null)
            return ActionResult.Fail("Say what needs changing, so the requester knows what to fix.");

        var approved = action == ApprovalAction.Approve;
        var who = string.IsNullOrWhiteSpace(name) ? email : $"{name} ({email})";
        // Whose approval this counts as when every approver must sign: their own, or the person they stand in for.
        var countsAs = email;
        var completesStep = false; // escalation and admin override decide the whole step, whatever its rule
        if (task.IsAssignedTo(email))
        {
        }
        else if (task.StandsInFor(email) is { } original)
        {
            who += $", standing in for {original}";
            countsAs = original;
        }
        else if (task.IsEscalatedTo(email))
        {
            who += ", after the step was escalated";
            completesStep = true;
        }
        else
        {
            // An admin deciding a step they were not asked to approve is allowed, but never invisible:
            // the request's timeline says so and it goes in the audit log.
            who += ", an admin acting on behalf of " + string.Join(", ", task.AssigneeList);
            completesStep = true;
            _db.AuditEntries.Add(new AuditEntry
            {
                At = DateTime.UtcNow, ActorEmail = email, ActorName = name,
                Action = action switch { ApprovalAction.Approve => "approval.override-approved", ApprovalAction.Reject => "approval.override-rejected", _ => "approval.override-returned" },
                Target = $"{run.WorkflowName} #{run.Id}",
                Detail = $"Step “{task.Title}”, on behalf of {string.Join(", ", task.AssigneeList)}." + (comment is null ? "" : $" Comment: {comment}"),
            });
        }

        if (action == ApprovalAction.Return)
        {
            // Back to the requester. The step is not decided; it will be asked again after they resubmit.
            task.Status = ApprovalStatus.Returned;
            task.DecidedBy = email;
            task.Comment = comment;
            task.DecidedAt = DateTime.UtcNow;
            var state = await LoadAsync(run, ct);
            state.Status = RunStatus.ChangesRequested;
            // The approver can ask for every approval to be given again once the request comes back.
            var restart = restartApprovals && state.Context.GetValueOrDefault("approvals") is List<object?> { Count: > 0 };
            if (restart) state.Context["_restart"] = true;
            state.NewEvents.Add(new RunEvent(DateTime.Now, task.NodeId, "returned", $"Sent back for changes by {who} — “{comment}”" +
                (restart ? " Approvals will start again from the beginning when it is resubmitted." : "")));
            var returner = string.IsNullOrWhiteSpace(name) ? email : name;
            await NotifyAsync(run, new[] { run.SubmitterEmail }, $"Changes needed: {run.Label}",
                $"{returner} sent your request back for changes:\n\n{comment}\n\nOpen the request, choose “Edit and resubmit”, and it will go back to " +
                (restart ? "the first approver." : "the same approver."),
                $"/Requests/Detail/{run.Id}", ct, urgent: true,
                Card(run, "Changes needed", EmailTones.Amber, "Your request was sent back for changes",
                    $"**{returner}** looked at your request and needs some changes before it can go on.", "Edit and resubmit", WhySubmitter,
                    new[] { new EmailRow("Next", restart ? "Approvals start again from the first approver when you resubmit" : $"Goes back to {returner} when you resubmit") },
                    new[] { new EmailNote($"{returner} wrote", comment ?? "", EmailTones.Amber) }));
            return await TrySaveAsync(run, state, ct) ? new ActionResult(true, RunId: run.Id) : ActionResult.Fail(Raced);
        }

        // "All must approve": collect approvals until everyone has; a rejection still ends it at once.
        if (approved && task.Rule == ApprovalRules.All && !completesStep)
        {
            if (task.HasApproved(countsAs))
                return ActionResult.Fail(countsAs == email ? "You have already approved this. It is waiting for the other approvers."
                    : $"{countsAs} has already approved this. It is waiting for the other approvers.");
            var approvedBy = task.ApprovedByList.Append(countsAs).Distinct().ToList();
            var remaining = task.AssigneeList.Except(approvedBy).ToList();
            task.ApprovedBy = ApprovalTask.Pack(approvedBy);
            if (remaining.Count > 0)
            {
                var note = comment is null ? "" : $" — “{comment}”";
                _db.RunEvents.Add(new RunEventRow
                {
                    RunId = run.Id, At = DateTime.UtcNow, NodeId = task.NodeId, Kind = "approved",
                    Message = $"Approved by {who}{note} ({approvedBy.Count} of {approvedBy.Count + remaining.Count}). Still waiting for {string.Join(", ", remaining)}.",
                });
                run.UpdatedAt = DateTime.UtcNow;
                run.Version++;
                try
                {
                    await _db.SaveChangesAsync(ct);
                    return new ActionResult(true, RunId: run.Id);
                }
                catch (DbUpdateConcurrencyException)
                {
                    _db.ChangeTracker.Clear();
                    return ActionResult.Fail(Raced);
                }
            }
        }

        task.Status = approved ? ApprovalStatus.Approved : ApprovalStatus.Rejected;
        task.DecidedBy = email;
        task.Comment = comment;
        task.DecidedAt = DateTime.UtcNow;

        var def = Json.ParseDefinition(run.DefinitionJson);
        var resumed = await LoadAsync(run, ct);
        // Approving signs the form's line assigned to this step (queue #49) or to this position of a chain (#56),
        // with the approver's own name and picture.
        if (approved && def.Flow.Nodes.FirstOrDefault(n => n.Id == task.NodeId) is { } decidedNode
            && ApproverSignatures.LineAt(def, decidedNode, ApproverSignatures.SlotNow(decidedNode, resumed.Context)) is { } line)
        {
            var signer = string.IsNullOrWhiteSpace(name) ? email : name.Trim();
            resumed.Context[line.Key] = signer;
            await Signatures.MarkUsedAsync(_db, Signatures.Stamp(resumed.Context, new[] { line },
                new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase) { [line.Key] = signer }, null, signer,
                await Signatures.CurrentAsync(_db, email, ct)), ct);
            ApproverSignatures.MarkSigned(resumed.Context, line.Key, DateTime.UtcNow);
            resumed.NewEvents.Add(new RunEvent(DateTime.Now, task.NodeId, "info", $"“{line.Label}” signed by {signer}."));
        }
        await (await EngineAsync(run, ct)).ResumeWithDecisionAsync(def.Flow, resumed, new ApprovalDecision { Approved = approved, By = who, Email = email, Comment = comment }, ct);
        return await TrySaveAsync(run, resumed, ct) ? new ActionResult(true, RunId: run.Id) : ActionResult.Fail(Raced);
    }

    /// <summary>
    /// Sends a task back. When an earlier task step was done on this request (for example the traveller's
    /// "after the trip" details, now being reconciled), it goes back to that step and its assignee is told
    /// why; otherwise it goes back to the requester to edit and resubmit, like an approver's "send back".
    /// </summary>
    public async Task<ActionResult> ReturnTaskAsync(int taskId, string email, string name, bool isAdmin, string? comment, CancellationToken ct)
    {
        if (await OpenTaskAsync(taskId, email, isAdmin, ct) is not { } open)
            return ActionResult.Fail("This task is no longer waiting for you. Refresh to see the latest.");
        var (task, run, node, onBehalf) = open;
        comment = string.IsNullOrWhiteSpace(comment) ? null : comment.Trim();
        if (comment is null) return ActionResult.Fail("Say what needs changing, so the person knows what to fix.");
        if (comment.Length > 2000) comment = comment[..2000];

        var who = string.IsNullOrWhiteSpace(name) ? email : $"{name} ({email})";
        if (task.StandsInFor(email) is { } original) who += $", standing in for {original}";
        else if (task.IsEscalatedTo(email)) who += ", after the step was escalated";
        else if (onBehalf)
        {
            who += ", an admin acting on behalf of " + string.Join(", ", task.AssigneeList);
            _db.AuditEntries.Add(new AuditEntry
            {
                At = DateTime.UtcNow, ActorEmail = email, ActorName = name, Action = "task.override-returned",
                Target = $"{run.WorkflowName} #{run.Id}", Detail = $"Task “{task.Title}”, on behalf of {string.Join(", ", task.AssigneeList)}. Comment: {comment}",
            });
        }
        task.Status = ApprovalStatus.Returned;
        task.DecidedBy = email;
        task.Comment = comment;
        task.DecidedAt = DateTime.UtcNow;

        var def = Json.ParseDefinition(run.DefinitionJson);
        var state = await LoadAsync(run, ct);
        var sender = string.IsNullOrWhiteSpace(name) ? email : name;
        var earlier = (await _db.ApprovalTasks.AsNoTracking()
                .Where(t => t.RunId == run.Id && t.Kind == TaskKinds.Task && t.Status == ApprovalStatus.Done && t.NodeId != node.Id)
                .OrderByDescending(t => t.DecidedAt).ThenByDescending(t => t.Id).ToListAsync(ct))
            .FirstOrDefault(t => def.Flow.Nodes.Any(n => n.Id == t.NodeId && n.Type == NodeTypes.Task));
        if (earlier is not null)
        {
            state.NewEvents.Add(new RunEvent(DateTime.Now, node.Id, "returned", $"Sent back to “{earlier.Title}” by {who} — “{comment}”"));
            await (await EngineAsync(run, ct)).ReturnToTaskAsync(def.Flow, state, earlier.NodeId, ct);
            // The comment travels with the task, so it is in the email and on the task itself.
            if (state.PendingApproval is { } again)
                again.Instructions = $"Sent back by {sender}: {comment}" + (again.Instructions.Length > 0 ? "\n\n" + again.Instructions : "");
        }
        else
        {
            state.Status = RunStatus.ChangesRequested;
            state.NewEvents.Add(new RunEvent(DateTime.Now, node.Id, "returned", $"Sent back for changes by {who} — “{comment}”"));
            await NotifyAsync(run, new[] { run.SubmitterEmail }, $"Changes needed: {run.Label}",
                $"{sender} sent your request back for changes:\n\n{comment}\n\nOpen the request, choose “Edit and resubmit”, and it will go back to the same step.",
                $"/Requests/Detail/{run.Id}", ct, urgent: true,
                Card(run, "Changes needed", EmailTones.Amber, "Your request was sent back for changes",
                    $"**{sender}** looked at your request and needs some changes before it can go on.", "Edit and resubmit", WhySubmitter,
                    new[] { new EmailRow("Next", $"Goes back to “{task.Title}” when you resubmit") },
                    new[] { new EmailNote($"{sender} wrote", comment ?? "", EmailTones.Amber) }));
        }
        return await TrySaveAsync(run, state, ct) ? new ActionResult(true, RunId: run.Id) : ActionResult.Fail(Raced);
    }

    private static readonly System.Text.RegularExpressions.Regex EmailShape = new(@"^[^@\s;,<>]+@[^@\s;,<>]+\.[^@\s;,<>]+$");

    /// <summary>
    /// Hands a waiting approval or task to someone else. A person it is assigned to hands over their own
    /// place; a workflow owner or an admin (or a stand-in, or someone it was escalated to) replaces
    /// everyone it is waiting for. Recorded on the timeline and in the audit log.
    /// </summary>
    /// <param name="placeOf">Queue #88: an admin hands over this person's own place (someone who left or changed role).</param>
    public async Task<ActionResult> ForwardAsync(int taskId, string email, string name, bool isAdmin, bool canManage, string? to, string? note,
        IReadOnlyList<string>? allowedDomains, CancellationToken ct, string? placeOf = null)
    {
        var task = await _db.ApprovalTasks.FirstOrDefaultAsync(t => t.Id == taskId, ct);
        if (task is null || task.Status != ApprovalStatus.Pending) return ActionResult.Fail("This is no longer waiting on anyone. Refresh to see the latest.");
        await StandIns.PruneAsync(_db, task, ct);   // an ended stand-in no longer passes it on
        if (!task.CanBeDecidedBy(email) && !isAdmin && !canManage) return ActionResult.Fail("This is not yours to pass on.");
        if (placeOf is not null && (!isAdmin || !task.IsAssignedTo(placeOf))) return ActionResult.Fail($"{placeOf} is not asked on this step.");
        var run = await _db.Runs.FirstOrDefaultAsync(r => r.Id == task.RunId, ct);
        await _defs.FillAsync(_db, run, ct);
        if (run is null || !RunStatus.IsWaitingOnPeople(run.Status) || run.CurrentNodeId != task.NodeId)
            return ActionResult.Fail("The request is no longer waiting on this step.");
        if (run.IsTest) return ActionResult.Fail("A test request cannot be passed to someone else: it only ever goes to the person testing.");
        // Audit fix (Dec 7, 2026): the requester never chooses who approves their own request, even as its owner or
        // an admin. They may only pass on a task that asks them (for example "upload the receipts").
        var requester = email.Length > 0 && string.Equals(email, run.SubmitterEmail, StringComparison.OrdinalIgnoreCase);
        if (requester && (task.Kind != TaskKinds.Task || !task.CanBeDecidedBy(email) || placeOf is not null))
            return ActionResult.Fail("You cannot pass on a step of your own request. Ask another administrator or the form's owner.");

        to = (to ?? "").Trim().ToLowerInvariant();
        note = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        if (note?.Length > 1000) note = note[..1000];
        if (!EmailShape.IsMatch(to) || to.Length > 254) return ActionResult.Fail("Enter one email address to pass this on to.");
        if (allowedDomains is { Count: > 0 } domains && !domains.Any(d => to.EndsWith("@" + d, StringComparison.OrdinalIgnoreCase)))
            return ActionResult.Fail($"Only district addresses can be chosen ({string.Join(" or ", domains.Select(d => "@" + d))}).");
        if (to == run.SubmitterEmail.ToLowerInvariant()) return ActionResult.Fail("A request cannot be passed to the person who asked for it.");
        if (task.IsAssignedTo(to)) return ActionResult.Fail($"{to} is already being asked.");

        var isTask = task.Kind == TaskKinds.Task;
        // The place being handed over: the person's own, or the one they stand in for. Owners, admins and
        // people it was escalated to have no place of their own, so they replace everyone.
        var slot = placeOf is not null ? placeOf.Trim().ToLowerInvariant()
            : task.IsAssignedTo(email) ? email.ToLowerInvariant() : task.StandsInFor(email)?.ToLowerInvariant();
        var ownPlace = slot is not null;
        if (ownPlace && task.HasApproved(slot!)) return ActionResult.Fail("This step has already been approved for your place, so there is nothing to pass on.");
        var before = task.AssigneeList.ToList();
        var after = ownPlace ? before.Select(a => a == slot ? to : a).Distinct().ToList() : new List<string> { to };
        task.Assignees = ApprovalTask.Pack(after);
        task.ApprovedBy = ApprovalTask.Pack(task.ApprovedByList.Where(after.Contains));
        if (task.ApprovedBy == ";;") task.ApprovedBy = "";
        // Stand-ins follow the people now asked: worked out again for the new list.
        var standIns = await StandInsForAsync(after, run.SubmitterEmail, ct);
        task.StandIns = standIns.Count == 0 ? "" : ";" + string.Join(";", standIns.Select(p => $"{p.StandIn}={p.For}")) + ";";
        task.RebuildExtra();
        task.ReminderCount = 0;
        task.LastReminderAt = null;

        var state = await LoadAsync(run, ct);
        // An approval chain remembers who each step asks; keep it in step with the change.
        if (!isTask && state.Context.GetValueOrDefault("chain") is Dictionary<string, object?> chain
            && chain.GetValueOrDefault("steps") is List<object?> steps && Values.TryToNumber(chain.GetValueOrDefault("index"), out var position)
            && position >= 0 && position < steps.Count && steps[(int)position] is Dictionary<string, object?> step)
            step["approvers"] = after.Cast<object?>().ToList();

        var who = string.IsNullOrWhiteSpace(name) ? email : $"{name} ({email})";
        var replaced = slot ?? string.Join(", ", before);
        state.NewEvents.Add(new RunEvent(DateTime.Now, task.NodeId, "info",
            $"{task.Title}: passed from {replaced} to {to} by {who}{(note is null ? "" : $" — “{note}”")}"));
        _db.AuditEntries.Add(new AuditEntry
        {
            At = DateTime.UtcNow, ActorEmail = email, ActorName = name, Action = isTask ? "task.forwarded" : "approval.forwarded",
            Target = $"{run.WorkflowName} #{run.Id}", Detail = $"“{task.Title}” passed from {replaced} to {to}." + (note is null ? "" : $" Note: {note}"),
        });
        var label = run.Label;
        var sender = string.IsNullOrWhiteSpace(name) ? email : name;
        await NotifyAsync(run, new[] { to }.Concat(standIns.Select(p => p.StandIn)), isTask ? $"Task for you: {label}" : $"Approval needed: {label}",
            $"{sender} passed this to you: {StepText(task.Title, task.Position)}." +
            (note is null ? "" : $"\n\nNote: {note}") + (task.Instructions.Length > 0 ? "\n\n" + task.Instructions : ""),
            $"/Requests/Detail/{run.Id}", ct, card: Card(run, isTask ? "Task for you" : "Approval needed", EmailTones.Blue,
                $"{label} was passed to you", $"**{sender}** passed this {(isTask ? "task" : "approval")} to you. " +
                (isTask ? "Open it to complete it." : "Nothing happens until you approve, send it back, or reject it."),
                isTask ? "Open task" : "Review and decide", "You got this because the step was passed to you (or to someone you are standing in for).",
                new[] { new EmailRow("Your step", StepText(task.Title, task.Position)) },
                new[] { new EmailNote($"Note from {sender}", note ?? ""), new EmailNote("Instructions for this step", task.Instructions) }));
        return await TrySaveAsync(run, state, ct) ? new ActionResult(true, RunId: run.Id) : ActionResult.Fail(Raced);
    }
}
