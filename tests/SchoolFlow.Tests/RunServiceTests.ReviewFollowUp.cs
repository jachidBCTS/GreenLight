using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using SchoolFlow.Core;
using SchoolFlow.Core.Workflows;
using SchoolFlow.Web.Data;
using SchoolFlow.Web.Services;

namespace SchoolFlow.Tests;

/// <summary>Follow-ups from the review of PRs #23–#26 (Dec 7, 2026).</summary>
public sealed partial class RunServiceTests
{
    private sealed class ListedStaff : IStaffDirectory
    {
        private static readonly string[] People = { "boss@school.org", "helper@school.org", "other.helper@school.org", "keeper@school.org", "t@school.org" };
        public bool IsConfigured => true;
        public Task<IReadOnlyList<StaffMember>> FindByEmailAsync(string email, CancellationToken ct) => Task.FromResult<IReadOnlyList<StaffMember>>(
            People.Contains(email) ? new[] { new StaffMember("1", "Made", "Up", "Teacher", "", "", "", email) } : Array.Empty<StaffMember>());
        public Task<IReadOnlyList<StaffMember>> SearchAsync(IReadOnlyList<string> words, int max, CancellationToken ct) => Task.FromResult<IReadOnlyList<StaffMember>>(Array.Empty<StaffMember>());
        public Task<string> TestAsync(CancellationToken ct) => Task.FromResult("ok");
    }

