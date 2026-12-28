using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using SchoolFlow.Core.Workflows;
using SchoolFlow.Web.Data;
using SchoolFlow.Web.Services;

namespace SchoolFlow.Web.Pages.Requests;

public class IndexModel : PageModel
{
    private const int PageSize = 25;
    private readonly AppDbContext _db;
    private readonly AccessService _access;
    private readonly SchoolCalendar _calendar;

    public IndexModel(AppDbContext db, AccessService access, SchoolCalendar calendar)
    {
        _calendar = calendar;
        _db = db;
        _access = access;
    }

    /// <summary>"mine" (default), "managed" (workflows I own; everything for admins), "department" (departments I give final approval for) or "buildings" (queue #105: sent from the buildings I watch).</summary>
    [BindProperty(SupportsGet = true)] public string? Scope { get; set; }
    /// <summary>Older links used ?all=true for what is now the "managed" scope.</summary>
    [BindProperty(SupportsGet = true)] public bool All { get; set; }
    [BindProperty(SupportsGet = true)] public string? Status { get; set; }
    [BindProperty(SupportsGet = true)] public int? Department { get; set; }
    [BindProperty(SupportsGet = true)] public int? Workflow { get; set; }
    /// <summary>Queue #105: on "My buildings", only requests sent from this one.</summary>
    [BindProperty(SupportsGet = true)] public string? Building { get; set; }
    /// <summary>The buildings this person watches (queue #105).</summary>
    public List<string> MyBuildings { get; private set; } = new();
    public bool CanSeeBuildings => MyBuildings.Count > 0;
    /// <summary>
    /// Queue #33 (owner, Nov 30, 2026): how far back the list goes — "30" (the default), "90", "365" or "all".
    /// Counts the last activity, and anything still in progress always shows, however old.
    /// </summary>
    [BindProperty(SupportsGet = true)] public string? Period { get; set; }
    /// <summary>Queue #33: on "Mine", only requests waiting on the person (sent back to them, or a task of theirs on it).</summary>
    [BindProperty(SupportsGet = true, Name = "action")] public bool NeedsAction { get; set; }
    /// <summary>
    /// Queue #91 (feature review, Dec 5, 2026): search by request number ("412" or "#412"), title, form or person.
    /// Only within the requests this scope already shows, and across all time (the period is ignored).
    /// </summary>
    [BindProperty(SupportsGet = true, Name = "q")] public string? Search { get; set; }
    /// <summary>How many of the person's own requests need them, for the filter's label.</summary>
    public int NeedsActionCount { get; private set; }
    /// <summary>Queue #92: "sy"/"lsy" = submitted this/last school year (July–June); the others count the last activity.</summary>
    public static (string Value, string Label)[] Periods
    {
        get
        {
            var start = SchoolYear.StartOf(DateTime.Now);
            return new[] { ("30", "Last 30 days"), ("90", "Last 90 days"), ("365", "Last year"),
                ("sy", $"This school year ({SchoolYear.Label(start)})"), ("lsy", $"Last school year ({SchoolYear.Label(start.AddYears(-1))})"), ("all", "All time") };
        }
    }
    /// <summary>Workflows that have requests in the current view, for the filter.</summary>
    public List<(int Id, string Name)> Workflows { get; private set; } = new();
    [BindProperty(SupportsGet = true, Name = "p")] public int PageNumber { get; set; } = 1;

    public List<Department> Departments { get; private set; } = new();
    public List<WorkflowRun> Runs { get; private set; } = new();
    /// <summary>For requests waiting on someone: the stop they are at, whose desk, and for how long.</summary>
    public Dictionary<int, CurrentStop> Stops { get; private set; } = new();
    public bool HasMore { get; private set; }
    public bool CanSeeManaged { get; private set; }
    public bool CanSeeDepartment { get; private set; }
    public bool ShowsOthers => Scope is "managed" or "department" or "buildings";
    /// <summary>Queue #105: building viewers read and print; no spreadsheet export and no reports.</summary>
    public bool CanExport => Scope != "buildings";

