using Microsoft.EntityFrameworkCore;
using SchoolFlow.Core;
using SchoolFlow.Core.Expressions;
using SchoolFlow.Core.Forms;
using SchoolFlow.Core.Workflows;
using SchoolFlow.Web.Data;

namespace SchoolFlow.Web.Services;

/// <summary>
/// Queue #97: the person at an approval or task step corrects some of the requester's answers (a typo, a wrong
/// date) without sending the request back. Which answers is the step's "Can correct answers" setting
/// (<see cref="AnswerCorrections"/>). The request stays at the step; the change is checked by the server against
/// the whole form, shown as "Edited · was: …", written on the timeline and in the audit log, and the requester
/// is emailed.
/// </summary>
public sealed partial class RunService
{
    /// <summary>A step that may correct answers, opened for this person.</summary>
    public sealed record Correction(ApprovalTask Task, WorkflowRun Run, WorkflowDefinition Definition, NodeDef Node, List<FieldDef> Fields, bool OnBehalf);

    /// <summary>The waiting step, if this person may act on it now and it lets them correct answers.</summary>
    public async Task<Correction?> OpenCorrectionAsync(int taskId, string email, bool isAdmin, CancellationToken ct)
    {
        if (email.Length == 0) return null;
        var task = await _db.ApprovalTasks.FirstOrDefaultAsync(t => t.Id == taskId, ct);
        if (task is null || task.Status != ApprovalStatus.Pending) return null;
        await StandIns.PruneAsync(_db, task, ct);
        var mine = task.CanBeDecidedBy(email);
        if (mine ? task.IsDoneFor(email) : !isAdmin) return null;
        var run = await _db.Runs.FirstOrDefaultAsync(r => r.Id == task.RunId, ct);
        await _defs.FillAsync(_db, run, ct);
        if (run is null || run.CurrentNodeId != task.NodeId || run.Status is not (RunStatus.WaitingApproval or RunStatus.WaitingTask)) return null;
        if (run.IsTest && run.SubmitterEmail != email) return null;
        // As with deciding: no admin override on a request you sent yourself.
        if (!run.IsTest && !mine && string.Equals(email, run.SubmitterEmail, StringComparison.OrdinalIgnoreCase)) return null;
        var def = Json.ParseDefinition(run.DefinitionJson);
        var node = def.Flow.Nodes.FirstOrDefault(n => n.Id == task.NodeId);
        if (node is null) return null;
        var fields = AnswerCorrections.Fields(def, node);
        return fields.Count == 0 ? null : new Correction(task, run, def, node, fields, !mine);
    }

