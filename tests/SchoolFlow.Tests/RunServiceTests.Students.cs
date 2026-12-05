using Microsoft.Extensions.Configuration;
using Microsoft.EntityFrameworkCore;
using SchoolFlow.Core;
using SchoolFlow.Core.Workflows;
using SchoolFlow.Web.Data;
using SchoolFlow.Web.Services;

namespace SchoolFlow.Tests;

public sealed partial class RunServiceTests
{
    // ---- student information ---------------------------------------------------------------

    private async Task<Workflow> StudentFormAsync()
    {
        await using var db = Db();
        var def = new WorkflowDefinition
        {
            Form = { Fields =
            {
                new FieldDef { Key = "student", Label = "Student", Type = FieldTypes.Student, Required = true },
                new FieldDef { Key = "reason", Label = "Reason", Type = "text" },
                new FieldDef { Key = "label", Label = "Label", Type = "calculated", Formula = "student.last & ' (' & student.grade & ')'" },
            } },
            Flow = { Nodes = { new NodeDef { Id = "start", Type = NodeTypes.Start }, new NodeDef { Id = "end", Type = NodeTypes.End } }, Edges = { new EdgeDef { From = "start", To = "end" } } },
        };
        var json = Json.Serialize(def);
        var workflow = new Workflow { Name = "Early dismissal", DraftJson = json, PublishedJson = json, PublishedVersion = 1, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
        db.Workflows.Add(workflow);
        // The roster itself is the district's (read live); the example roster has Maya Okafor (20451) and Leo Okon (20452).
        db.Users.Add(new AppUser { Email = "nurse@school.org", Name = "N Nurse", StudentAccess = true });
        await db.SaveChangesAsync();
        return workflow;
    }

    [Fact]
    public async Task StudentField_NeedsTheAccessFlag_AndTakesItsDetailsFromTheRoster()
    {
        var workflow = await StudentFormAsync();
        // What a tampered browser might send: a real ID with invented details.
        Dictionary<string, object?> Pick(string id) => new()
        {
            ["student"] = new Dictionary<string, object?> { ["id"] = id, ["name"] = "Someone Else", ["grade"] = "12", ["school"] = "Nowhere" },
        };
        await using var db = Db();
        var (refused, none) = await Service(db).SubmitFormAsync(workflow, Pick("20451"), "t@school.org", "T Teacher", default);
        Assert.Null(none);
        Assert.Contains("do not have access to student information", refused.Fields["student"].Errors.Single());
        Assert.Null(refused.Values["student"]);

        var (unknown, none2) = await Service(db).SubmitFormAsync(workflow, Pick("99999"), "nurse@school.org", "N Nurse", default);
        Assert.Null(none2);
        Assert.Contains("was not found", unknown.Fields["student"].Errors.Single());

        var (form, runId) = await Service(db).SubmitFormAsync(workflow, Pick("20451"), "nurse@school.org", "N Nurse", default);
        Assert.NotNull(runId);
        var student = Assert.IsType<Dictionary<string, object?>>(form.Values["student"]);
        Assert.Equal("Okafor, Maya", student["name"]);                 // the roster's, not the browser's
        Assert.Equal("10", student["grade"]);
        Assert.Equal("Teterboro", student["school"]);
        Assert.Equal(new[] { "id", "name", "first", "last", "school", "grade", "academy" }, student.Keys.ToArray());   // the six agreed facts (name is first + last) and nothing more
        Assert.Equal("Okafor (10)", form.Values["label"]);

        // Only the student number is stored (owner's rule); nothing else about the student, nor what was worked out from it.
        var runs = await db.Runs.AsNoTracking().ToListAsync();
        await new DefinitionStore().FillAsync(db, runs);
        var stored = runs.Single().ContextJson;
        Assert.Contains("\"student\":{\"id\":\"20451\"}", stored);
        foreach (var detail in new[] { "Okafor", "Maya", "Teterboro", "Aerospace", "label" }) Assert.DoesNotContain(detail, stored);

        // Someone with the flag sees the student, looked up again from the roster (with what is worked out from it).
        var context = Json.ToValues(stored);
        var calendar = new SchoolCalendar(db, new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions()));
        await new StudentAnswers(new SampleStudentRoster(), calendar).RestoreAsync(Json.ParseDefinition(runs.Single().DefinitionJson), context, default);
        Assert.Equal("Okafor (10)", context["label"]);
        Assert.Contains("Okafor, Maya · ID 20451 · Teterboro · Grade 10 · Aerospace",
            RequestExport.ToCsv(runs, includeStudents: true, new Dictionary<int, Dictionary<string, object?>> { [runs.Single().Id] = context }));
        // A student who has left the roster still shows by number.
        var gone = Json.ToValues(stored);
        await new StudentAnswers(new NoStudentRoster(), calendar).RestoreAsync(Json.ParseDefinition(runs.Single().DefinitionJson), gone, default);
        Assert.Equal("ID 20451 (not on the current student roster)", Ui.Display(gone["student"], FieldTypes.Student, null, null));
        var masked = RequestExport.ToCsv(runs, includeStudents: false);
        Assert.Contains("\"(restricted)\"", masked);
        Assert.DoesNotContain("Maya", masked);
        Assert.DoesNotContain("Okafor", masked);                         // nor the calculated field worked out from the student
        Assert.True(await new AccessService(db).CanViewStudentsAsync("nurse@school.org"));
        Assert.False(await new AccessService(db).CanViewStudentsAsync("t@school.org"));
        Assert.False(await new AccessService(db).CanViewStudentsAsync("admin@example.org"));   // being an admin is not enough

        // Never offered when someone starts from a previous request.
        var copied = SchoolFlow.Core.Forms.FormCopy.Extract(Json.ParseDefinition(workflow.PublishedJson!).Form, Json.ToValues(runs.Single().ContextJson));
        Assert.DoesNotContain("student", copied.Keys);
    }

