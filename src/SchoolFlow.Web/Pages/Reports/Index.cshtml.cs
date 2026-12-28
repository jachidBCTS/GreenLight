using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using SchoolFlow.Core.Workflows;
using SchoolFlow.Web.Data;
using SchoolFlow.Web.Services;

namespace SchoolFlow.Web.Pages.Reports;

/// <summary>Counts and turnaround for the requests a person is entitled to see beyond their own: workflows they own, their department, or everything for admins.</summary>
public class IndexModel : PageModel
{
    private readonly AppDbContext _db;
    private readonly AccessService _access;
    private readonly SchoolCalendar _calendar;

    public IndexModel(AppDbContext db, AccessService access, SchoolCalendar calendar)
    {
        _db = db;
        _access = access;
        _calendar = calendar;
    }

    public sealed record Row(int Id, string Name, int Count, int Open, int Completed, int NotApproved, double? AverageDays);
    public sealed record WaitingRow(int RunId, string Url, string Workflow, string Step, string WaitingOn, int Days);

    [BindProperty(SupportsGet = true)] public string? Scope { get; set; }
    /// <summary>"30", "90", "365" (days back), or queue #92's "sy"/"lsy" (this/last school year, July–June).</summary>
    [BindProperty(SupportsGet = true)] public string? Period { get; set; }
    /// <summary>"in the last 90 days" / "in the 2026–27 school year", for the heading.</summary>
    public string PeriodLabel { get; private set; } = "";
    public bool CanSeeManaged { get; private set; }
    public bool CanSeeDepartment { get; private set; }
    public string ScopeLabel { get; private set; } = "";
    public int Total { get; private set; }
    public int Open { get; private set; }
    public int Completed { get; private set; }
    public int NotApproved { get; private set; }
    public int Failed { get; private set; }
    public double? AverageDays { get; private set; }
    public List<Row> ByWorkflow { get; private set; } = new();
    public List<Row> ByDepartment { get; private set; } = new();
    public List<WaitingRow> Waiting { get; private set; } = new();
    /// <summary>Queue #160: how long each step of each form takes, in school days, and by who decided it.</summary>
    public sealed record StepRow(string Step, int Count, double Average, int Longest, List<(string Who, int Count, double Average)> People);
    public List<(string Workflow, List<StepRow> Steps)> StepTimes { get; private set; } = new();
    public int MaxWorkflow => Math.Max(1, ByWorkflow.Select(r => r.Count).DefaultIfEmpty(1).Max());
    public int MaxDepartment => Math.Max(1, ByDepartment.Select(r => r.Count).DefaultIfEmpty(1).Max());