    public string PageUrl(int page) =>
        $"/Requests?p={page}&scope={Scope}&period={Period}{(NeedsAction ? "&action=true" : "")}{(string.IsNullOrEmpty(Status) ? "" : "&status=" + Uri.EscapeDataString(Status))}{(Department is int d ? "&department=" + d : "")}{(Workflow is int w ? "&workflow=" + w : "")}{(string.IsNullOrEmpty(Building) ? "" : "&building=" + Uri.EscapeDataString(Building))}{(string.IsNullOrWhiteSpace(Search) ? "" : "&q=" + Uri.EscapeDataString(Search.Trim()))}";

    public string ExportUrl => PageUrl(1).Replace("/Requests?", "/Requests?handler=Export&");

    public async Task OnGetAsync()
    {
        var query = await FilteredAsync();
        var rows = await query.OrderByDescending(r => r.Id).Skip((PageNumber - 1) * PageSize).Take(PageSize + 1).Select(WorkflowRun.ListColumns).ToListAsync();
        HasMore = rows.Count > PageSize;
        Runs = rows.Take(PageSize).ToList();
        Stops = await Journey.CurrentStopsAsync(_db, _calendar, Runs);
    }

    /// <summary>Downloads what the list is showing (same scope and filters) as a spreadsheet file, one column per form answer.</summary>
    public async Task<IActionResult> OnGetExportAsync([FromServices] AuditService audit, [FromServices] IStudentRoster roster, [FromServices] StudentScopeService scope)
    {
        const int MaxRows = 5000;
        var filtered = await FilteredAsync();
        if (!CanExport) return NotFound();
        var runs = await filtered.Where(r => !r.IsTest).OrderByDescending(r => r.Id).Take(MaxRows).ToListAsync();
        await HttpContext.RequestServices.GetRequiredService<DefinitionStore>().FillAsync(_db, runs);
        // Requests keep only student numbers. Each request's students are looked up now (all at once) and shown
        // only to people who may see them: those asked to act on it, its requester with student access, or
        // people whose student access covers the students' location or district.
        var email = User.Email();
        var filter = await scope.FilterForAsync(email, HttpContext.RequestAborted);
        var contexts = new Dictionary<int, Dictionary<string, object?>>();
        var hidden = new HashSet<int>();
        var answers = new StudentAnswers(roster, _calendar);
        // Each definition is read once (runs on the same version share it); only runs whose form has a
        // Student field have their answers looked at.
        var defs = new Dictionary<int, SchoolFlow.Core.WorkflowDefinition>();
        SchoolFlow.Core.WorkflowDefinition DefOf(WorkflowRun r) =>
            // Audit fix (Dec 7, 2026): a request from before definitions were shared keeps its own copy, so it has its own key.
            defs.TryGetValue(r.DefinitionId ?? -r.Id, out var d) ? d : defs[r.DefinitionId ?? -r.Id] = SchoolFlow.Core.Json.ParseDefinition(r.DefinitionJson);
        var withStudents = runs.Where(r => DefOf(r).Form.Fields.Any(f => f.Type == SchoolFlow.Core.FieldTypes.Student))
            .Select(r => (Run: r, Def: DefOf(r), Context: SchoolFlow.Core.Json.ToValues(r.ContextJson)))
            .Where(x => StudentAnswers.IdsOf(x.Def, x.Context).Any()).ToList();
        if (withStudents.Count > 0)
        {
            var runIds = withStudents.Select(x => x.Run.Id).ToList();
            var standingInFor = await StandIns.ActiveForAsync(_db, email);
            var involved = (await _db.ApprovalTasks.AsNoTracking().Where(t => runIds.Contains(t.RunId)).ToListAsync())
                .Where(t => StudentVisibility.Involves(t, email, standingInFor)).Select(t => t.RunId).ToHashSet();
            IReadOnlyDictionary<string, SchoolFlow.Core.StudentInfo> known;
            try { known = await answers.LookupAsync(withStudents.SelectMany(x => StudentAnswers.IdsOf(x.Def, x.Context)), HttpContext.RequestAborted); }
            catch (Exception ex) when (ex is Microsoft.Data.SqlClient.SqlException or InvalidOperationException)
            {
                // Audit fix (Dec 7, 2026): the roster cannot be reached, so student columns are left out rather than failing.
                known = new Dictionary<string, SchoolFlow.Core.StudentInfo>();
                foreach (var x in withStudents) hidden.Add(x.Run.Id);
            }
            foreach (var (run, def, context) in withStudents.Where(x => !hidden.Contains(x.Run.Id)))
            {
                var ids = StudentAnswers.IdsOf(def, context).ToList();
                if (!StudentVisibility.MaySee(involved.Contains(run.Id), run.SubmitterEmail == email && email.Length > 0, filter, ids, known)) { hidden.Add(run.Id); continue; }
                await answers.RestoreAsync(def, context, known, HttpContext.RequestAborted);
                contexts[run.Id] = context;
            }
        }
        var csv = RequestExport.ToCsv(runs, includeStudents: true, contexts, hidden);
        if (Scope != "mine")
        {
            // Other people's answers are leaving the system: note who took them.
            audit.Record(User, "requests.exported", Scope == "department" ? "Department requests" : "Managed requests",
                $"{runs.Count} request(s){(Workflow is int w ? $", workflow #{w}" : "")}{(Department is int d ? $", department #{d}" : "")}{(string.IsNullOrEmpty(Status) ? "" : $", status {Status}")}.");
            await _db.SaveChangesAsync();
        }
        return File(System.Text.Encoding.UTF8.GetPreamble().Concat(System.Text.Encoding.UTF8.GetBytes(csv)).ToArray(), "text/csv",
            $"schoolflow-requests-{DateTime.Now:yyyy-MM-dd}.csv");
    }

    /// <summary>Queue #91: a number finds that request; words must each appear in the title, form, requester's name or email.</summary>
    public static IQueryable<WorkflowRun> ApplySearch(AppDbContext db, IQueryable<WorkflowRun> query, string search)
    {
        var number = search.TrimStart('#');
        if (int.TryParse(number, out var id) && id > 0) return query.Where(r => r.Id == id);
        // The line breaks keep a word from matching across two columns. On SQL Server: upper case on both sides, compared
        // byte by byte, finds what its own case-insensitive comparison does about five times faster.
        var sqlServer = db.Database.IsSqlServer();
        foreach (var word in search.ToUpperInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(5))
        {
            // LIKE wildcards in what was typed are matched literally.
            var pattern = "%" + word.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_").Replace("[", "\\[") + "%";
            query = sqlServer
                ? query.Where(r => EF.Functions.Like(EF.Functions.Collate(
                    (r.Title + "\n" + r.WorkflowName + "\n" + r.SubmitterName + "\n" + r.SubmitterEmail).ToUpper(), "Latin1_General_100_BIN2"), pattern, "\\"))
                : query.Where(r => EF.Functions.Like(r.Title + "\n" + r.WorkflowName + "\n" + r.SubmitterName + "\n" + r.SubmitterEmail, pattern, "\\"));
        }
        return query;
    }

    /// <summary>The requests this person may see in the chosen scope, with the page's filters applied.</summary>
    private async Task<IQueryable<WorkflowRun>> FilteredAsync()
    {
        var email = User.Email();
        var scopes = await _access.RunScopesAsync(User);
        CanSeeManaged = scopes.CanSeeManaged;
        CanSeeDepartment = scopes.CanSeeDepartment;
        MyBuildings = await Buildings.WatchedByAsync(_db, email);

        if (All && Scope is null) Scope = "managed";
        // A scope the person is not entitled to quietly falls back to their own requests.
        if ((Scope == "managed" && !CanSeeManaged) || (Scope == "department" && !CanSeeDepartment)
            || (Scope == "buildings" && !CanSeeBuildings) || Scope is not ("managed" or "department" or "buildings")) Scope = "mine";
        if (PageNumber < 1) PageNumber = 1;

        var query = _db.Runs.AsNoTracking().AsQueryable();
        query = Scope switch
        {
            // Test requests (queue #28) appear only in their tester's own list.
            "managed" or "department" => scopes.Filter(query.Where(r => !r.IsTest), Scope),
            "buildings" => query.Where(r => !r.IsTest).Where(Buildings.SentFromAny(
                Building is { Length: > 0 } one && MyBuildings.Contains(one, StringComparer.OrdinalIgnoreCase) ? new[] { one } : MyBuildings)),
            // Queue #159: also what they submitted for someone else, while it is open.
            _ => query.Where(r => email != "" && (r.SubmitterEmail == email || (r.SubmittedByEmail == email
                && r.Status != RunStatus.Completed && r.Status != RunStatus.Rejected && r.Status != RunStatus.Cancelled))),
        };
        if (Scope == "buildings") query = await Buildings.VisibleOnlyAsync(_db, query);
        else Building = null;
        if (!string.IsNullOrEmpty(Status)) query = query.Where(r => r.Status == Status);

        // Queue #33: requests waiting on this person — sent back to them for changes, or with a task of theirs
        // still to do (such as "after the trip" costs). Their own requests only.
        var needle = ";" + email + ";";
        IQueryable<WorkflowRun> NeedsMe(IQueryable<WorkflowRun> q) => q.Where(r => r.SubmitterEmail == email && email != "" &&
            (r.Status == RunStatus.ChangesRequested || _db.ApprovalTasks.Any(t => t.RunId == r.Id && t.Status == ApprovalStatus.Pending
                && t.Kind == TaskKinds.Task && (t.Assignees.Contains(needle) || t.Extra.Contains(needle)))));
        if (Scope == "mine")
        {
            NeedsActionCount = await NeedsMe(_db.Runs.AsNoTracking()).CountAsync();
            if (NeedsAction) query = NeedsMe(query);
        }
        else NeedsAction = false;

        // Queue #33: the last 30 days by default. Something still in progress is never hidden.
        if (Period is not ("30" or "90" or "365" or "sy" or "lsy" or "all")) Period = "30";
        Search = Search?.Trim();
        if (Search?.Length > 100) Search = Search[..100];
        var searching = !string.IsNullOrEmpty(Search);
        if (searching) query = ApplySearch(_db, query, Search!);
        if (SchoolYear.Range(Period, DateTime.Now) is var (fromUtc, toUtc, _) && !NeedsAction && !searching)
            query = query.Where(r => r.CreatedAt >= fromUtc && r.CreatedAt < toUtc);
        else if (Period is "30" or "90" or "365" && !NeedsAction && !searching)
        {
            var since = DateTime.UtcNow.AddDays(-int.Parse(Period));
            query = query.Where(r => r.UpdatedAt >= since || r.Status == RunStatus.Running || r.Status == RunStatus.WaitingApproval
                || r.Status == RunStatus.WaitingTask || r.Status == RunStatus.WaitingTicket || r.Status == RunStatus.ChangesRequested);
        }
        Workflows = (await query.Select(r => new { r.WorkflowId, r.WorkflowName }).Distinct().ToListAsync())
            .GroupBy(x => x.WorkflowId).Select(g => (g.Key, g.First().WorkflowName)).OrderBy(x => x.WorkflowName).ToList();
        if (Department is int departmentId) query = query.Where(r => r.DepartmentId == departmentId);
        if (Workflow is int workflowId) query = query.Where(r => r.WorkflowId == workflowId);

        var departments = await _db.Departments.AsNoTracking().OrderBy(d => d.Name).ToListAsync();
        Departments = Scope == "department" ? departments.Where(d => scopes.Departments.Contains(d.Id)).ToList() : departments;

        return query;
    }
}
