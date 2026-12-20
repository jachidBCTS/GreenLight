using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SchoolFlow.Core;
using SchoolFlow.Core.Expressions;
using SchoolFlow.Core.Workflows;
using SchoolFlow.Web.Data;
using SchoolFlow.Web.Services;

namespace SchoolFlow.Tests;

/// <summary>Fixes from the whole-codebase security and bug audit (Dec 7, 2026).</summary>
public sealed partial class RunServiceTests
{
    private static ClaimsPrincipal Person7(string email, string role = Roles.Staff) =>
        new(new ClaimsIdentity(new[] { new Claim("preferred_username", email), new Claim("name", email), new Claim(ClaimTypes.Role, role) }, "test", "name", ClaimTypes.Role));

    private async Task<Workflow> AddWorkflowAsync(string name, WorkflowDefinition def)
    {
        await using var db = Db();
        var json = Json.Serialize(def);
        var workflow = new Workflow { Name = name, DraftJson = json, PublishedJson = json, PublishedVersion = 1, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
        db.Workflows.Add(workflow);
        await db.SaveChangesAsync();
        return workflow;
    }

    // 1 ---- approval chains: shared templates only, written one way -------------------------

    [Fact]
    public async Task Audit1_AWorkflowCanUseOnlySharedChainTemplates_AndIdsAreWrittenOneWay()
    {
        int personal, shared;
        await using (var db = Db())
        {
            var mine = new ApprovalChainTemplate { Name = "Mine", OwnerEmail = "t@school.org", StepsJson = "[{\"name\":\"A\",\"approvers\":[\"secret@school.org\"],\"rule\":\"any\"}]", UpdatedAt = DateTime.UtcNow };
            var team = new ApprovalChainTemplate { Name = "Team", StepsJson = "[{\"name\":\"A\",\"approvers\":[\"head@school.org\"],\"rule\":\"any\"}]", UpdatedAt = DateTime.UtcNow };
            db.ApprovalChains.AddRange(mine, team);
            await db.SaveChangesAsync();
            (personal, shared) = (mine.Id, team.Id);
        }
        await using var check = Db();
        var directory = new ApprovalDirectory(check);
        Assert.Null(await directory.GetChainAsync(personal));              // someone's own chain is never read through a workflow
        Assert.NotNull(await directory.GetChainAsync(shared));

        WorkflowDefinition Using(string id) => new()
        {
            Flow = { Nodes = { new NodeDef { Id = "c", Type = NodeTypes.ApprovalChain, Label = "Chain", Config = new() { ["chainSource"] = "template", ["chainId"] = id } } } },
        };
        Assert.Single(await ChainCheck.IssuesAsync(check, Using(personal.ToString())));
        Assert.Empty(await ChainCheck.IssuesAsync(check, Using(shared.ToString())));
        Assert.Contains(DefinitionValidator.Validate(Using("0" + shared)), i => i.IsError && i.Message.Contains("choose which approval chain"));
        // The in-use lock reads the steps, so "012" or spacing still counts as a use of #12.
        Assert.Contains((long)shared, ChainCheck.IdsIn(Using("0" + shared)));
        Assert.Contains((long)shared, ChainCheck.IdsIn(Json.ParseDefinition(Json.Serialize(Using(" " + shared + " ")).Replace(":", ": "))));
    }

    [Theory]
    [InlineData("12", true)]
    [InlineData("012", false)]
    [InlineData(" 12", false)]
    [InlineData("+12", false)]
    [InlineData("-12", false)]
    [InlineData("0", false)]
    [InlineData("", false)]
    [InlineData("1x", false)]
    public void Audit1_RecordNumbers_AreDigitsOnly_WithNoLeadingZero(string text, bool ok) =>
        Assert.Equal(ok, DefinitionValidator.TryParseId(text, out _));

    // 2 ---- a task's live check never sends student details to someone who may not see them --

    [Fact]
    public async Task Audit2_TaskCheck_WorksOutStudentFields_OnlyForPeopleWhoMaySeeTheStudent()
    {
        var def = new WorkflowDefinition
        {
            Form = { Fields = { new FieldDef { Key = "student", Label = "Student", Type = FieldTypes.Student, Required = true } } },
            Flow =
            {
                Nodes =
                {
                    new NodeDef { Id = "start", Type = NodeTypes.Start },
                    new NodeDef { Id = "check", Type = NodeTypes.Task, Label = "Office check", Config = new() { ["assignees"] = "office@school.org" },
                        Fields = new() { new FieldDef { Key = "grade_seen", Label = "Grade", Type = FieldTypes.Calculated, Formula = "student.grade" } } },
                    new NodeDef { Id = "end", Type = NodeTypes.End },
                },
                Edges = { new EdgeDef { From = "start", To = "check" }, new EdgeDef { From = "check", To = "end" } },
            },
        };
        var workflow = await AddWorkflowAsync("Student check", def);
        await using var db = Db();
        db.Users.Add(new AppUser { Email = "nurse@school.org", Name = "N Nurse", StudentAccess = true });
        await db.SaveChangesAsync();
        var (form, runId) = await Service(db).SubmitFormAsync(workflow,
            new Dictionary<string, object?> { ["student"] = new Dictionary<string, object?> { ["id"] = "20451" } }, "nurse@school.org", "N Nurse", default);
        Assert.True(form.IsValid);
        var task = await db.ApprovalTasks.SingleAsync(t => t.RunId == runId);

        var asked = await Service(db).EvaluateTaskAsync(task.Id, new Dictionary<string, object?>(), "office@school.org", false, applyDefaults: true, default);
        Assert.False(Values.IsBlank(asked!.Values["grade_seen"]));          // asked to act on it: sees the student
        var admin = await Service(db).EvaluateTaskAsync(task.Id, new Dictionary<string, object?>(), "admin@school.org", true, applyDefaults: true, default);
        Assert.NotNull(admin);
        Assert.True(Values.IsBlank(admin!.Values["grade_seen"]));          // an admin without student access gets nothing from the student
    }

    // 3 ---- the requester never passes on approvals of their own request ----------------------

    [Fact]
    public async Task Audit3_ARequesterWhoIsAnAdmin_CannotPassOnTheApprovalsOfTheirOwnRequest()
    {
        var runId = await SubmitTripAsync("Science", email: "admin@school.org");
        await using var db = Db();
        var task = await db.ApprovalTasks.SingleAsync(t => t.RunId == runId && t.Status == ApprovalStatus.Pending);
        var result = await Service(db).ForwardAsync(task.Id, "admin@school.org", "Admin", isAdmin: true, canManage: true, "friend@school.org", null, null, default);
        Assert.False(result.Ok);
        Assert.Contains("own request", result.Error);
        await using var check = Db();
        Assert.False((await check.ApprovalTasks.SingleAsync(t => t.Id == task.Id)).IsAssignedTo("friend@school.org"));
    }

    // 4 ---- no self-approval ----------------------------------------------------------------

    [Fact]
    public async Task Audit4_AnAdmin_CannotUseTheOverrideOnTheirOwnRequest()
    {
        var runId = await SubmitTripAsync("Science", email: "admin@school.org");
        await DecideAsync(runId, "admin@school.org", admin: true, expectOk: false);
        var other = await SubmitTripAsync("Science");
        await DecideAsync(other, "admin@school.org", admin: true);              // someone else's: the override still works
    }

    // 5 ---- private messages and writing are for people working on the request ---------------

    [Fact]
    public async Task Audit5_PeopleARequestWasOnlySharedWith_AreNotReviewers()
    {
        var runId = await SubmitTripAsync("Science");
        await using var db = Db();
        var run = await db.Runs.SingleAsync(r => r.Id == runId);
        run.ShareWith(new[] { "mailbox@school.org" });
        await db.SaveChangesAsync();
        var access = new AccessService(db);
        Assert.True(await access.CanViewRunAsync(Person7("mailbox@school.org"), run));
        Assert.False(await access.IsReviewerAsync(Person7("mailbox@school.org"), run));
        Assert.True(await access.IsReviewerAsync(Person7("principal@example.org"), run));
        Assert.True(await access.IsReviewerAsync(Person7("admin@school.org", Roles.Admin), run));
    }

    // 6 ---- stand-ins end on their last day --------------------------------------------------

    [Fact]
    public async Task Audit6_AnEndedStandIn_CannotDecide_AndIsTakenOffWaitingSteps()
    {
        var runId = await SubmitTripAsync("Science");
        await using (var db = Db())
        {
            db.Delegations.Add(new Delegation { FromEmail = "principal@example.org", ToEmail = "deputy@school.org", StartsOn = DateTime.Today.AddDays(-5), EndsOn = DateTime.Today.AddDays(-1), CreatedAt = DateTime.UtcNow });
            db.Delegations.Add(new Delegation { FromEmail = "principal@example.org", ToEmail = "acting@school.org", StartsOn = DateTime.Today, EndsOn = DateTime.Today.AddDays(2), CreatedAt = DateTime.UtcNow });
            var task = await db.ApprovalTasks.SingleAsync(t => t.RunId == runId && t.Status == ApprovalStatus.Pending);
            task.StandIns = ";deputy@school.org=principal@example.org;acting@school.org=principal@example.org;";
            task.RebuildExtra();
            await db.SaveChangesAsync();
        }
        await using (var db = Db())
        {
            var run = await db.Runs.SingleAsync(r => r.Id == runId);
            Assert.False(await new AccessService(db).CanViewRunAsync(Person7("deputy@school.org"), run));
            Assert.True(await new AccessService(db).CanViewRunAsync(Person7("acting@school.org"), run));
        }
        await DecideAsync(runId, "deputy@school.org", expectOk: false);
        // The worker takes ended ones off waiting steps, with a line on the timeline; current ones stay.
        await using (var db = Db())
            Assert.Equal(1, await Service(db).DropEndedStandInsAsync(default));
        await using (var db = Db())
            Assert.Equal(0, await Service(db).DropEndedStandInsAsync(default));
        await using var check = Db();
        Assert.Equal("principal@example.org", (await check.ApprovalTasks.SingleAsync(t => t.RunId == runId && t.Status == ApprovalStatus.Pending)).StandsInFor("acting@school.org"));
        Assert.Null((await check.ApprovalTasks.SingleAsync(t => t.RunId == runId && t.Status == ApprovalStatus.Pending)).StandsInFor("deputy@school.org"));
        Assert.Contains(await check.RunEvents.Where(e => e.RunId == runId).ToListAsync(), e => e.Message.Contains("stand-in time of deputy@school.org is over"));
    }

    // 7 ---- drafts and revisions carry no student numbers without student access --------------

    [Fact]
    public async Task Audit7_ADraft_GivesStudentAnswersBack_OnlyToSomeoneWithStudentAccess()
    {
        var workflow = await StudentFormAsync();
        int mine, nurses;
        await using (var db = Db())
        {
            var t = new FormDraft { WorkflowId = workflow.Id, OwnerEmail = "t@school.org", ValuesJson = "{\"student\":{\"id\":\"20451\"},\"reason\":\"Clinic\"}", UpdatedAt = DateTime.UtcNow };
            var n = new FormDraft { WorkflowId = workflow.Id, OwnerEmail = "nurse@school.org", ValuesJson = "{\"student\":{\"id\":\"20451\"},\"reason\":\"Clinic\"}", UpdatedAt = DateTime.UtcNow };
            db.FormDrafts.AddRange(t, n);
            await db.SaveChangesAsync();
            (mine, nurses) = (t.Id, n.Id);
        }
        async Task<string> GetAsync(int id, string email)
        {
            await using var db = Db();
            var controller = new SchoolFlow.Web.Controllers.FormsController(db, Service(db), _freshservice, Files(db),
                new SchoolCalendar(db, new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions())),
                new DomainPolicy(new ConfigurationBuilder().Build()), new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions()))
            {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = Person7(email) } },
            };
            return System.Text.Json.JsonSerializer.Serialize(Assert.IsType<JsonResult>(await controller.GetDraft(id, default)).Value, Json.Options);
        }
        var plain = await GetAsync(mine, "t@school.org");
        Assert.DoesNotContain("20451", plain);
        Assert.Contains("Clinic", plain);
        Assert.Contains("20451", await GetAsync(nurses, "nurse@school.org"));
    }

    // 8 ---- the spreadsheet download survives a roster outage --------------------------------

    private sealed class BrokenRoster : IStudentRoster
    {
        public bool IsConfigured => true;
        public Task<IReadOnlyList<StudentInfo>> SearchAsync(IReadOnlyList<string> words, int max, StudentFilter filter, CancellationToken ct, IReadOnlyCollection<string>? inDistrict = null) =>
            throw new InvalidOperationException("roster down");
        public Task<IReadOnlyDictionary<string, StudentInfo>> FindAsync(IReadOnlyCollection<string> ids, CancellationToken ct) => throw new InvalidOperationException("roster down");
        public Task<string> TestAsync(CancellationToken ct) => throw new InvalidOperationException("roster down");
    }

    [Fact]
    public async Task Audit8_Export_LeavesStudentColumnsOut_WhenTheRosterCannotBeReached()
    {
        var workflow = await StudentFormAsync();
        await using (var db = Db())
        {
            var (form, _) = await Service(db).SubmitFormAsync(workflow,
                new Dictionary<string, object?> { ["student"] = new Dictionary<string, object?> { ["id"] = "20451" }, ["reason"] = "Clinic" }, "nurse@school.org", "N Nurse", default);
            Assert.True(form.IsValid);
        }
        await using var page = Db();
        var services = new ServiceCollection().AddSingleton(new DefinitionStore()).BuildServiceProvider();
        var model = new SchoolFlow.Web.Pages.Requests.IndexModel(page, new AccessService(page),
            new SchoolCalendar(page, new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions())))
        {
            PageContext = new PageContext { HttpContext = new DefaultHttpContext { User = Person7("nurse@school.org"), RequestServices = services } },
        };
        var scope = new StudentScopeService(page, new NoStaffDirectory(), new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions()), new ConfigurationBuilder().Build());
        var file = Assert.IsType<FileContentResult>(await model.OnGetExportAsync(new AuditService(page), new BrokenRoster(), scope));
        var csv = System.Text.Encoding.UTF8.GetString(file.FileContents);
        Assert.Contains("Clinic", csv);
        Assert.DoesNotContain("20451", csv);
    }

    // 9 ---- restarted approvals forget when lines were signed ----------------------------------

    [Fact]
    public async Task Audit9_RestartingApprovals_AlsoForgetsWhenEachLineWasSigned()
    {
        var def = new WorkflowDefinition
        {
            Form = { Fields =
            {
                new FieldDef { Key = "item", Label = "Item", Type = "text", Required = true },
                new FieldDef { Key = "boss_sig", Label = "Approved by", Type = FieldTypes.Signature },
            } },
            Flow =
            {
                Nodes =
                {
                    new NodeDef { Id = "start", Type = NodeTypes.Start },
                    new NodeDef { Id = "a1", Type = NodeTypes.Approval, Label = "Boss", Config = new() { ["approvers"] = "boss@school.org", [ApproverSignatures.ConfigKey] = "boss_sig" } },
                    new NodeDef { Id = "a2", Type = NodeTypes.Approval, Label = "Head", Config = new() { ["approvers"] = "head@school.org" } },
                    new NodeDef { Id = "end", Type = NodeTypes.End },
                },
                Edges = { new EdgeDef { From = "start", To = "a1" }, new EdgeDef { From = "a1", To = "a2", Port = "approved" }, new EdgeDef { From = "a2", To = "end", Port = "approved" } },
            },
        };
        var workflow = await AddWorkflowAsync("Signed purchase", def);
        int runId;
        await using (var db = Db())
        {
            var (form, id) = await Service(db).SubmitFormAsync(workflow, new Dictionary<string, object?> { ["item"] = "Chairs" }, "t@school.org", "T Teacher", default);
            Assert.True(form.IsValid, string.Join(" | ", form.Fields.SelectMany(f => f.Value.Errors)));
            runId = id!.Value;
        }
        await DecideAsync(runId, "boss@school.org");
        await using (var db = Db())
        {
            Assert.Contains("boss_sig", (await db.Runs.SingleAsync(r => r.Id == runId)).ContextJson[(await db.Runs.SingleAsync(r => r.Id == runId)).ContextJson.IndexOf(ApproverSignatures.TimesKey, StringComparison.Ordinal)..]);
            var task = await db.ApprovalTasks.SingleAsync(t => t.RunId == runId && t.Status == ApprovalStatus.Pending);
            Assert.True((await Service(db).DecideAsync(task.Id, "head@school.org", "Head", false, ApprovalAction.Return, "Start over", default, restartApprovals: true)).Ok);
        }
        await using (var db = Db())
            Assert.True((await Service(db).ResubmitAsync(runId, new Dictionary<string, object?> { ["item"] = "Chairs" }, "t@school.org", "T Teacher", default)).Result.Ok);
        await using var check = Db();
        var context = Json.ToValues((await check.Runs.SingleAsync(r => r.Id == runId)).ContextJson);
        Assert.False(context.GetValueOrDefault(ApproverSignatures.TimesKey) is Dictionary<string, object?> times && times.ContainsKey("boss_sig"));
    }
}