    public async Task<IActionResult> OnGetAsync()
    {
        var scopes = await _access.RunScopesAsync(User);
        CanSeeManaged = scopes.CanSeeManaged;
        CanSeeDepartment = scopes.CanSeeDepartment;
        // Reports are about other people's requests, so they need one of the wider views.
        if (!CanSeeManaged && !CanSeeDepartment) return Redirect("/Account/Denied");
        if (Scope is not ("managed" or "department") || (Scope == "managed" && !CanSeeManaged) || (Scope == "department" && !CanSeeDepartment))
            Scope = CanSeeManaged ? "managed" : "department";
        if (Period is not ("30" or "90" or "365" or "sy" or "lsy")) Period = "90";
        ScopeLabel = Scope == "department" ? "The departments you give final approval for" : User.IsAdmin() ? "Every request from across the district" : "The workflows you own";

        DateTime since, until = DateTime.MaxValue;
        if (SchoolYear.Range(Period, DateTime.Now) is var (fromUtc, toUtc, label))
        {
            (since, until) = (fromUtc, toUtc);
            PeriodLabel = $"in the {label} school year";
        }
        else
        {
            since = DateTime.UtcNow.AddDays(-int.Parse(Period));
            PeriodLabel = $"in the last {Period} days";
        }
        var query = _db.Runs.AsNoTracking().Where(r => r.CreatedAt >= since && r.CreatedAt < until && !r.IsTest);
        query = scopes.Filter(query, Scope);
        // Counted by the database; only the dates of completed requests are read one by one (school days need the calendar).
        var counts = await query.GroupBy(r => new { r.WorkflowId, r.WorkflowName, r.DepartmentId, r.DepartmentName, r.Status })
            .Select(g => new { g.Key.WorkflowId, g.Key.WorkflowName, g.Key.DepartmentId, g.Key.DepartmentName, g.Key.Status, Count = g.Count() }).ToListAsync();
        var finished = await query.Where(r => r.Status == RunStatus.Completed).Select(r => new { r.WorkflowId, r.CreatedAt, r.UpdatedAt }).ToListAsync();

        var closed = await _calendar.ClosedDaysAsync();
        static bool IsOpen(string s) => s is RunStatus.Running or RunStatus.WaitingApproval or RunStatus.WaitingTask or RunStatus.WaitingTicket or RunStatus.ChangesRequested;
        var took = finished.ToLookup(r => r.WorkflowId, r => SchoolCalendar.SchoolDaysBetween(Ui.Local(r.CreatedAt), Ui.Local(r.UpdatedAt), closed));

        Total = counts.Sum(r => r.Count);
        Open = counts.Where(r => IsOpen(r.Status)).Sum(r => r.Count);
        Completed = counts.Where(r => r.Status == RunStatus.Completed).Sum(r => r.Count);
        NotApproved = counts.Where(r => r.Status == RunStatus.Rejected).Sum(r => r.Count);
        Failed = counts.Where(r => r.Status == RunStatus.Failed).Sum(r => r.Count);
        AverageDays = took.SelectMany(d => d).Average(d => (double?)d);

        ByWorkflow = counts.GroupBy(r => r.WorkflowId).Select(g => new Row(g.Key, g.First().WorkflowName, g.Sum(r => r.Count), g.Where(r => IsOpen(r.Status)).Sum(r => r.Count),
            g.Where(r => r.Status == RunStatus.Completed).Sum(r => r.Count), g.Where(r => r.Status == RunStatus.Rejected).Sum(r => r.Count),
            took[g.Key].Average(d => (double?)d))).OrderByDescending(r => r.Count).ToList();
        ByDepartment = counts.Where(r => r.DepartmentId != null).GroupBy(r => r.DepartmentId!.Value).Select(g => new Row((int)g.Key, g.First().DepartmentName, g.Sum(r => r.Count),
            g.Where(r => IsOpen(r.Status)).Sum(r => r.Count), g.Where(r => r.Status == RunStatus.Completed).Sum(r => r.Count), g.Where(r => r.Status == RunStatus.Rejected).Sum(r => r.Count), null)).OrderByDescending(r => r.Count).ToList();

        var done = await (from t in _db.ApprovalTasks.AsNoTracking()
                          join r in query on t.RunId equals r.Id
                          where t.DecidedAt != null && (t.Status == ApprovalStatus.Approved || t.Status == ApprovalStatus.Rejected
                              || t.Status == ApprovalStatus.Returned || t.Status == ApprovalStatus.Done)
                          select new { r.WorkflowId, r.WorkflowName, t.Title, t.CreatedAt, DecidedAt = t.DecidedAt!.Value, t.DecidedBy }).ToListAsync();
        var nameOf = await Journey.NamesAsync(_db, done.Select(d => d.DecidedBy ?? ""));
        StepTimes = done.Select(d => new { d.WorkflowId, d.WorkflowName, d.Title, Who = d.DecidedBy ?? "", Days = SchoolCalendar.SchoolDaysBetween(Ui.Local(d.CreatedAt), Ui.Local(d.DecidedAt), closed) })
            .GroupBy(d => d.WorkflowId).OrderByDescending(g => g.Count())
            .Select(g => (g.First().WorkflowName, g.GroupBy(d => d.Title).Select(s => new StepRow(s.Key, s.Count(), s.Average(d => d.Days), s.Max(d => d.Days),
                s.Where(d => d.Who.Length > 0).GroupBy(d => d.Who, StringComparer.OrdinalIgnoreCase)
                    .Select(p => (nameOf(p.Key), p.Count(), p.Average(d => d.Days))).OrderByDescending(p => p.Item3).ToList()))
                .OrderByDescending(s => s.Average).ThenByDescending(s => s.Count).ToList())).ToList();

        // The oldest are the ones that have waited the most school days.
        var tasks = await (from t in _db.ApprovalTasks.AsNoTracking()
                           join r in query on t.RunId equals r.Id
                           where t.Status == ApprovalStatus.Pending && (r.Status == RunStatus.WaitingApproval || r.Status == RunStatus.WaitingTask)
                           orderby t.CreatedAt, t.Id
                           // Only columns the Status index carries, so no row has to be looked up in the table.
                           select new { Task = new ApprovalTask { RunId = t.RunId, Title = t.Title, Assignees = t.Assignees, ApprovedBy = t.ApprovedBy, CreatedAt = t.CreatedAt }, r.WorkflowName, r.PublicId }).Take(15).ToListAsync();
        var now = DateTime.Now;
        Waiting = tasks.Select(x => new WaitingRow(x.Task.RunId, WorkflowRun.UrlOf(x.PublicId), x.WorkflowName, x.Task.Title,
            string.Join(", ", x.Task.AssigneeList.Where(a => !x.Task.HasApproved(a))), SchoolCalendar.SchoolDaysBetween(Ui.Local(x.Task.CreatedAt), now, closed))).ToList();
        return Page();
    }
}