    [Fact]
    public async Task TravelTemplate_SpecialServices_Under150_TakesItsOwnRoute_AndSkipsTheBoard()
    {
        // A day trip: no hotel and no full meal days; persons and rooms stay 1 (queue #63), the first-day meal is 44.25.
        var (runId, values) = await SubmitTravelAsync("Bergen County Special Services", input => { input["registration"] = 50m; input["parking"] = 20m; input["budget_account"] = "20-218-200"; input["lodging_rooms"] = 0m; input["meal_day_people"] = 0m; });
        Assert.Equal(114.25m, values["total"]);
        Assert.Equal((1m, 0m, 0m), ((decimal)values["trip_days"]!, (decimal)values["meal_days"]!, (decimal)values["meal_last"]!));
        await ApproveInTurnAsync(runId, ("Final approval — Science", "principal@example.org"), ("Central Office Administrator approval", "admin@example.org"),
            ("Business Administrator approval", "admin@example.org"), ("Superintendent approval", "principal@example.org"));
        await using (var db = Db())
        {
            var task = await db.ApprovalTasks.SingleAsync(t => t.RunId == runId && t.Status == ApprovalStatus.Pending);
            Assert.Equal(new[] { "builder@example.org" }, task.AssigneeList.ToArray());     // the Special Services business office
            Assert.Contains("not required", task.Instructions);
            // The task opens with the budget account the employee gave, and does not ask about the Board.
            var opened = await Service(db).EvaluateTaskAsync(task.Id, new Dictionary<string, object?>(), "builder@example.org", false, applyDefaults: true, default);
            Assert.Equal("20-218-200", opened!.Values["office_budget"]);
            Assert.False(opened.Fields["board_decision"].Visible);
            Assert.Null(await Service(db).EvaluateTaskAsync(task.Id, new Dictionary<string, object?>(), "t@school.org", false, applyDefaults: true, default));   // not theirs to see
        }
        Assert.True((await DoTaskAsync(runId, "builder@example.org", new() { ["office_budget"] = "20-218-200" })).Result.Ok);
        await using (var db = Db())
        {
            Assert.Equal(RunStatus.WaitingTask, (await db.Runs.SingleAsync(r => r.Id == runId)).Status);
            Assert.Contains(await db.Notifications.ToListAsync(), n => n.UserEmail == "t@school.org" && n.Title.StartsWith("Travel approved:"));

            var workflow = await db.Workflows.SingleAsync(w => w.Name == "Request for Work Related Travel");
            var (form, id) = await Service(db).SubmitFormAsync(workflow, new Dictionary<string, object?>
            {
                ["request_date"] = "2027-01-15", ["employee_name"] = "T Teacher",
                ["from_date"] = "2027-03-12", ["to_date"] = "2027-03-10", ["paid_by"] = new List<object?> { "Sponsor" }, ["misc"] = 30m,
            }, "t@school.org", "T Teacher", default);
            Assert.Null(id);
            Assert.Contains("before the start date", form.Fields["to_date"].Errors.Single());
            Assert.Single(form.Fields["sponsor_name"].Errors);          // a sponsor must be named
            Assert.Single(form.Fields["misc_description"].Errors);      // "be specific"
            Assert.Single(form.Fields["reason_a"].Errors);
        }
    }

