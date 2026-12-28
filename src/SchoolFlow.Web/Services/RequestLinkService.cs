using Microsoft.EntityFrameworkCore;
using SchoolFlow.Core;
using SchoolFlow.Core.Expressions;
using SchoolFlow.Core.Forms;
using SchoolFlow.Core.Workflows;
using SchoolFlow.Web.Data;

namespace SchoolFlow.Web.Services;

/// <summary>
/// Queue #107 (owner, Dec 8, 2026): "Earlier request" fields. The list a person picks from, the check that a picked
/// request is one they may link (always on the server), the answers picking one fills in, and the links between
/// requests ("Linked requests" on the earlier one).
/// </summary>
public sealed class RequestLinkService
{
    /// <summary>The newest requests offered on one field.</summary>
    public const int MaxChoices = 50;

    private readonly AppDbContext _db;
    private readonly DefinitionStore _defs;
    private readonly AccessService _access;

    public RequestLinkService(AppDbContext db, DefinitionStore defs, AccessService access)
    {
        _db = db;
        _defs = defs;
        _access = access;
    }

    /// <summary>Whether a request's status is one the field offers: any (but cancelled or not approved), still in progress, or completed.</summary>
    public static bool StatusFits(string? wanted, string status) => (wanted ?? "") switch
    {
        LinkSettings.Open => !RunStatus.IsFinished(status),
        LinkSettings.Done => status == RunStatus.Completed,
        _ => status is not (RunStatus.Cancelled or RunStatus.Rejected),
    };

    private async Task<List<int>> WorkflowIdsAsync(LinkSettings link, CancellationToken ct)
    {
        var names = link.Names().Select(n => n.ToLowerInvariant()).ToList();
        if (names.Count == 0) return new List<int>();
        return await _db.Workflows.AsNoTracking().Where(w => names.Contains(w.Name.ToLower())).Select(w => w.Id).ToListAsync(ct);
    }

    /// <summary>
    /// The requests this person may pick on a field with these settings, newest first: of the chosen workflows, in a
    /// fitting status, and one they sent or are on (<see cref="AccessService.IsOnRunAsync"/>). Test requests only when
    /// the form itself is being tested.
    /// </summary>
    public async Task<List<WorkflowRun>> ChoicesAsync(LinkSettings link, string email, bool test, int? exceptRunId, CancellationToken ct)
    {
        if (email.Length == 0) return new List<WorkflowRun>();
        var workflowIds = await WorkflowIdsAsync(link, ct);
        if (workflowIds.Count == 0) return new List<WorkflowRun>();
        var needle = ";" + email + ";";
        var query = _db.Runs.AsNoTracking().Where(r => workflowIds.Contains(r.WorkflowId) && r.Status != RunStatus.Cancelled
            && (r.SubmitterEmail == email || r.SharedWith.Contains(needle)
                || _db.ApprovalTasks.Any(t => t.RunId == r.Id && (t.Assignees.Contains(needle) || t.Extra.Contains(needle)))));
        if (!test) query = query.Where(r => !r.IsTest);
        if (exceptRunId is int except) query = query.Where(r => r.Id != except);
        // PR #29 review: the status filter runs in the database, before the newest are taken, so a long list of
        // finished requests cannot push the fitting ones out (StatusFits below says the same, as a second check).
        query = (link.Status ?? "") switch
        {
            LinkSettings.Open => query.Where(r => r.Status != RunStatus.Completed && r.Status != RunStatus.Rejected),
            LinkSettings.Done => query.Where(r => r.Status == RunStatus.Completed),
            _ => query.Where(r => r.Status != RunStatus.Rejected),
        };
        var found = await query.OrderByDescending(r => r.Id).Take(MaxChoices * 2).Select(WorkflowRun.ListColumns).ToListAsync(ct);
        var choices = new List<WorkflowRun>();
        foreach (var run in found.Where(r => StatusFits(link.Status, r.Status)))
        {
            if (choices.Count >= MaxChoices) break;
            if (await _access.IsOnRunAsync(email, run, ct)) choices.Add(run);
        }
        return choices;
    }

    /// <summary>How a request reads in the list: "#12 · NYC trip · Nov 2, 2026".</summary>
    public static string ChoiceLabel(WorkflowRun run, bool withWorkflow) =>
        string.Join(" · ", new[] { "#" + run.Id, run.Title.Length > 0 ? run.Title : withWorkflow ? "" : run.WorkflowName,
            withWorkflow ? run.WorkflowName : "", Ui.Local(run.CreatedAt).ToString("MMM d, yyyy") }.Where(p => p.Length > 0));

