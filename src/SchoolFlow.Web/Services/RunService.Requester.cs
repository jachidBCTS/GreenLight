using Microsoft.EntityFrameworkCore;
using SchoolFlow.Core;
using SchoolFlow.Core.Expressions;
using SchoolFlow.Core.Forms;
using SchoolFlow.Core.Freshservice;
using SchoolFlow.Core.Workflows;
using SchoolFlow.Web.Data;

namespace SchoolFlow.Web.Services;

/// <summary>What the requester does: resubmit, withdraw, share, comment (and tracking which answers changed). Split out of RunService.cs (queue #108).</summary>
public sealed partial class RunService
{
    // ---- change tracking --------------------------------------------------------------

    /// <summary>
    /// The fields whose answer changed: their labels (for the timeline) and how each read before (for
    /// "Edited · was: …"). Student details are listed by label but their old values are not kept.
    /// </summary>
    internal static (List<string> Labels, Dictionary<string, string> Previous) Changes(IEnumerable<FieldDef> fields,
        IDictionary<string, object?> before, IDictionary<string, object?> after, HashSet<string> tainted)
    {
        var labels = new List<string>();
        var previous = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var field in fields)
        {
            if (FieldTypes.IsLayout(field.Type) || string.IsNullOrWhiteSpace(field.Key)) continue;
            var old = before.TryGetValue(field.Key, out var o) ? o : null;
            var now = after.TryGetValue(field.Key, out var n) ? n : null;
            if (ResubmitGuard.SameAnswer(field, old, now)) continue;
            labels.Add(string.IsNullOrWhiteSpace(field.Label) ? field.Key : field.Label.Trim());
            if (tainted.Contains(field.Key) || field.Type == FieldTypes.Student) continue;
            var shown = field.Type == FieldTypes.Table && old is List<object?> rows
                ? $"{rows.Count} row{(rows.Count == 1 ? "" : "s")}"
                : Ui.Display(old, field.Type, field.Format, field.Decimals);
            previous[field.Key] = shown.Length > 300 ? shown[..300] + "…" : shown;
        }
        return (labels, previous);
    }

    /// <summary>Replaces the remembered "before" values for these fields with this round's changes.</summary>
    private static void RememberPrevious(Dictionary<string, object?> context, IEnumerable<FieldDef> fields, Dictionary<string, string> previous)
    {
        var store = context.GetValueOrDefault("_previous") as Dictionary<string, object?> ?? Values.NewDict();
        foreach (var field in fields) store.Remove(field.Key);
        foreach (var (key, value) in previous) store[key] = value;
        if (store.Count == 0) context.Remove("_previous"); else context["_previous"] = store;
    }

    private static string Adjusted(List<string> labels) => labels.Count == 0 ? "" :
        $" (adjusted: {string.Join(", ", labels.Take(8))}{(labels.Count > 8 ? $" and {labels.Count - 8} more" : "")})";

    // ---- the requester's own actions ---------------------------------------------------

    /// <summary>
    /// Resubmits a request that an approver sent back. The answers are checked against the version of the
    /// form the request started on, and the request returns to the approval step that asked for changes.
    /// </summary>
    public async Task<(FormResult? Form, ActionResult Result)> ResubmitAsync(int runId, Dictionary<string, object?> input, string email, string name, CancellationToken ct)
    {
        var run = await _db.Runs.FirstOrDefaultAsync(r => r.Id == runId, ct);
        await _defs.FillAsync(_db, run, ct);
        if (run is null || run.SubmitterEmail != email || email.Length == 0) return (null, ActionResult.Fail("Request not found."));
        if (run.Status != RunStatus.ChangesRequested) return (null, ActionResult.Fail("This request is not waiting for changes."));

        var def = ApproverSignatures.LockForRequester(Json.ParseDefinition(run.DefinitionJson));
        var ambient = Values.NewDict();
        ambient["submitter"] = SubmitterRecord(email, run.SubmitterName);
        ambient["rates"] = await _calendar.RatesAsync(ct);
        var form = FormEvaluator.Evaluate(def.Form, input, ambient, departments: await ActiveDepartmentsAsync(ct), locations: await ActiveLocationsAsync(ct),
            attachments: await _attachments.UsableForRunAsync(email, run, ct), closedDays: await _calendar.ClosedDaysAsync(ct),
            students: await new AccessService(_db, _roster).StudentsForAsync(def.Form, input, email, ct, _scope), allowedDomains: _domains,
            perDiem: _perDiem is null ? null : await _perDiem.DirectoryForAsync(def.Form, input, ct),
            staff: await StaffForAsync(def.Form.Fields, input, ct, email), places: await _calendar.PlacesAsync(ct),
            locked: Json.ToValues(run.ContextJson),   // read-only answers keep what the request was submitted with
            // Queue #107: the same earlier request keeps the answers it had when picked.
            links: await Links.DirectoryAsync(def.Form, input, email, run.IsTest, ct, kept: Json.ToValues(run.ContextJson), exceptRunId: run.Id));
        DistrictAddresses.Check(def, form, _domains);
        if (!form.IsValid) return (form, ActionResult.Fail("Please fix the highlighted fields."));

        var state = await LoadAsync(run, ct);
        var before = new Dictionary<string, object?>(state.Context, StringComparer.OrdinalIgnoreCase);
        // What the approver will see as "Edited · was: …", and whether approvals already given still count.
        var (adjusted, previous) = Changes(def.Form.Fields, before, form.Values, StudentData.KeysOf(def));
        var restart = state.Context.Remove("_restart") ||
            (before.GetValueOrDefault("approvals") is List<object?> { Count: > 0 }
             && ResubmitGuard.Reasons(def.Flow, run.CurrentNodeId, def.Form.Fields, before, form.Values).Count > 0);
        // Approvals start again: the lines approvers signed are cleared, to be signed again (queue #49).
        if (restart) foreach (var line in ApproverSignatures.Lines(def).Keys) form.Values[line] = null;
        foreach (var kv in form.Values) state.Context[kv.Key] = kv.Value;
        run.LinksTo = RequestLinkService.LinksIn(def.Form, form.Values);   // queue #107
        // Audit fix (Dec 7, 2026): also forget when each line was signed, as ApproverSignatures.Clear does elsewhere.
        if (restart) foreach (var node in def.Flow.Nodes) ApproverSignatures.Clear(state.Context, node);
        // Queue #122: an automatic title is worked out again from the changed answers; a typed one only if sent.
        var automatic = RequestTitle.From(def.Form, state.Context);
        if (automatic is not null || input.ContainsKey(WorkflowRun.TitleKey))
        {
            run.Title = WorkflowRun.CleanTitle(automatic ?? input[WorkflowRun.TitleKey]);
            // {{run.title}} in later steps, emails and tickets reads the new title.
            if (state.Context.GetValueOrDefault("run") is Dictionary<string, object?> runInfo) runInfo["title"] = run.Title;
        }
        RememberPrevious(state.Context, def.Form.Fields, previous);
        await Signatures.MarkUsedAsync(_db, Signatures.Stamp(state.Context, def.Form.Fields, form.Values, before, name,
            await Signatures.CurrentAsync(_db, email, ct)), ct);
        // The request's files: the form's (as resubmitted) and any that completed tasks added.
        var files = AllFiles(def, state.Context);
        state.Context["attachments"] = files;
        var fileIds = files.OfType<Dictionary<string, object?>>().Select(f => Values.ToText(f.GetValueOrDefault("id"))).ToList();
        foreach (var attachment in await _db.Attachments.Where(a => fileIds.Contains(a.PublicId) && a.OwnerEmail == email && a.RunId == null).ToListAsync(ct))
            attachment.RunId = run.Id;
        // Files the requester took off the request are deleted, not left attached and downloadable.
        var removedFiles = await _db.Attachments.Where(a => a.RunId == run.Id && !fileIds.Contains(a.PublicId)).ToListAsync(ct);
        if (removedFiles.Count > 0)
        {
            _db.Attachments.RemoveRange(removedFiles);
            state.NewEvents.Add(new RunEvent(DateTime.Now, state.CurrentNodeId, "info",
                $"Removed {removedFiles.Count} file{(removedFiles.Count == 1 ? "" : "s")} taken off the request: {string.Join(", ", removedFiles.Select(f => f.FileName))}."));
        }

        var department = def.Form.Fields.Where(f => f.Type == FieldTypes.Department).Select(f => form.Values.GetValueOrDefault(f.Key)).OfType<Dictionary<string, object?>>().FirstOrDefault();
        if (department is not null && Values.TryToNumber(department.GetValueOrDefault("id"), out var departmentId))
        {
            if (!run.IsTest) run.DepartmentId = (long)departmentId;
            run.DepartmentName = Values.ToText(department.GetValueOrDefault("name"));
        }
        else if (def.Form.Fields.Any(f => f.Type == FieldTypes.Department))
        {
            // Queue #104: an optional department cleared: its final approvers no longer see the request.
            run.DepartmentId = null;
            run.DepartmentName = "";
        }

        state.NewEvents.Add(new RunEvent(DateTime.Now, state.CurrentNodeId, "info",
            $"Resubmitted with changes by {name}{Adjusted(adjusted)}."));
        if (PerDiemService.WarningFor(def.Form, form.Values) is string perDiemWarning)
            state.NewEvents.Add(new RunEvent(DateTime.Now, state.CurrentNodeId, "warning", perDiemWarning));
        await (await EngineAsync(run, ct)).ReenterApprovalAsync(def.Flow, state, ct, restart);
        if (!await TrySaveAsync(run, state, ct))
            return (form, ActionResult.Fail("The request changed while you were editing. Refresh and try again."));
        _attachments.DeleteFiles(removedFiles);   // only once the database agrees they are gone
        return (form, new ActionResult(true, RunId: run.Id));
    }

    /// <summary>Lets the requester take back a request that is still waiting for approval (or for their own changes).</summary>
    public async Task<ActionResult> WithdrawAsync(int runId, string email, string name, CancellationToken ct)
    {
        var run = await _db.Runs.FirstOrDefaultAsync(r => r.Id == runId, ct);
        await _defs.FillAsync(_db, run, ct);
        if (run is null || run.SubmitterEmail != email || email.Length == 0) return ActionResult.Fail("Request not found.");
        if (run.Status is not (RunStatus.WaitingApproval or RunStatus.ChangesRequested))
            return ActionResult.Fail("This request can no longer be withdrawn: it has already been approved or has finished.");

        // The people who were being asked no longer need to do anything.
        var waiting = await _db.ApprovalTasks.AsNoTracking().Where(t => t.RunId == run.Id && t.Status == ApprovalStatus.Pending).ToListAsync(ct);
        var approvers = waiting.SelectMany(t => t.AssigneeList.Concat(t.StandInPairs.Select(p => p.StandIn)).Concat(t.EscalatedList)).Distinct().ToList();
        var state = await LoadAsync(run, ct);
        state.Status = RunStatus.Cancelled;
        state.PendingApproval = null;
        state.NewEvents.Add(new RunEvent(DateTime.Now, null, "cancelled", $"Withdrawn by {name}."));
        await NotifyAsync(run, approvers, $"Withdrawn: {run.Label}",
            $"{name} withdrew this request, so it no longer needs your decision.", $"/Requests/Detail/{run.Id}", ct,
            card: Card(run, "Withdrawn", EmailTones.Grey, $"{run.Label} was withdrawn",
                $"**{name}** withdrew this request, so it no longer needs your decision. There is nothing more to do.", "View request",
                "You got this because this request was waiting on you."));
        return await TrySaveAsync(run, state, ct) ? new ActionResult(true, RunId: run.Id)
            : ActionResult.Fail("The request changed at the same moment. Refresh to see the latest.");
    }

    /// <summary>
    /// "Email a link" on a finished request (queue #50): the requester or someone who manages the request sends
    /// a link to up to 10 district addresses, who may then open it (read-only). Recorded on the timeline and audited.
    /// The caller checks who may send.
    /// </summary>
    public async Task<ActionResult> ShareLinkAsync(int runId, string email, string name, string? to, string? note,
        IReadOnlyCollection<string>? allowedDomains, CancellationToken ct)
    {
        var run = await _db.Runs.FirstOrDefaultAsync(r => r.Id == runId, ct);
        if (run is null) return ActionResult.Fail("That request no longer exists.");
        if (!RunStatus.IsFinished(run.Status)) return ActionResult.Fail("A link can be emailed once the request is finished.");
        if (run.IsTest) return ActionResult.Fail("A test request cannot be shared: it only ever goes to the person testing.");
        var people = (to ?? "").Split(new[] { ',', ';', ' ', '\n', '\r', '\t' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Trim().ToLowerInvariant()).Distinct().ToList();
        if (people.Count == 0) return ActionResult.Fail("Enter at least one email address.");
        if (people.Count > 10) return ActionResult.Fail("Up to 10 people at a time.");
        if (people.FirstOrDefault(p => !EmailShape.IsMatch(p) || p.Length > 254) is { } bad) return ActionResult.Fail($"“{bad}” is not an email address.");
        if (allowedDomains is { Count: > 0 } domains && people.FirstOrDefault(p => !domains.Any(d => p.EndsWith("@" + d, StringComparison.OrdinalIgnoreCase))) is { } outsider)
            return ActionResult.Fail($"Only district addresses can be chosen ({string.Join(" or ", domains.Select(d => "@" + d))}); “{outsider}” is not one.");
        people.Remove(email);
        if (people.Count == 0) return ActionResult.Fail("You already have this request.");
        note = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        if (note?.Length > 1000) note = note[..1000];

        run.ShareWith(people);
        run.UpdatedAt = DateTime.UtcNow;
        run.Version++;
        var sender = string.IsNullOrWhiteSpace(name) ? email : name;
        _db.RunEvents.Add(new RunEventRow { RunId = run.Id, At = DateTime.UtcNow, Kind = "info",
            Message = $"{sender} emailed a link to {string.Join(", ", people)}." + (note is null ? "" : $" — “{note}”") });
        _db.AuditEntries.Add(new AuditEntry { At = DateTime.UtcNow, ActorEmail = email, ActorName = name, Action = "request.link-emailed",
            Target = $"{run.WorkflowName} #{run.Id}", Detail = $"To {string.Join(", ", people)}." + (note is null ? "" : $" Note: {note}") });
        await NotifyAsync(run, people, $"Shared with you: {run.Label}",
            $"{sender} sent you a link to {run.Label}." + (note is null ? "" : $"\n\n{note}") + "\n\nOpen it to see the details, print it or save it as a PDF.",
            $"/Requests/Detail/{run.Id}", ct,
            card: Card(run, "Shared with you", EmailTones.Brand, $"{sender} sent you {run.Label}",
                $"**{sender}** sent you a link to this request. Open it to see the details, or use **Print** to print it or save it as a PDF.", "View request",
                $"You got this because {sender} chose to send it to you.",
                notes: note is null ? null : new[] { new EmailNote($"{sender} wrote", note) }));
        try
        {
            await _db.SaveChangesAsync(ct);
            return new ActionResult(true, RunId: run.Id);
        }
        catch (DbUpdateConcurrencyException)
        {
            _db.ChangeTracker.Clear();
            return ActionResult.Fail("The request changed at the same moment. Refresh and try again.");
        }
    }

    /// <summary>Adds a message to a request's discussion and tells the other people involved.</summary>
    /// <param name="isPrivate">Queue #71: everyone who can open the request sees it except the requester (whose own messages are always public).</param>
    public async Task<ActionResult> CommentAsync(WorkflowRun run, string email, string name, string? body, CancellationToken ct, bool isPrivate = false)
    {
        body = (body ?? "").Trim();
        if (body.Length == 0) return ActionResult.Fail("Write a message first.");
        if (body.Length > 4000) return ActionResult.Fail("That message is too long (4,000 characters at most).");
        if (string.Equals(email, run.SubmitterEmail, StringComparison.OrdinalIgnoreCase)) isPrivate = false;
        _db.RunComments.Add(new RunComment { RunId = run.Id, AuthorEmail = email, AuthorName = name, Body = body, CreatedAt = DateTime.UtcNow, Private = isPrivate });

        // The requester, whoever is being asked to decide right now, and anyone already in the conversation.
        var pending = await _db.ApprovalTasks.AsNoTracking().Where(t => t.RunId == run.Id && t.Status == ApprovalStatus.Pending).ToListAsync(ct);
        var people = pending.SelectMany(t => t.AssigneeList.Concat(t.StandInPairs.Select(p => p.StandIn)).Concat(t.EscalatedList))
            .Append(run.SubmitterEmail)
            .Concat(await _db.RunComments.AsNoTracking().Where(c => c.RunId == run.Id).Select(c => c.AuthorEmail).Distinct().ToListAsync(ct))
            .Where(p => p.Length > 0 && p != email)
            .Where(p => !isPrivate || !string.Equals(p, run.SubmitterEmail, StringComparison.OrdinalIgnoreCase))
            .Distinct().ToList();
        if (isPrivate)
        {
            // Security review #118 (Dec 14, 2026): a private message is emailed only to people who can still read private
            // messages on the page (not an approver who passed the step on, a stand-in whose time is over, or someone
            // who only wrote earlier). Checked by email; someone who reads it only because of the admin role still sees it on the page.
            var access = new AccessService(_db, _roster);
            var reviewers = new List<string>();
            foreach (var person in people)
                if (await access.IsReviewerAsync(new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
                        new[] { new System.Security.Claims.Claim("preferred_username", person) }, "email")), run, ct))
                    reviewers.Add(person);
            people = reviewers;
        }
        var excerpt = body.Length > 600 ? body[..600] + "…" : body;
        await NotifyAsync(run, people, $"New {(isPrivate ? "private " : "")}message: {run.Label}",
            $"{name} wrote:\n\n{excerpt}", $"/Requests/Detail/{run.Id}", ct,
            card: Card(run, isPrivate ? "Private message" : "New message", EmailTones.Brand, $"New {(isPrivate ? "private " : "")}message on {run.Label}",
                isPrivate ? $"**{name}** wrote a private message on this request (the requester cannot see it)." : $"**{name}** wrote a message on this request.", "Reply in Greenlight",
                "You got this because you are part of this request (you sent it, are asked to act on it, or wrote in it).",
                notes: new[] { new EmailNote($"{name} wrote", excerpt) }));
        await _db.SaveChangesAsync(ct);
        return new ActionResult(true, RunId: run.Id);
    }

    /// <summary>Every file on the request: the form's answers and every task's, as the flat list flow steps use.</summary>
    private static List<object?> AllFiles(WorkflowDefinition def, IDictionary<string, object?> answers)
    {
        var files = CollectFiles(def.Form, answers);
        var taskFields = new FormDefinition { Fields = def.Flow.Nodes.Where(n => n.Type == NodeTypes.Task).SelectMany(n => n.Fields ?? new List<FieldDef>()).ToList() };
        files.AddRange(CollectFiles(taskFields, answers));
        return files;
    }

    /// <summary>Every uploaded file among the form's answers, as the flat list flow steps use.</summary>
    private static List<object?> CollectFiles(FormDefinition form, IDictionary<string, object?> values)
    {
        var files = new List<object?>();
        foreach (var field in form.Fields.Where(f => f.Type == FieldTypes.Attachments))
        {
            if (!values.TryGetValue(field.Key, out var raw) || raw is not List<object?> list) continue;
            foreach (var file in list.OfType<Dictionary<string, object?>>())
            {
                var copy = Values.NewDict();
                foreach (var kv in file) copy[kv.Key] = kv.Value;
                copy["field"] = field.Key;
                files.Add(copy);
            }
        }
        return files;
    }
}