    [Fact]
    public async Task TravelTemplate_RefusesToCostAnythingWithARateThatHasNotBeenSet()
    {
        await using (var db = Db())
        {
            (await db.Rates.SingleAsync(r => r.Key == "mileage")).Value = 0m;
            await db.SaveChangesAsync();
            var workflow = await db.Workflows.SingleAsync(w => w.Name == "Request for Work Related Travel");
            var (form, id) = await Service(db).SubmitFormAsync(workflow, new Dictionary<string, object?> { ["miles"] = 120m, ["claiming_meals"] = true }, "t@school.org", "T", default);
            Assert.Null(id);
            Assert.Contains("mileage rate has not been set", form.Fields["miles"].Errors.Single());
            Assert.Contains("enter the destination and travel dates", form.Fields["claiming_meals"].Errors.Single());   // meals come from GSA, by ZIP
        }
    }

    [Fact]
    public void TravelTemplate_OnARealSite_IsADraftWithEmptyTeams_AndNeedsNoHelpDesk()
    {
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection("DataSource=:memory:");
        connection.Open();
        using (var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options))
        {
            db.Database.EnsureCreated();
            SeedData.EnsureStarterWorkflows(db);                      // as on a real, new site: no example people or amounts
            var travel = db.Workflows.Single(w => w.Name == "Request for Work Related Travel");
            Assert.Null(travel.PublishedJson);                        // published by an admin once the teams have people
            Assert.Equal(5, travel.Id);                               // after the four existing starters
            Assert.Empty(DefinitionValidator.Validate(Json.ParseDefinition(travel.DraftJson)).Where(i => i.IsError));
            Assert.Equal(7, db.Teams.Count());
            Assert.Null(db.Workflows.Single(w => w.Name == "Field Trip Request").PublishedJson);   // waits for its Transportation team
            Assert.All(db.Teams.ToList(), t => Assert.Equal("", t.Members));
            // Only mileage is the district's to set; meals and hotels come from GSA, with GSA's standard rate kept as a fallback.
            Assert.Equal(new[] { ("gsa_standard_lodging", 110m), ("gsa_standard_meals", 68m), ("mileage", 0m) },
                db.Rates.OrderBy(r => r.Key).Select(r => new { r.Key, r.Value }).AsEnumerable().Select(r => (r.Key, r.Value)).ToArray());
        }

        var json = SeedData.Templates.Single(t => t.Name == "Travel").Json;
        Assert.False(Json.ParseDefinition(json).UsesHelpDesk());                                   // stays in house
        Assert.False(Json.ParseDefinition(SeedData.Templates.Single(t => t.Name == "FieldTrip").Json).UsesHelpDesk());
        Assert.True(Json.ParseDefinition(SeedData.Templates.Single(t => t.Name == "Purchase").Json).UsesHelpDesk());   // technology requests go to the help desk

