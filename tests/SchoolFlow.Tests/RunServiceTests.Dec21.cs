using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using SchoolFlow.Core;
using SchoolFlow.Core.Forms;
using SchoolFlow.Core.Workflows;
using SchoolFlow.Web.Controllers;
using SchoolFlow.Web.Data;
using SchoolFlow.Web.Pages.Admin;
using SchoolFlow.Web.Services;

namespace SchoolFlow.Tests;

/// <summary>Fixes from the security and bug scan of the Dec 20, 2026 batch (Dec 21, 2026).</summary>
public sealed partial class RunServiceTests
{
    private static BuilderController Builder(AppDbContext db, string email, string role)
    {
        var cache = new MemoryCache(new MemoryCacheOptions());
        return new BuilderController(db, new GroupDirectory(db, cache), new AuditService(db))
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = Person7(email, role) } },
        };
    }

    // 1 -------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Checking_a_definition_is_only_for_builders_and_owners_and_only_admins_see_workflow_names()
    {
        await using var db = Db();
        db.Workflows.Add(new Workflow { Name = "Leave", Owners = ";owner@school.org;", CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow });
        await db.SaveChangesAsync();
        var probe = JsonDocument.Parse("""
            {"form":{"fields":[{"key":"earlier","label":"Earlier","type":"request","link":{"workflows":["HR Confidential"]}}]}}
            """).RootElement;

        Assert.IsType<NotFoundResult>(await Builder(db, "teacher@school.org", Roles.Staff).Validate(probe, default));

        static string Issues(IActionResult result) => JsonSerializer.Serialize(Assert.IsType<OkObjectResult>(result).Value);
        Assert.DoesNotContain("HR Confidential", Issues(await Builder(db, "owner@school.org", Roles.Staff).Validate(probe, default)));
        Assert.DoesNotContain("HR Confidential", Issues(await Builder(db, "builder@school.org", Roles.Builder).Validate(probe, default)));
        Assert.Contains("HR Confidential", Issues(await Builder(db, "admin@school.org", Roles.Admin).Validate(probe, default)));
    }

    // 2 -------------------------------------------------------------------------------------------------------------

    [Fact]
    public void Importing_a_file_keeps_hide_from_building_viewers_and_memo_letterheads()
    {
        var current = new WorkflowDefinition { Form = { HideFromBuildingViewers = true } };
        current.Flow.Nodes.Add(new NodeDef { Id = "m", Type = NodeTypes.Memo, Memo = new MemoDef { Letterhead = 7 } });
        var file = new WorkflowDefinition();
        file.Flow.Nodes.Add(new NodeDef { Id = "m", Type = NodeTypes.Memo, Memo = new MemoDef() });

        var kept = WorkflowImport.Merge(current, null, file);
        Assert.True(kept.Definition.Form.HideFromBuildingViewers);
        Assert.Equal(7, kept.Definition.Flow.Nodes.Single().Memo!.Letterhead);
        Assert.Contains(kept.Kept, k => k.Contains("building viewers"));
        Assert.Contains(kept.Kept, k => k.Contains("letterhead"));
        Assert.Empty(kept.Warnings);

        // Only the live version hides it: still kept.
        Assert.True(WorkflowImport.Merge(new WorkflowDefinition(), current, new WorkflowDefinition()).Definition.Form.HideFromBuildingViewers);

        // The file turns it off on purpose: that is what it says, with a warning.
        var off = WorkflowImport.Merge(current, null, new WorkflowDefinition { Form = { HideFromBuildingViewers = false } });
        Assert.False(off.Definition.Form.HideFromBuildingViewers);
        Assert.Contains(off.Warnings, w => w.Contains("building viewers"));

        // A file that picks its own letterhead keeps it.
        var own = new WorkflowDefinition();
        own.Flow.Nodes.Add(new NodeDef { Id = "m", Type = NodeTypes.Memo, Memo = new MemoDef { Letterhead = 9 } });
        Assert.Equal(9, WorkflowImport.Merge(current, null, own).Definition.Flow.Nodes.Single().Memo!.Letterhead);
    }

    // 3 -------------------------------------------------------------------------------------------------------------

    [Fact]
    public void A_per_diem_field_reading_a_student_field_carries_student_data()
    {
        var def = new WorkflowDefinition
        {
            Form =
            {
                Fields =
                {
                    new FieldDef { Key = "student", Label = "Student", Type = FieldTypes.Student },
                    new FieldDef { Key = "place", Label = "Place", Type = FieldTypes.Calculated, Formula = "student.name" },
                    new FieldDef { Key = "from", Label = "From", Type = FieldTypes.Date },
                    new FieldDef { Key = "rate", Label = "Rate", Type = FieldTypes.PerDiem, PerDiem = new PerDiemSettings { Zip = "zip", Place = "place", From = "from", To = "from" } },
                    new FieldDef { Key = "clean", Label = "Clean", Type = FieldTypes.PerDiem, PerDiem = new PerDiemSettings { Zip = "zip", From = "from", To = "from" } },
                },
            },
        };
        var keys = StudentData.KeysOf(def);
        Assert.Contains("rate", keys);
        Assert.DoesNotContain("clean", keys);
    }

    // 4 -------------------------------------------------------------------------------------------------------------

    private sealed class BrokenStaffList : IStaffDirectory
    {
        public bool IsConfigured => true;
        public Task<IReadOnlyList<StaffMember>> FindByEmailAsync(string email, CancellationToken ct) => throw new InvalidOperationException("server=db01;password=hunter2");
        public Task<IReadOnlyList<StaffMember>> SearchAsync(IReadOnlyList<string> words, int max, CancellationToken ct) => throw new InvalidOperationException("server=db01;password=hunter2");
        public Task<string> TestAsync(CancellationToken ct) => throw new InvalidOperationException("server=db01;password=hunter2");
        public Task<IReadOnlyList<string>> DepartmentsAsync(CancellationToken ct) => throw new InvalidOperationException("server=db01;password=hunter2");
        public Task<IReadOnlyList<(string District, string Location)>> PlacesAsync(CancellationToken ct) => throw new InvalidOperationException("server=db01;password=hunter2");
    }

    private DepartmentsModel DepartmentsPage(AppDbContext db, IStaffDirectory? staff = null) =>
        Signed(new DepartmentsModel(db, new AuditService(db), staff ?? new NoStaffDirectory(), new ConfigurationBuilder().Build(), NullLogger<DepartmentsModel>.Instance), "admin@school.org");

    [Fact]
    public async Task A_department_a_workflow_step_picks_cannot_be_deleted()
    {
        int picked, spare;
        await using (var db = Db())
        {
            var a = new Department { Name = "Picked", IsActive = false };
            var b = new Department { Name = "Spare", IsActive = false };
            db.Departments.AddRange(a, b);
            await db.SaveChangesAsync();
            (picked, spare) = (a.Id, b.Id);
            var def = new WorkflowDefinition();
            def.Flow.Nodes.Add(new NodeDef { Id = "c", Type = NodeTypes.ApprovalChain, Config = { ["departmentSource"] = "fixed", ["departmentId"] = picked.ToString() } });
            db.Workflows.Add(new Workflow { Name = "Fixed", DraftJson = Json.Serialize(def), CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
            await DepartmentsPage(db).OnPostDeleteAsync(null, allOff: true, default);
        }
        await using var check = Db();
        Assert.True(await check.Departments.AnyAsync(d => d.Id == picked));
        Assert.False(await check.Departments.AnyAsync(d => d.Id == spare));
    }

    [Fact]
    public async Task A_staff_list_error_on_the_departments_page_does_not_show_its_raw_message()
    {
        await using var db = Db();
        var page = DepartmentsPage(db, new BrokenStaffList());
        await page.OnPostFromStaffAsync(default);
        Assert.DoesNotContain("hunter2", (string)page.TempData["Flash"]!);
        await page.OnPostSchoolsFromStaffAsync(default);
        Assert.DoesNotContain("hunter2", (string)page.TempData["Flash"]!);
        Assert.Contains(ConnectionProblem.SeeLog, (string)page.TempData["Flash"]!);
    }

    [Fact]
    public void A_team_name_with_an_apostrophe_is_still_found_but_quoted_formula_lists_are_not()
    {
        Assert.Equal(new[] { "Principal's Office" }, WorkflowEngine.TeamsNamedIn("[Principal's Office], head@school.org"));
        Assert.Empty(WorkflowEngine.TeamsNamedIn("{{ IF(x IN [\"Open\", \"Closed\"], a, b) }}"));
        Assert.Empty(WorkflowEngine.TeamsNamedIn("{{ IF(x IN ['Open', 'Closed'], a, b) }}"));
        Assert.Empty(WorkflowEngine.TeamsNamedIn("{{ IF(x IN ['Open'], a, b) }}"));
        Assert.True(WorkflowEngine.LooksLikeFormulaList("Say \"hi\""));
        Assert.False(WorkflowEngine.LooksLikeFormulaList("Principal's Office"));
    }

    [Fact]
    public async Task Requests_still_in_progress_keep_what_their_version_uses_in_use()
    {
        await using var db = Db();
        var oldVersion = new WorkflowDefinition();
        oldVersion.Flow.Nodes.Add(new NodeDef { Id = "c", Type = NodeTypes.ApprovalChain, Config = { ["chainSource"] = "template", ["chainId"] = "42" } });
        var stored = new RunDefinition { Hash = "x", Json = Json.Serialize(oldVersion), CreatedAt = DateTime.UtcNow };
        db.RunDefinitions.Add(stored);
        var workflow = new Workflow { Name = "Trips", DraftJson = "{}", CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
        db.Workflows.Add(workflow);
        await db.SaveChangesAsync();
        var run = new WorkflowRun { WorkflowId = workflow.Id, WorkflowName = "Trips", DefinitionId = stored.Id, Status = RunStatus.WaitingApproval, SubmitterEmail = "t@school.org", CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
        db.Runs.Add(run);
        await db.SaveChangesAsync();

        Assert.Equal(new[] { "Trips" }, await WorkflowUsage.NamesAsync(db, d => ChainCheck.IdsIn(d).Contains(42)));
        run.Status = RunStatus.Completed;
        await db.SaveChangesAsync();
        Assert.Empty(await WorkflowUsage.NamesAsync(db, d => ChainCheck.IdsIn(d).Contains(42)));
    }

    [Fact]
    public async Task A_letterhead_on_a_memo_already_made_is_found()
    {
        await using var db = Db();
        db.RunMemos.Add(new RunMemo { RunId = 5, NodeId = "m", ContentJson = Json.Serialize(new FrozenMemo { LetterheadId = 3 }), CreatedAt = DateTime.UtcNow });
        db.RunMemos.Add(new RunMemo { RunId = 6, NodeId = "m", ContentJson = Json.Serialize(new FrozenMemo { LetterheadId = 31 }), CreatedAt = DateTime.UtcNow });
        await db.SaveChangesAsync();
        Assert.Equal(new[] { 5 }, await LetterheadsModel.RequestsWithMemosOnAsync(db, 3));
        Assert.Equal(new[] { 6 }, await LetterheadsModel.RequestsWithMemosOnAsync(db, 31));
        Assert.Empty(await LetterheadsModel.RequestsWithMemosOnAsync(db, 4));
    }

    // 5 -------------------------------------------------------------------------------------------------------------

    [Fact]
    public void Later_routing_names_count_every_branch_of_a_set_value_and_memo_reviewers()
    {
        var flow = new FlowDefinition();
        flow.Nodes.Add(new NodeDef { Id = "here", Type = NodeTypes.Approval });
        flow.Nodes.Add(new NodeDef { Id = "a", Type = NodeTypes.SetVariable, Config = { ["name"] = "who", ["expression"] = "first_field" } });
        flow.Nodes.Add(new NodeDef { Id = "b", Type = NodeTypes.SetVariable, Config = { ["name"] = "who", ["expression"] = "second_field" } });
        flow.Nodes.Add(new NodeDef { Id = "cond", Type = NodeTypes.Condition, Config = { ["expression"] = "who = \"x\"" } });
        flow.Nodes.Add(new NodeDef { Id = "memo", Type = NodeTypes.Memo, Config = { ["reviewers"] = "{{ reviewer_email }}" } });
        flow.Edges.Add(new EdgeDef { From = "here", To = "cond" });
        flow.Edges.Add(new EdgeDef { From = "cond", Port = "true", To = "memo" });

        var names = ResubmitGuard.LaterRoutingNames(flow, "here");
        Assert.Contains("first_field", names);
        Assert.Contains("second_field", names);
        Assert.Contains("reviewer_email", names);
    }

    // 6 -------------------------------------------------------------------------------------------------------------

    [Fact]
    public void An_error_path_is_redacted_before_it_is_clipped()
    {
        var path = "/requests/" + string.Join("/", Enumerable.Repeat("12345", 60)) + "?token=abc";
        var stored = ServerErrorLog.StoredPath(path);
        Assert.True(stored.Length <= 200);
        Assert.StartsWith("/requests/[number]/", stored);
        Assert.Equal("/x?token=[hidden]&page=2", ServerErrorLog.StoredPath("/x?token=abc123&page=2"));
        Assert.DoesNotContain("someone", ServerErrorLog.StoredPath("/x?a=someone@school.org"));
    }

    // 7 -------------------------------------------------------------------------------------------------------------

    [Fact]
    public void Explicit_nulls_in_a_definition_are_read_as_blanks()
    {
        var def = Json.ParseDefinition("""
            {"form":{"fields":[{"key":null,"type":null,"label":null,"columns":[null,{"key":null,"type":null}],"rules":[null],"rows":[null],"options":[null,"a"]},
              {"key":"s","type":"student"}]},
             "flow":{"nodes":[{"id":null,"type":"task","fields":[null,{"key":null}]}],"edges":[{"from":null,"to":null,"port":null}]}}
            """);
        var f = def.Form.Fields[0];
        Assert.Equal("", f.Key);
        Assert.Equal(FieldTypes.Text, f.Type);
        Assert.Equal("", Assert.Single(f.Columns!).Key);
        Assert.Empty(f.Rules!);
        Assert.Empty(f.Rows!);
        Assert.Equal(new[] { "a" }, f.Options);
        Assert.Equal("", def.Flow.Nodes[0].Id);
        Assert.Equal("", Assert.Single(def.Flow.Nodes[0].Fields!).Key);
        Assert.Equal("next", def.Flow.Edges[0].Port);

        // None of these throw any more.
        StudentData.KeysOf(def);
        DefinitionValidator.Validate(def);
        WorkflowImport.Merge(def, def, def);
    }

    [Fact]
    public void Import_matches_field_keys_without_regard_to_capitals()
    {
        var current = new WorkflowDefinition { Form = { Fields = { new FieldDef { Key = "Room", Label = "Room" } } } };
        var file = new WorkflowDefinition { Form = { Fields = { new FieldDef { Key = "room", Label = "Room" } } } };
        Assert.Empty(WorkflowImport.Merge(current, null, file).Gone);
    }

    [Fact]
    public void Email_check_is_bounded_and_keeps_its_shape_rules()
    {
        Assert.True(Emails.IsEmail("a@b.org"));
        Assert.True(Emails.IsEmail("first.last@sub.school.org"));
        Assert.False(Emails.IsEmail("a@b."));
        Assert.False(Emails.IsEmail("a@.org"));
        Assert.False(Emails.IsEmail("@b.org"));
        Assert.False(Emails.IsEmail("a@b@c.org"));
        Assert.False(Emails.IsEmail("a b@c.org"));
        Assert.False(Emails.IsEmail("a@borg"));
        Assert.False(Emails.IsEmail(""));
        Assert.False(Emails.IsEmail(new string('a', 400) + "@b.org"));
        Assert.False(Emails.IsEmail(new string('a', 1_000_000) + "@" + new string('b', 1_000_000)));

        var def = new WorkflowDefinition { Form = { NotifyWhenDone = new string('x', 100_000) + "@school.org" } };
        Assert.Contains(DefinitionValidator.Validate(def), i => i.IsError && i.Message.Contains("not an email address"));
    }

    // 8 -------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_version_that_differs_from_the_draft_only_in_capitals_is_not_the_same()
    {
        await using var db = Db();
        var workflow = new Workflow { Name = "Caps", DraftJson = "{\"form\":{\"title\":\"ROOM\"}}", PublishedVersion = 2, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
        db.Workflows.Add(workflow);
        await db.SaveChangesAsync();
        db.WorkflowVersions.AddRange(
            new WorkflowVersion { WorkflowId = workflow.Id, Version = 1, Json = "{\"form\":{\"title\":\"room\"}}", PublishedAt = DateTime.UtcNow },
            new WorkflowVersion { WorkflowId = workflow.Id, Version = 2, Json = "{\"form\":{\"title\":\"ROOM\"}}", PublishedAt = DateTime.UtcNow });
        await db.SaveChangesAsync();
        var result = await Builder(db, "admin@school.org", Roles.Admin).Versions(workflow.Id, default);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(Assert.IsType<OkObjectResult>(result).Value));
        var same = json.RootElement.GetProperty("versions").EnumerateArray().ToDictionary(v => v.GetProperty("version").GetInt32(), v => v.GetProperty("sameAsDraft").GetBoolean());
        Assert.True(same[2]);
        Assert.False(same[1]);
    }

    // 9 -------------------------------------------------------------------------------------------------------------

    [Fact]
    public void The_audit_page_names_department_deletes_and_imports_into_a_workflow()
    {
        Assert.Equal("Department or school deleted", AuditModel.Describe("department.deleted"));
        Assert.Equal("Draft replaced from a file", AuditModel.Describe("workflow.imported-into"));
    }
}
