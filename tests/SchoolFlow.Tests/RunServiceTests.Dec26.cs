using Microsoft.Extensions.Caching.Memory;
using SchoolFlow.Core.Workflows;
using SchoolFlow.Web.Data;
using SchoolFlow.Web.Services;

namespace SchoolFlow.Tests;

/// <summary>Faster pages (Dec 26, 2026): Reports counts in the database and must still show the same figures.</summary>
public sealed partial class RunServiceTests
{
    [Fact]
    public async Task Reports_counts_averages_and_the_longest_waiting()
    {
        await using var db = Db();
        var now = DateTime.UtcNow;
        WorkflowRun Run(int workflow, string status, long? department, double startedDaysAgo, double tookDays, bool test = false) => new()
        {
            WorkflowId = workflow, WorkflowName = "Form " + workflow, Status = status, DepartmentId = department, DepartmentName = department is null ? "" : "Dept " + department,
            CreatedAt = now.AddDays(-startedDaysAgo), UpdatedAt = now.AddDays(-startedDaysAgo + tookDays), IsTest = test, SubmitterEmail = "t@school.org",
        };
        // A whole week is always five school days, whichever day the test runs on.
        var newer = Run(901, RunStatus.WaitingApproval, 7, 8, 0);
        var older = Run(902, RunStatus.WaitingTask, 8, 15, 0);
        db.Runs.AddRange(Run(901, RunStatus.Completed, 7, 40, 7), Run(901, RunStatus.Completed, 7, 40, 21), Run(901, RunStatus.Rejected, null, 40, 1),
            Run(902, RunStatus.Completed, 8, 40, 14), Run(902, RunStatus.Failed, 8, 5, 0), newer, older,
            Run(901, RunStatus.Completed, 7, 200, 7), Run(901, RunStatus.Completed, 7, 10, 1, test: true));   // too old; a test
        await db.SaveChangesAsync();
        db.ApprovalTasks.AddRange(
            new ApprovalTask { RunId = newer.Id, Title = "Newer", Assignees = ";a@school.org;b@school.org;", ApprovedBy = ";a@school.org;", CreatedAt = now.AddDays(-7) },
            new ApprovalTask { RunId = older.Id, Title = "Older", Assignees = ";c@school.org;", CreatedAt = now.AddDays(-14) });
        await db.SaveChangesAsync();

        var page = Signed(new SchoolFlow.Web.Pages.Reports.IndexModel(db, new AccessService(db),
            new SchoolCalendar(db, new MemoryCache(new MemoryCacheOptions()))) { Period = "90" }, "admin@school.org");
        await page.OnGetAsync();

        Assert.Equal((7, 2, 3, 1, 1), (page.Total, page.Open, page.Completed, page.NotApproved, page.Failed));
        Assert.Equal(10, page.AverageDays);   // 5, 15 and 10 school days
        Assert.Equal(new[] { (901, 4, 1, 2, 1, (double?)10), (902, 3, 1, 1, 0, 10) },
            page.ByWorkflow.Select(r => (r.Id, r.Count, r.Open, r.Completed, r.NotApproved, r.AverageDays)));
        Assert.Equal(new[] { (7, "Dept 7", 3), (8, "Dept 8", 3) }, page.ByDepartment.OrderBy(r => r.Id).Select(r => (r.Id, r.Name, r.Count)));
        Assert.Equal(new[] { ("Older", "Form 902", "c@school.org", 10), ("Newer", "Form 901", "b@school.org", 5) },
            page.Waiting.Select(w => (w.Step, w.Workflow, w.WaitingOn, w.Days)));
    }
}