        var def = Json.ParseDefinition(json);
        var sheet = def.Form.Fields.Single(f => f.Type == FieldTypes.Worksheet);
        sheet.Rows!.Add(new WorksheetRow { Description = "Again {miles} and {nowhere} and {documents}", Cost = "total" });
        // A task may not reuse a key the form or another step already has, or ask for a kind of field it cannot.
        var office = def.Flow.Nodes.Single(n => n.Id == "office");
        office.Fields!.Add(new FieldDef { Key = "total", Label = "Total again", Type = "currency" });
        office.Fields.Add(new FieldDef { Key = "who", Label = "Student", Type = FieldTypes.Student });
        def.Flow.Nodes.Single(n => n.Id == "reconcile").Fields!.Add(new FieldDef { Key = "office_po", Label = "PO", Type = "text" });
        var messages = string.Join("\n", DefinitionValidator.Validate(def).Where(i => i.IsError).Select(i => i.Message));
        Assert.Contains("'miles' is used more than once", messages);
        Assert.Contains("'nowhere', which is not a field", messages);
        Assert.Contains("'documents' cannot go inside a worksheet", messages);
        Assert.Contains("the key 'total' is already used", messages);
        Assert.Contains("the key 'office_po' is already used", messages);
        Assert.Contains("“Student” is a kind of field a task cannot ask for", messages);
    }

    // ---- who may see which students: location, district, all ---------------------------------

    private static StudentScopeService Scope(AppDbContext db) => new(db, new SampleStaffDirectory(),
        new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions()),
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            // The staff list writes districts short; the roster writes them in full.
            ["Students:Match:Districts:BCTS"] = "Bergen County Technical Schools", ["Students:Match:Districts:BCSS"] = "Bergen County Special Services",
        }).Build());

    [Fact]
    public async Task StudentAccess_ReachesOwnLocation_WholeDistrict_OrEverywhere()
    {
        await using var db = Db();
        db.Users.AddRange(
            new AppUser { Email = "teacher@example.org", Name = "Taylor Teacher", StudentAccess = true },                                    // Teterboro (BCTS)
            new AppUser { Email = "builder@example.org", Name = "Bailey Builder", StudentAccess = true, StudentScope = StudentScopes.District }, // BCSS
            new AppUser { Email = "admin@example.org", Name = "Avery Admin", StudentAccess = true, StudentScope = StudentScopes.All },
            new AppUser { Email = "principal@example.org", Name = "Pat Principal" });                                                         // no access
        db.Users.Add(new AppUser { Email = "nobody@example.org", Name = "Not On Staff List", StudentAccess = true });
        await db.SaveChangesAsync();
        var scope = Scope(db);
        var roster = new SampleStudentRoster();
        async Task<string[]> Sees(string email) =>
            (await roster.SearchAsync(new[] { "o" }, 15, await scope.FilterForAsync(email) ?? StudentFilter.Nobody, default))
            .Select(x => x.LastName).OrderBy(n => n).ToArray();
        // (the sample roster: Okafor at Teterboro and Okon at Paramus, both BCTS; Ruiz at Hackensack, BCSS)
        Assert.Equal(new[] { "Okafor" }, await Sees("teacher@example.org"));                 // own location only, not Okon at Paramus
        Assert.Empty(await Sees("builder@example.org"));                                     // whole BCSS district: Ruiz, who does not match "o"
        Assert.Equal(new[] { "Ruiz" }, (await roster.SearchAsync(new[] { "r" }, 15, (await scope.FilterForAsync("builder@example.org"))!, default)).Select(x => x.LastName).ToArray());
        Assert.Equal(new[] { "Okafor", "Okon" }, await Sees("admin@example.org"));            // all districts
        // A field limited to one district narrows in the search itself (before the limit), never past the person's access.
        var all = (await scope.FilterForAsync("admin@example.org"))!;
        Assert.Equal(new[] { "Ruiz" }, (await roster.SearchAsync(new[] { "r" }, 1, all, default, new[] { "Bergen County Special Services", "BCSS" })).Select(x => x.LastName).ToArray());
        Assert.Empty(await roster.SearchAsync(new[] { "o" }, 15, all, default, new[] { "BCSS" }));
        Assert.Empty(await roster.SearchAsync(new[] { "r" }, 15, (await scope.FilterForAsync("teacher@example.org"))!, default, new[] { "Bergen County Special Services" }));
        Assert.Null(await scope.FilterForAsync("principal@example.org"));                    // no access at all
        Assert.True((await scope.FilterForAsync("nobody@example.org"))!.IsEmpty);            // access, but not on the staff list: nobody

        // Submitting a student outside your reach is refused like an unknown one.
        var workflow = await StudentFormAsync();
        var pick = (string id) => new Dictionary<string, object?> { ["student"] = new Dictionary<string, object?> { ["id"] = id } };
        var (outside, none) = await Service(db, scope: scope).SubmitFormAsync(workflow, pick("20452"), "teacher@example.org", "Taylor Teacher", default);
        Assert.Null(none);
        Assert.Contains("was not found", outside.Fields["student"].Errors.Single());
        var (_, ok) = await Service(db, scope: scope).SubmitFormAsync(workflow, pick("20451"), "teacher@example.org", "Taylor Teacher", default);
        Assert.NotNull(ok);
    }

    [Fact]
    public void StudentOnARequest_IsSeenByThoseActingOnIt_TheRequester_OrAccessThatCoversIt()
    {
        var known = new Dictionary<string, SchoolFlow.Core.StudentInfo>
        {
            ["20452"] = new("20452", "Leo", "Okon", "Paramus", "11", "Culinary") { District = "Bergen County Technical Schools" },
        };
        var teterboro = new StudentFilter(false, new[] { "Teterboro" }, Array.Empty<string>());
        var bcts = new StudentFilter(false, Array.Empty<string>(), new[] { "Bergen County Technical Schools" });
        Assert.True(StudentVisibility.MaySee(actsOnIt: true, isRequester: false, filter: null, new[] { "20452" }, known));   // an approver, even without access
        Assert.False(StudentVisibility.MaySee(false, false, null, new[] { "20452" }, known));
        Assert.False(StudentVisibility.MaySee(false, false, teterboro, new[] { "20452" }, known));                       // another building
        Assert.True(StudentVisibility.MaySee(false, false, bcts, new[] { "20452" }, known));                             // the whole district
        Assert.True(StudentVisibility.MaySee(false, true, teterboro, new[] { "20452" }, known));                          // their own request
        Assert.False(StudentVisibility.MaySee(false, false, bcts, new[] { "99999" }, known));                             // not on the roster: cannot tell
    }
}