    /// <summary>
    /// Checks the whole form with the corrected answers: only the step's fields take what was sent, every other
    /// answer stays as it is on the request. Returns the check and the request's current state.
    /// </summary>
    private async Task<(FormResult Form, RunState State)> EvaluateCorrectionAsync(Correction open, IDictionary<string, object?> input, string email, CancellationToken ct)
    {
        var run = open.Run;
        var state = await LoadAsync(run, ct);
        var editable = open.Fields.Select(f => f.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var form = AnswerCorrections.LockOthers(Json.ParseDefinition(run.DefinitionJson), editable);
        var full = Values.NewDict();
        var locked = Values.NewDict();
        foreach (var field in form.Fields.Where(f => !string.IsNullOrWhiteSpace(f.Key) && !FieldTypes.IsLayout(f.Type)))
        {
            var now = state.Context.TryGetValue(field.Key, out var v) ? v : null;
            locked[field.Key] = now;
            full[field.Key] = editable.Contains(field.Key) && input.TryGetValue(field.Key, out var sent) ? sent : now;
        }
        var ambient = Values.NewDict();
        ambient["submitter"] = SubmitterRecord(run.SubmitterEmail, run.SubmitterName);
        ambient["rates"] = await _calendar.RatesAsync(ct);
        var files = (await _db.Attachments.AsNoTracking().Where(a => a.RunId == run.Id).Select(a => new { a.PublicId, a.FileName, a.Size }).ToListAsync(ct))
            .ToDictionary(a => a.PublicId, a => new AttachmentInfo(a.PublicId, a.FileName, a.Size));
        var result = FormEvaluator.Evaluate(form, full, ambient, departments: await ActiveDepartmentsAsync(ct), locations: await ActiveLocationsAsync(ct),
            attachments: files, closedDays: await _calendar.ClosedDaysAsync(ct), allowedDomains: _domains,
            perDiem: _perDiem is null ? null : await _perDiem.DirectoryForAsync(form, full, ct),
            staff: await StaffForAsync(form.Fields, full, ct, email, run.SubmitterEmail), places: await _calendar.PlacesAsync(ct),
            locked: locked);
        DistrictAddresses.Check(open.Definition, result, _domains);
        return (result, state);
    }

    /// <summary>
    /// What goes back to the browser: only the fields being corrected (nothing else on the request, so nothing
    /// worked out from a student). A problem with another answer is reported as a message.
    /// </summary>
    private static (FormResult Shown, List<string> OtherProblems) ForBrowser(Correction open, FormResult result)
    {
        var editable = open.Fields.Select(f => f.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var shown = new FormResult();
        foreach (var (key, value) in result.Values.Where(kv => editable.Contains(kv.Key))) shown.Values[key] = value;
        foreach (var (key, state) in result.Fields.Where(kv => editable.Contains(kv.Key))) shown.Fields[key] = state;
        var labels = open.Definition.Form.Fields.Where(f => !string.IsNullOrWhiteSpace(f.Key))
            .GroupBy(f => f.Key, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Label, StringComparer.OrdinalIgnoreCase);
        var others = result.Fields.Where(kv => !editable.Contains(kv.Key) && kv.Value.Errors.Count > 0)
            .Select(kv => $"{(labels.TryGetValue(kv.Key, out var l) && !string.IsNullOrWhiteSpace(l) ? l : kv.Key)}: {string.Join(" ", kv.Value.Errors)}").ToList();
        return (shown, others);
    }

    /// <summary>Live checking while the correction is typed.</summary>
    public async Task<FormResult?> EvaluateCorrectionAsync(int taskId, IDictionary<string, object?> input, string email, bool isAdmin, CancellationToken ct)
    {
        if (await OpenCorrectionAsync(taskId, email, isAdmin, ct) is not { } open) return null;
        return ForBrowser(open, (await EvaluateCorrectionAsync(open, input, email, ct)).Form).Shown;
    }

    /// <summary>Saves a correction. The request stays at the step; the requester is told what changed.</summary>
    public async Task<(FormResult? Form, ActionResult Result)> CorrectAnswersAsync(int taskId, IDictionary<string, object?> input, string? note,
        string email, string name, bool isAdmin, CancellationToken ct)
    {
        if (await OpenCorrectionAsync(taskId, email, isAdmin, ct) is not { } open)
            return (null, ActionResult.Fail("This request is no longer waiting for you. Refresh to see the latest."));
        var (task, run, def, node, fields, onBehalf) = open;
        var (result, state) = await EvaluateCorrectionAsync(open, input, email, ct);
        var (shown, others) = ForBrowser(open, result);
        if (others.Count > 0)
            return (shown, ActionResult.Fail("Another answer on the request has a problem you cannot fix here: " + string.Join(" ", others.Take(3))
                + " Use “Send back” instead."));
        if (!result.IsValid) return (shown, ActionResult.Fail("Please fix the highlighted fields."));

        var before = new Dictionary<string, object?>(state.Context, StringComparer.OrdinalIgnoreCase);
        var tainted = StudentData.KeysOf(def);
        var (corrected, _) = Changes(fields, before, result.Values, tainted);
        if (corrected.Count == 0) return (shown, ActionResult.Fail("Nothing was changed."));
        // The corrected answers and everything worked out from them; every other answer is left exactly as it was.
        var after = new Dictionary<string, object?>(before, StringComparer.OrdinalIgnoreCase);
        var editable = fields.Select(f => f.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var field in def.Form.Fields.Where(f => !string.IsNullOrWhiteSpace(f.Key)
                     && (editable.Contains(f.Key) || f.Type is FieldTypes.Calculated or FieldTypes.PerDiem)))
            after[field.Key] = result.Values.GetValueOrDefault(field.Key);
        var alreadyApproved = before.GetValueOrDefault("approvals") is List<object?> { Count: > 0 } || task.ApprovedByList.Any();
        var blocks = AnswerCorrections.Blocks(def.Flow, node, def.Form.Fields, before, after, alreadyApproved);
        if (blocks.Count > 0)
            return (shown, ActionResult.Fail($"This cannot be corrected here: {string.Join("; ", blocks)}. Use “Send back” so the requester makes the change and the approvals start again where they need to."));

        note = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        if (note?.Length > 1000) note = note[..1000];
        var (labels, previous) = Changes(def.Form.Fields, before, after, tainted);
        // What the requester is told: each corrected answer, before and after (never a student's details).
        var rows = fields.Where(f => !ResubmitGuard.SameAnswer(f, before.GetValueOrDefault(f.Key), after.GetValueOrDefault(f.Key)))
            .Select(f => new EmailRow(string.IsNullOrWhiteSpace(f.Label) ? f.Key : f.Label.Trim(),
                $"{Short(previous.GetValueOrDefault(f.Key) ?? "")} → {Short(Shown(f, after.GetValueOrDefault(f.Key)))}")).ToList();
        foreach (var (key, value) in after) state.Context[key] = value;
        // Queue #128: an automatic title follows the corrected answers (lists, emails, {{run.title}}, PDF names).
        if (RequestTitle.From(def.Form, state.Context) is string automatic)
        {
            run.Title = WorkflowRun.CleanTitle(automatic);
            if (state.Context.GetValueOrDefault("run") is Dictionary<string, object?> runInfo) runInfo["title"] = run.Title;
        }
        RememberPrevious(state.Context, def.Form.Fields, previous);
        var departmentFields = def.Form.Fields.Where(f => f.Type == FieldTypes.Department && editable.Contains(f.Key)).ToList();
        var department = departmentFields.Select(f => state.Context.GetValueOrDefault(f.Key)).OfType<Dictionary<string, object?>>().FirstOrDefault();
        if (department is not null && Values.TryToNumber(department.GetValueOrDefault("id"), out var departmentId))
        {
            if (!run.IsTest) run.DepartmentId = (long)departmentId;
            run.DepartmentName = Values.ToText(department.GetValueOrDefault("name"));
        }
        else if (departmentFields.Count > 0)
        {
            // An optional department cleared: its final approvers no longer see the request.
            run.DepartmentId = null;
            run.DepartmentName = "";
        }

        var who = string.IsNullOrWhiteSpace(name) ? email : $"{name} ({email})";
        if (task.StandsInFor(email) is { } original) who += $", standing in for {original}";
        else if (task.IsEscalatedTo(email)) who += ", after the step was escalated";
        else if (onBehalf) who += ", an admin acting on behalf of " + string.Join(", ", task.AssigneeList);
        state.NewEvents.Add(new RunEvent(DateTime.Now, task.NodeId, "info",
            $"Answers corrected by {who} at “{StepText(task.Title, task.Position)}”{Adjusted(labels)}{(note is null ? "" : $" — “{note}”")}."));
        _db.AuditEntries.Add(new AuditEntry
        {
            At = DateTime.UtcNow, ActorEmail = email, ActorName = name, Action = "answers.corrected",
            Target = $"{run.WorkflowName} #{run.Id}",
            Detail = $"At “{task.Title}”: {string.Join(", ", labels)}." + (onBehalf ? $" On behalf of {string.Join(", ", task.AssigneeList)}." : "") + (note is null ? "" : $" Note: {note}"),
        });
        if (run.SubmitterEmail.Length > 0 && !string.Equals(run.SubmitterEmail, email, StringComparison.OrdinalIgnoreCase))
        {
            var sender = string.IsNullOrWhiteSpace(name) ? email : name;
            await NotifyAsync(run, new[] { run.SubmitterEmail }, $"Answers corrected: {run.Label}",
                $"{sender} corrected {string.Join(", ", labels)} on your request at “{task.Title}”." + (note is null ? "" : $"\n\nNote: {note}")
                + "\n\nNothing for you to do; open the request if something looks wrong.",
                $"/Requests/Detail/{run.Id}", ct, card: Card(run, "Answers corrected", EmailTones.Blue, $"{sender} corrected your request",
                    $"**{sender}** corrected {(rows.Count == 1 ? "an answer" : "some answers")} on your request at “{task.Title}”. There is nothing for you to do; open it if something looks wrong.",
                    "View request", WhySubmitter, rows, new[] { new EmailNote($"Note from {sender}", note ?? "") }));
        }
        // Saved with the change (notifications are written in the same save).
        if (!await TrySaveAsync(run, state, ct)) return (shown, ActionResult.Fail(Raced));
        return (shown, new ActionResult(true, RunId: run.Id));

        static string Shown(FieldDef f, object? value) =>
            f.Type == FieldTypes.Table && value is List<object?> list ? $"{list.Count} row{(list.Count == 1 ? "" : "s")}" : Ui.Display(value, f.Type, f.Format, f.Decimals);
        static string Short(string text) => text.Length == 0 ? "(blank)" : text.Length > 200 ? text[..200] + "…" : text;
    }
}