    private static StaffLookup ListedStaffLookup() =>
        new(new ListedStaff(), new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions()), NullLogger<StaffLookup>.Instance);

    /// <summary>Puts an ended stand-in (deputy) and a current one (acting) on the request's waiting step.</summary>
    private async Task<int> RunWithEndedStandInAsync()
    {
        var runId = await SubmitPurchaseAsync(600);
        await using var db = Db();
        db.Delegations.Add(new Delegation { FromEmail = "boss@school.org", ToEmail = "deputy@school.org", StartsOn = DateTime.Today.AddDays(-5), EndsOn = DateTime.Today.AddDays(-1), CreatedAt = DateTime.UtcNow });
        db.Delegations.Add(new Delegation { FromEmail = "boss@school.org", ToEmail = "acting@school.org", StartsOn = DateTime.Today, EndsOn = DateTime.Today.AddDays(2), CreatedAt = DateTime.UtcNow });
        var task = await db.ApprovalTasks.SingleAsync(t => t.RunId == runId && t.Status == ApprovalStatus.Pending);
        task.StandIns = ";deputy@school.org=boss@school.org;acting@school.org=boss@school.org;";
        task.RebuildExtra();
        await db.SaveChangesAsync();
        return runId;
    }

    private static T WithUser<T>(T page, string email, string role = Roles.Staff) where T : PageModel
    {
        page.PageContext = new PageContext { HttpContext = new DefaultHttpContext { User = Person7(email, role) } };
        return page;
    }

    [Fact]
    public async Task Review1_AnEndedStandIn_DoesNotSeeTheStep_OnApprovalsOrHome()
    {
        var runId = await RunWithEndedStandInAsync();
        await using var db = Db();
        var calendar = new SchoolCalendar(db, new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions()));
        var tasks = await db.ApprovalTasks.AsNoTracking().Where(t => t.RunId == runId).ToListAsync();
        Assert.Single(await StandIns.EndedOnlyAsync(db, tasks, "deputy@school.org"));
        Assert.Empty(await StandIns.EndedOnlyAsync(db, tasks, "acting@school.org"));
        Assert.Empty(await StandIns.EndedOnlyAsync(db, tasks, "boss@school.org"));
        Assert.Empty(await StandIns.WithoutEndedAsync(db, tasks.Where(t => t.Status == ApprovalStatus.Pending).ToList(), "deputy@school.org"));
        Assert.Single(await StandIns.WithoutEndedAsync(db, tasks.Where(t => t.Status == ApprovalStatus.Pending).ToList(), "acting@school.org"));

        var deputy = WithUser(new SchoolFlow.Web.Pages.ApprovalsModel(db, calendar, Service(db)), "deputy@school.org");
        await deputy.OnGetAsync();
        Assert.Empty(deputy.Pending);
        var acting = WithUser(new SchoolFlow.Web.Pages.ApprovalsModel(db, calendar, Service(db)), "acting@school.org");
        await acting.OnGetAsync();
        Assert.Single(acting.Pending);
    }

    [Fact]
    public async Task Review1_DroppingEndedStandIns_OneChangedRequest_DoesNotHoldUpTheOthers()
    {
        var first = await RunWithEndedStandInAsync();
        var second = await SubmitPurchaseAsync(600);
        await using (var db = Db())
        {
            var task = await db.ApprovalTasks.SingleAsync(t => t.RunId == second && t.Status == ApprovalStatus.Pending);
            task.StandIns = ";deputy@school.org=boss@school.org;";
            task.RebuildExtra();
            await db.SaveChangesAsync();
        }
        await using (var db = Db())
        {
            // The first request changes while the worker is working: its save fails, the second is still saved.
            var service = Service(db);
            db.SavingChanges += (_, _) =>
            {
                if (!db.ChangeTracker.Entries<WorkflowRun>().Any(e => e.Entity.Id == first && e.State == EntityState.Modified)) return;
                using var other = Db();
                other.Database.ExecuteSqlRaw("UPDATE Runs SET Version = Version + 7 WHERE Id = {0}", first);
            };
            Assert.Equal(1, await service.DropEndedStandInsAsync(default));
        }
        await using (var check = Db())
        {
            Assert.Null((await check.ApprovalTasks.SingleAsync(t => t.RunId == second && t.Status == ApprovalStatus.Pending)).StandsInFor("deputy@school.org"));
            Assert.NotNull((await check.ApprovalTasks.SingleAsync(t => t.RunId == first && t.Status == ApprovalStatus.Pending)).StandsInFor("deputy@school.org"));
        }
        // The next pass picks up the one that was missed.
        await using (var db = Db())
            Assert.Equal(1, await Service(db).DropEndedStandInsAsync(default));
    }

    [Fact]
    public async Task Review2_Correction_WithALockedStaffAnswer_ChecksItAgainstTheStaffList()
    {
        var def = await PurchaseDefinitionAsync();
        def.Form.Fields.Add(new FieldDef { Key = "helper", Label = "Helper", Type = FieldTypes.Staff });
        def.Form.Fields.Add(new FieldDef { Key = "keeper", Label = "Keeper", Type = FieldTypes.Staff });
        def.Flow.Nodes.Single(n => n.Id == "approval").Config[AnswerCorrections.ConfigKey] = "helper";
        Assert.Empty(DefinitionValidator.Validate(def).Where(i => i.Severity == "error"));
        var workflow = await AddWorkflowAsync("Staff correction " + Guid.NewGuid().ToString("N")[..6], def);
        var staff = ListedStaffLookup();
        int runId;
        await using (var db = Db())
        {
            var input = PurchaseInput(600);
            input["helper"] = "helper@school.org";
            input["keeper"] = "keeper@school.org";
            var (form, id) = await Service(db, staff: staff).SubmitFormAsync(workflow, input, "t@school.org", "T Teacher", default);
            Assert.True(form.IsValid, string.Join(" | ", form.Fields.SelectMany(f => f.Value.Errors.Select(e => f.Key + ": " + e))));
            runId = id!.Value;
        }
        await using (var db = Db())
        {
            var task = await db.ApprovalTasks.SingleAsync(t => t.RunId == runId && t.Status == ApprovalStatus.Pending);
            var result = (await Service(db, staff: staff).CorrectAnswersAsync(task.Id, new Dictionary<string, object?> { ["helper"] = "other.helper@school.org" },
                null, "boss@school.org", "boss@school.org", false, default)).Result;
            Assert.True(result.Ok, result.Error);
        }
        await using var check = Db();
        var context = Json.ToValues((await check.Runs.SingleAsync(r => r.Id == runId)).ContextJson);
        Assert.Equal("other.helper@school.org", FormEvaluatorStaff(context["helper"]));
        Assert.Equal("keeper@school.org", FormEvaluatorStaff(context["keeper"]));
    }

    private static string FormEvaluatorStaff(object? value) => SchoolFlow.Core.Forms.FormEvaluator.StaffEmailOf(value);

    /// <summary>The purchase form with an optional Department field (Mathematics chosen) that the approver may correct.</summary>
    private async Task<int> SubmitWithOptionalDepartmentAsync()
    {
        var def = await PurchaseDefinitionAsync();
        var field = def.Form.Fields.Single(f => f.Key == "department");
        field.Type = FieldTypes.Department;
        field.Source = null;
        field.Required = false;
        def.Flow.Nodes.Single(n => n.Id == "approval").Config[AnswerCorrections.ConfigKey] = "department";
        Assert.Empty(DefinitionValidator.Validate(def).Where(i => i.Severity == "error"));
        var workflow = await AddWorkflowAsync("Department correction " + Guid.NewGuid().ToString("N")[..6], def);
        int runId;
        await using (var db = Db())
        {
            var math = await db.Departments.SingleAsync(d => d.Name == "Mathematics");
            var input = PurchaseInput(600);
            input["department"] = new Dictionary<string, object?> { ["id"] = (decimal)math.Id, ["name"] = math.Name };
            var (form, id) = await Service(db).SubmitFormAsync(workflow, input, "t@school.org", "T Teacher", default);
            Assert.True(form.IsValid, string.Join(" | ", form.Fields.SelectMany(f => f.Value.Errors.Select(e => f.Key + ": " + e))));
            runId = id!.Value;
            Assert.NotNull((await db.Runs.SingleAsync(r => r.Id == runId)).DepartmentId);
        }
        return runId;
    }

    [Fact]
    public async Task Review3_ClearingAnOptionalDepartment_TakesItOffTheRequest()
    {
        var runId = await SubmitWithOptionalDepartmentAsync();
        var result = await CorrectAsync(runId, "boss@school.org", new Dictionary<string, object?> { ["department"] = null });
        Assert.True(result.Ok, result.Error);
        await using var check = Db();
        var run = await check.Runs.SingleAsync(r => r.Id == runId);
        Assert.Null(run.DepartmentId);
        Assert.Equal("", run.DepartmentName);
    }

    [Fact]
    public async Task Queue104_ClearingAnOptionalDepartment_OnResubmit_TakesItOffTheRequest()
    {
        var runId = await SubmitWithOptionalDepartmentAsync();
        Assert.True((await ActAsync(runId, "boss@school.org", ApprovalAction.Return, "Wrong department")).Ok);
        var input = PurchaseInput(600);
        input.Remove("department");
        var (form, result) = await ResubmitAsync(runId, input);
        Assert.True(result.Ok, result.Error + " " + string.Join(" | ", form?.Fields.SelectMany(f => f.Value.Errors.Select(e => f.Key + ": " + e)) ?? Array.Empty<string>()));
        await using var check = Db();
        var run = await check.Runs.SingleAsync(r => r.Id == runId);
        Assert.Null(run.DepartmentId);
        Assert.Equal("", run.DepartmentName);
    }
}