    /// <summary>
    /// The one request a field may take, if the person may pick it there (null otherwise): the same checks as the list.
    /// </summary>
    public async Task<(WorkflowRun Run, WorkflowDefinition Def)?> PickableAsync(FieldDef field, int id, string email, bool test, int? exceptRunId, CancellationToken ct)
    {
        if (field.Type != FieldTypes.Request || field.Link is null || email.Length == 0 || id == exceptRunId) return null;
        var run = await _db.Runs.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct);
        if (run is null || (run.IsTest && !test) || !StatusFits(field.Link.Status, run.Status)) return null;
        if (!(await WorkflowIdsAsync(field.Link, ct)).Contains(run.WorkflowId)) return null;
        if (!await _access.IsOnRunAsync(email, run, ct)) return null;
        await _defs.FillAsync(_db, run, ct);
        return (run, Json.ParseDefinition(run.DefinitionJson));
    }

    public static LinkedRequest Linked(WorkflowRun run, WorkflowDefinition def) =>
        new(run.Id, run.Title, run.WorkflowName, run.CreatedAt, RequestLinks.Snapshot(def.Form, Json.ToValues(run.ContextJson)));

    /// <summary>
    /// What the form evaluator may accept for the "Earlier request" fields (null when the form has none). An answer that
    /// still names the request already on this request (sent back and sent again, <paramref name="kept"/>) keeps the
    /// answers as they were picked, even if that request has since moved on.
    /// </summary>
    public async Task<LinkDirectory?> DirectoryAsync(FormDefinition form, IDictionary<string, object?> input, string email, bool test,
        CancellationToken ct, IDictionary<string, object?>? kept = null, int? exceptRunId = null)
    {
        var fields = form.Fields.Where(f => f.Type == FieldTypes.Request && !string.IsNullOrWhiteSpace(f.Key)).ToList();
        if (fields.Count == 0) return null;
        var known = new Dictionary<string, LinkedRequest>(StringComparer.OrdinalIgnoreCase);
        foreach (var field in fields)
        {
            var id = RequestLinks.IdOf(input.FirstOrDefault(kv => string.Equals(kv.Key, field.Key, StringComparison.OrdinalIgnoreCase)).Value);
            if (id is null) continue;
            if (kept?.FirstOrDefault(kv => string.Equals(kv.Key, field.Key, StringComparison.OrdinalIgnoreCase)).Value is Dictionary<string, object?> before
                && RequestLinks.IdOf(before) == id)
            {
                known[field.Key] = new LinkedRequest(id.Value, Values.ToText(before.GetValueOrDefault(RequestLinks.TitleKey)),
                    Values.ToText(before.GetValueOrDefault(RequestLinks.WorkflowKey)),
                    Values.TryToDate(before.GetValueOrDefault(RequestLinks.DateKey), out var sent) ? sent : DateTime.MinValue, RequestLinks.AnswersIn(before));
                continue;
            }
            if (await PickableAsync(field, id.Value, email, test, exceptRunId, ct) is { } found) known[field.Key] = Linked(found.Run, found.Def);
        }
        return new LinkDirectory(known);
    }

    /// <summary>The request numbers a request's answers link to, packed ";12;40;" for <see cref="WorkflowRun.LinksTo"/>.</summary>
    public static string LinksIn(FormDefinition form, IDictionary<string, object?> values)
    {
        var ids = form.Fields.Where(f => f.Type == FieldTypes.Request && !string.IsNullOrWhiteSpace(f.Key))
            .Select(f => RequestLinks.IdOf(values.TryGetValue(f.Key, out var v) ? v : null)).OfType<int>().Distinct().ToList();
        return ids.Count == 0 ? "" : ";" + string.Join(";", ids) + ";";
    }

    /// <summary>A linked request as one viewer sees it: its number always; its form, title and a link only if they may open it.</summary>
    public sealed record Shown(int Id, bool CanOpen, string WorkflowName, string Title, string Status, string StatusCss, string Url = "")
    {
        public string Text => CanOpen ? string.Join(" · ", new[] { $"{WorkflowName} #{Id}", Title }.Where(p => p.Length > 0)) : $"Request #{Id}";
    }

    /// <summary>The requests these numbers name, as this viewer may see them (unknown numbers are left out).</summary>
    public async Task<Dictionary<int, Shown>> ShowAsync(System.Security.Claims.ClaimsPrincipal viewer, IEnumerable<int> ids, CancellationToken ct)
    {
        var wanted = ids.Distinct().Take(200).ToList();
        var shown = new Dictionary<int, Shown>();
        if (wanted.Count == 0) return shown;
        foreach (var run in await _db.Runs.AsNoTracking().Where(r => wanted.Contains(r.Id)).Select(WorkflowRun.ListColumns).ToListAsync(ct))
        {
            var open = await _access.CanViewRunAsync(viewer, run, ct);
            var (status, css) = open ? Ui.Status(run) : ("", "");
            shown[run.Id] = new Shown(run.Id, open, run.WorkflowName, open ? run.Title : "", status, css, open ? run.Url : "");
        }
        return shown;
    }

    /// <summary>"Linked requests": the requests whose answers link to this one, as this viewer may see them (newest last).</summary>
    public async Task<List<Shown>> LinkedFromAsync(System.Security.Claims.ClaimsPrincipal viewer, WorkflowRun run, CancellationToken ct)
    {
        var needle = ";" + run.Id + ";";
        var ids = await _db.Runs.AsNoTracking().Where(r => r.LinksTo != "" && r.LinksTo.Contains(needle) && r.Status != RunStatus.Cancelled && (!r.IsTest || run.IsTest))
            .OrderBy(r => r.Id).Select(r => r.Id).Take(100).ToListAsync(ct);
        var shown = await ShowAsync(viewer, ids, ct);
        return ids.Where(shown.ContainsKey).Select(i => shown[i]).ToList();
    }
}
