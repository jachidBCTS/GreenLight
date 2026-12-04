using Microsoft.Extensions.Configuration;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using SchoolFlow.Core;
using SchoolFlow.Core.Expressions;
using SchoolFlow.Core.Forms;
using SchoolFlow.Core.Freshservice;
using SchoolFlow.Core.Workflows;
using SchoolFlow.Web.Data;
using SchoolFlow.Web.Services;

namespace SchoolFlow.Tests;

public sealed partial class RunServiceTests
{
    // ---- work related travel template ------------------------------------------------------

    private async Task<(int RunId, Dictionary<string, object?> Context)> SubmitTravelAsync(string district, Action<Dictionary<string, object?>> change)
    {
        await using var db = Db();
        var workflow = await db.Workflows.SingleAsync(w => w.Name == "Request for Work Related Travel");
        var dept = await db.Departments.SingleAsync(d => d.Name == "Science");
        var input = new Dictionary<string, object?>
        {
            // The browser sends the defaults it was given when the form opened (today, the person's name, "1 room").
            ["request_date"] = "2027-01-15", ["employee_name"] = "T Teacher", ["meal_day_people"] = 1m, ["lodging_rooms"] = 1m,
            ["claiming_meals"] = true, ["district"] = district,
            ["department"] = new Dictionary<string, object?> { ["id"] = (decimal)dept.Id, ["name"] = "Science" },
            ["event_title"] = "NJ Science Convention", ["location"] = "Princeton, NJ", ["dest_zip"] = "08540",
            ["from_date"] = "2027-03-12", ["to_date"] = "2027-03-12", ["from_time"] = "8:00 AM",   // a day trip: one first-day meal (queue #63)
            ["paid_by"] = new List<object?> { "BOE" }, ["reason_a"] = "New lab standards",
            ["mileage_rate"] = 99m, ["meal_day_rate"] = 999m,                 // a tampered browser cannot set a fixed rate
        };
        change(input);
        var (form, runId) = await Service(db).SubmitFormAsync(workflow, input, "t@school.org", "T Teacher", default);
        Assert.True(form.IsValid, string.Join(" | ", form.Fields.SelectMany(f => f.Value.Errors.Select(e => f.Key + ": " + e))));
        return (runId!.Value, form.Values);
    }

    private async Task ApproveInTurnAsync(int runId, params (string Step, string Approver)[] steps)
    {
        foreach (var (step, approver) in steps)
        {
            await using (var db = Db())
                Assert.Equal(step, (await db.ApprovalTasks.SingleAsync(t => t.RunId == runId && t.Status == ApprovalStatus.Pending)).Title);
            await DecideAsync(runId, approver);
        }
    }

    private static readonly (string Step, string Approver)[] TechApprovals =
    {
        ("Final approval — Science", "principal@example.org"), ("Central Office Administrator approval", "builder@example.org"),
        ("Business Administrator approval", "admin@example.org"), ("Superintendent approval", "principal@example.org"),
    };

    private async Task<(FormResult? Form, ActionResult Result)> DoTaskAsync(int runId, string email, Dictionary<string, object?> values, bool admin = false)
    {
        await using var db = Db();
        var task = await db.ApprovalTasks.SingleAsync(t => t.RunId == runId && t.Status == ApprovalStatus.Pending);
        return await Service(db).CompleteTaskAsync(task.Id, values, email, email, admin, default);
    }

    [Fact]
    public async Task TravelTemplate_RunsEntirelyInTheApp_FromApprovalsToReconciliation()
    {
        var (runId, values) = await SubmitTravelAsync("Bergen County Technical Schools", input =>
        {
            input["miles"] = 120m;                                             // x 0.47 = 56.40
            input["tolls"] = 12.5m;
            // Per staff member (queue #63): persons and rooms stay 1, and full meeting days come from the dates.
            input["from_date"] = "2027-03-10";                                 // three days
            input["meal_first_people"] = 3m; input["lodging_rooms"] = 2m;      // a tampered browser cannot change them
            input["meal_days"] = 9m; input["meal_day_people"] = 2m;
            input["lodging_nights"] = 2m; input["lodging_rate"] = 189m;        // x 1 room = 378.00
            input["registration"] = 250m;
        });
        Assert.Equal(0.47m, values["mileage_rate"]);
        Assert.Equal(56.40m, values["mileage_cost"]);
        Assert.Equal(3m, values["trip_days"]);                                 // Mar 10 to Mar 12, both days counted
        Assert.Equal(1m, values["meal_days"]);                                 // trip days - 2
        Assert.Equal((1m, 1m, 1m, 1m), ((decimal)values["meal_first_people"]!, (decimal)values["meal_day_people"]!, (decimal)values["meal_last_people"]!, (decimal)values["lodging_rooms"]!));
        Assert.Equal((44.25m, 59m, 44.25m), ((decimal)values["meal_first"]!, (decimal)values["meal_full"]!, (decimal)values["meal_last"]!));
        Assert.Equal(844.40m, values["total"]);

        await ApproveInTurnAsync(runId, TechApprovals);
        await using (var db = Db())
        {
            var run = await db.Runs.SingleAsync(r => r.Id == runId);
            Assert.Equal(RunStatus.WaitingTask, run.Status);
            Assert.Null(run.TicketId);                                         // nothing goes to the help desk
            var task = await db.ApprovalTasks.SingleAsync(t => t.RunId == runId && t.Status == ApprovalStatus.Pending);
            Assert.Equal((TaskKinds.Task, "Business office: budget, PO and Board approval"), (task.Kind, task.Title));
            Assert.Equal(new[] { "admin@example.org" }, task.AssigneeList.ToArray());   // the Technical Schools business office team
            Assert.Contains("needs Board of Education approval", task.Instructions);
            Assert.Contains(await db.Notifications.ToListAsync(), n => n.UserEmail == "admin@example.org" && n.Title.StartsWith("Task for you"));
            // A later change of rate does not alter what was submitted.
            (await db.Rates.SingleAsync(r => r.Key == "mileage")).Value = 0.70m;
            await db.SaveChangesAsync();
            Assert.Contains("\"mileage_cost\":56.4", run.ContextJson);
        }

        // It is a task, not an approval; only the team (or an admin, on the record) can do it; and it checks its fields.
        Assert.False((await ActAsync(runId, "admin@example.org", ApprovalAction.Approve)).Ok);
        Assert.False((await DoTaskAsync(runId, "t@school.org", new())).Result.Ok);
        var incomplete = await DoTaskAsync(runId, "admin@example.org", new() { ["office_po"] = "PO-7781" });
        Assert.False(incomplete.Result.Ok);
        Assert.Single(incomplete.Form!.Fields["board_decision"].Errors);       // $150 or more: the Board's decision is required
        Assert.Empty(incomplete.Form.Fields["office_budget"].Errors);         // the budget account only once travel is going ahead
        Assert.False(incomplete.Form.Fields["board_date"].Visible);
        var noBudget = await DoTaskAsync(runId, "admin@example.org", new() { ["board_decision"] = "Approved", ["board_date"] = "2027-02-20" });
        Assert.Single(noBudget.Form!.Fields["office_budget"].Errors);

        Assert.True((await DoTaskAsync(runId, "admin@example.org", new()
        {
            ["office_budget"] = "11-000-223", ["office_po"] = "PO-7781", ["board_decision"] = "Approved", ["board_date"] = "2027-02-20",
            ["total"] = 1m, ["approval"] = "x",                                // a task cannot overwrite anything but its own fields
        })).Result.Ok);

        string receiptId, reportId;
        await using (var db = Db())
        {
            var run = await db.Runs.SingleAsync(r => r.Id == runId);
            Assert.Equal(RunStatus.WaitingTask, run.Status);
            Assert.Contains("\"total\":844.4", run.ContextJson);
            Assert.Contains("\"board_date\":\"2027-02-20", run.ContextJson);
            var task = await db.ApprovalTasks.SingleAsync(t => t.RunId == runId && t.Status == ApprovalStatus.Pending);
            Assert.Equal("After the trip: actual costs and receipts", task.Title);
            Assert.Equal(new[] { "t@school.org" }, task.AssigneeList.ToArray());   // back to the employee
            Assert.Equal(0, task.RemindDays);
            var approved = await db.Notifications.SingleAsync(n => n.UserEmail == "t@school.org" && n.Title.StartsWith("Travel approved:"));
            Assert.Contains("PO-7781", approved.Body);

            // The employee uploads receipts and the report while doing the task.
            var receipt = new Attachment { PublicId = "rc1", StoredName = "rc1.bin", FileName = "hotel.pdf", Size = 1200, WorkflowId = run.WorkflowId, OwnerEmail = "t@school.org", CreatedAt = DateTime.UtcNow };
            var report = new Attachment { PublicId = "pd1", StoredName = "pd1.bin", FileName = "pd-report.docx", Size = 900, WorkflowId = run.WorkflowId, OwnerEmail = "t@school.org", CreatedAt = DateTime.UtcNow };
            db.Attachments.AddRange(receipt, report);
            await db.SaveChangesAsync();
            (receiptId, reportId) = (receipt.PublicId, report.PublicId);
        }
        object File(string id) => new List<object?> { new Dictionary<string, object?> { ["id"] = id } };
        var noReport = await DoTaskAsync(runId, "t@school.org", new() { ["actual_total"] = 812.4m, ["receipts"] = File(receiptId) });
        Assert.Single(noReport.Form!.Fields["pd_report"].Errors);
        Assert.True((await DoTaskAsync(runId, "t@school.org", new() { ["actual_total"] = 812.4m, ["receipts"] = File(receiptId), ["pd_report"] = File(reportId) })).Result.Ok);

        await using (var db = Db())
        {
            Assert.All(await db.Attachments.Where(a => a.PublicId == receiptId || a.PublicId == reportId).ToListAsync(), a => Assert.Equal(runId, a.RunId));
            var task = await db.ApprovalTasks.SingleAsync(t => t.RunId == runId && t.Status == ApprovalStatus.Pending);
            Assert.Equal("Business office: reconcile travel costs", task.Title);
            Assert.Contains("Actual: $812.40", task.Instructions);
        }
        Assert.True((await DoTaskAsync(runId, "admin@example.org", new() { ["reimbursement"] = 812.4m })).Result.Ok);

        await using var done = Db();
        var finished = await done.Runs.SingleAsync(r => r.Id == runId);
        await new DefinitionStore().FillAsync(done, finished);
        Assert.Equal(RunStatus.Completed, finished.Status);
        Assert.Contains(await done.Notifications.Where(n => n.UserEmail == "t@school.org").ToListAsync(), n => n.Title.StartsWith("Travel reconciled"));
        Assert.Equal(3, await done.ApprovalTasks.CountAsync(t => t.RunId == runId && t.Kind == TaskKinds.Task && t.Status == ApprovalStatus.Done));
        var csv = RequestExport.ToCsv(new[] { finished });
        Assert.Contains("\"PO # issued\"", csv.Split('\n')[0]);            // what tasks collected is exported too
        Assert.Contains("\"PO-7781\"", csv);
        Assert.Contains("\"hotel.pdf\"", csv);
    }

    [Fact]
    public async Task TravelTemplate_BoardNotApproved_EndsTheRequest()
    {
        var (runId, _) = await SubmitTravelAsync("Bergen County Technical Schools", input => input["registration"] = 400m);
        await ApproveInTurnAsync(runId, TechApprovals);
        Assert.True((await DoTaskAsync(runId, "admin@example.org", new() { ["office_budget"] = "11-000-223", ["board_decision"] = "Not approved", ["office_notes"] = "Over the annual limit." })).Result.Ok);
        await using var done = Db();
        Assert.Equal(RunStatus.Rejected, (await done.Runs.SingleAsync(r => r.Id == runId)).Status);
        var mine = await done.Notifications.Where(n => n.UserEmail == "t@school.org").ToListAsync();
        Assert.Contains(mine, n => n.Title.StartsWith("Travel not approved") && n.Body.Contains("Over the annual limit."));
        Assert.DoesNotContain(mine, n => n.Title.StartsWith("Travel approved:"));
    }

    [Fact]
    public async Task Teams_AreResolvedWhenAStepIsReached_AndAnEmptyOrMissingTeamStopsTheRequest()
    {
        await using (var db = Db())
        {
            (await db.Teams.SingleAsync(t => t.Name == "Superintendent")).Members = ApprovalTask.Pack(new[] { "super@school.org", "deputy@school.org" });
            (await db.Teams.SingleAsync(t => t.Name == "Business Administrator")).Members = "";
            await db.SaveChangesAsync();
        }
        var (runId, _) = await SubmitTravelAsync("Bergen County Technical Schools", input => input["registration"] = 40m);
        await ApproveInTurnAsync(runId, TechApprovals[0], TechApprovals[1]);
        await using (var db = Db())
        {
            var run = await db.Runs.SingleAsync(r => r.Id == runId);
            Assert.Equal(RunStatus.Failed, run.Status);
            Assert.Contains("the team “Business Administrator” has nobody in it yet", run.Error);
            (await db.Teams.SingleAsync(t => t.Name == "Business Administrator")).Members = ApprovalTask.Pack(new[] { "admin@example.org" });
            await db.SaveChangesAsync();
        }
        var engine = new WorkflowEngine(new SimulatedFreshserviceClient())
        {
            Teams = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase) { ["Front Office"] = new[] { "A@school.org", "b@school.org" } },
        };
        Assert.Equal(new[] { "a@school.org", "b@school.org", "c@school.org" }, engine.ResolvePeople("[front office], c@school.org; b@school.org", "Step").ToArray());
        Assert.Contains("no team called “Nobody”", Assert.Throws<SchoolFlow.Core.Expressions.ExpressionException>(() => engine.ResolvePeople("[Nobody]", "Step")).Message);
    }

    [Fact]
    public async Task FieldTrip_WithABus_IsBookedByTheTransportationTeam_InTheApp()
    {
        int runId;
        await using (var db = Db())
        {
            var workflow = await db.Workflows.SingleAsync(w => w.Name == "Field Trip Request");
            var dept = await db.Departments.SingleAsync(d => d.Name == "Science");
            var input = TripInput("Science", dept.Id, null);
            input["bus_needed"] = true;
            input["bus_cost"] = 450m;
            var (form, id) = await Service(db).SubmitFormAsync(workflow, input, "t@school.org", "T Teacher", default);
            Assert.True(form.IsValid);
            runId = id!.Value;
        }
        await DecideAsync(runId, "principal@example.org");
        await using (var db = Db())
        {
            Assert.Equal(RunStatus.WaitingTask, (await db.Runs.SingleAsync(r => r.Id == runId)).Status);
            var task = await db.ApprovalTasks.SingleAsync(t => t.RunId == runId && t.Status == ApprovalStatus.Pending);
            Assert.Equal(("Transportation: book the bus", TaskKinds.Task), (task.Title, task.Kind));
            Assert.Equal(new[] { "admin@example.org" }, task.AssigneeList.ToArray());
            Assert.Contains("Students: 40, chaperones: 4", task.Instructions);
            var opened = await Service(db).EvaluateTaskAsync(task.Id, new Dictionary<string, object?>(), "admin@example.org", false, applyDefaults: true, default);
            Assert.Equal(450m, opened!.Values["bus_final_cost"]);   // starts from the quote on the request
        }
        Assert.False((await DoTaskAsync(runId, "admin@example.org", new() { ["bus_company"] = "Coach USA" })).Result.Ok);   // pick-up time is required
        Assert.True((await DoTaskAsync(runId, "admin@example.org", new() { ["bus_company"] = "Coach USA", ["pickup_time"] = "7:45 AM", ["bus_confirmation"] = "C-118" })).Result.Ok);

        await using var done = Db();
        Assert.Equal(RunStatus.Completed, (await done.Runs.SingleAsync(r => r.Id == runId)).Status);
        var told = await done.Notifications.SingleAsync(n => n.UserEmail == "t@school.org" && n.Title.StartsWith("Your trip to"));
        Assert.Contains("Your bus is booked with Coach USA, picking up at 07:45 (confirmation C-118).", told.Body);
        Assert.Empty(_freshservice.Calls);
    }

    [Fact]
    public async Task AfterTheTrip_IsDueThreeWeeksAfterReturning_AndTheBusinessOfficeIsToldIfItIsLate()
    {
        var (runId, _) = await SubmitTravelAsync("Bergen County Technical Schools", input => input["registration"] = 40m);   // under $150: no Board
        await ApproveInTurnAsync(runId, TechApprovals);
        Assert.True((await DoTaskAsync(runId, "admin@example.org", new() { ["office_budget"] = "11-000-223" })).Result.Ok);
        await using (var db = Db())
        {
            var task = await db.ApprovalTasks.SingleAsync(t => t.RunId == runId && t.Status == ApprovalStatus.Pending);
            Assert.Equal("After the trip: actual costs and receipts", task.Title);
            Assert.Equal(new DateTime(2027, 4, 2), task.DueOn);                // returned Mar 12 + 21 days
            Assert.Equal(new[] { "admin@example.org" }, task.DueNotifyList.ToArray());   // that district's business office
            Assert.Contains("Complete this by Friday, Apr 2, 2027", task.Instructions);
        }
        async Task<int> At(int month, int day) { await using var db = Db(); return (await Service(db).FollowUpApprovalsAsync(new DateTime(2027, month, day, 15, 0, 0, DateTimeKind.Utc), default)).Reminded; }
        async Task<List<Notification>> Sent() { await using var db = Db(); return await db.Notifications.Where(n => n.Title.Contains("After the trip")).OrderBy(n => n.Id).ToListAsync(); }

        Assert.Equal(0, await At(3, 25));                                      // well before: nothing
        Assert.Equal(1, await At(3, 30));                                      // 3 days before: a heads-up to the employee only
        Assert.Equal(0, await At(3, 31));                                      // once
        var soon = Assert.Single(await Sent());
        Assert.Equal(("t@school.org", "Due Apr 2: After the trip: actual costs and receipts"), (soon.UserEmail, soon.Title.Split(" — ")[0]));

        Assert.Equal(1, await At(4, 2));                                       // the due date: overdue
        var overdue = (await Sent()).Skip(1).ToList();
        Assert.Equal(new[] { "t@school.org", "admin@example.org" }, overdue.Select(n => n.UserEmail).ToArray());
        Assert.All(overdue, n => Assert.StartsWith("Overdue:", n.Title));
        Assert.Contains("waiting for t@school.org", overdue[1].Body);
        Assert.Equal(0, await At(4, 9));                                       // told once, not every hour
        await using var check = Db();
        Assert.Contains(await check.RunEvents.Where(e => e.RunId == runId).ToListAsync(), e => e.Message.Contains("overdue (was due Apr 2, 2027)"));
    }

    [Fact]
    public async Task WithDistrictDomainsSet_AnApproverEmailField_MustBeADistrictAddress()
    {
        var domains = new DomainPolicy(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Auth:AllowedDomains:0"] = "school.org" }).Build());
        await using var db = Db();
        var service = new RunService(db, _freshservice, new NotificationService(db, new EmailSettings(Config), Config), Files(db),
            new SchoolCalendar(db, new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions())),
            NullLogger<RunService>.Instance, domains);
        var workflow = await db.Workflows.SingleAsync(w => w.Name == "Technology Purchase Request");

        var outside = PurchaseInput(600);
        outside["approver_email"] = "boss@gmail.com";
        var (form, id) = await service.SubmitFormAsync(workflow, outside, "t@school.org", "T Teacher", default);
        Assert.Null(id);
        Assert.Contains("use a district address (@school.org)", form.Fields["approver_email"].Errors.Single());

        var small = PurchaseInput(100);                       // under $500 the field is hidden and not used, so it is not checked
        small["approver_email"] = "boss@gmail.com";
        Assert.NotNull((await service.SubmitFormAsync(workflow, small, "t@school.org", "T Teacher", default)).RunId);
        Assert.NotNull((await service.SubmitFormAsync(workflow, PurchaseInput(600), "t@school.org", "T Teacher", default)).RunId);   // boss@school.org
        Assert.Contains("approver_email", DistrictAddresses.KeysChoosingPeople(Json.ParseDefinition(workflow.PublishedJson!)));

        // Notification steps may still email outside addresses (asked for); approvers and assignees may not.
        var engine = new WorkflowEngine(new SimulatedFreshserviceClient()) { AllowedDomains = new[] { "school.org" } };
        Assert.Equal(new[] { "vendor@acme.com" }, engine.ResolvePeople("vendor@acme.com", "Tell the vendor").ToArray());
        Assert.Contains("'vendor@acme.com' is not a district address",
            Assert.Throws<SchoolFlow.Core.Expressions.ExpressionException>(() => engine.ResolveActingPeople("lead@school.org, vendor@acme.com", "Approval")).Message);
    }

    [Fact]
    public async Task TeamCheck_ReadsOnlyTheWhoSettings_SoBracketsInMessagesAreFine()
    {
        await using var db = Db();
        var def = Json.ParseDefinition(SeedData.Templates.Single(t => t.Name == "Travel").Json);
        def.Flow.Nodes.Single(n => n.Id == "tell").Config["subject"] = "[Action needed] Travel approved: {{event_title}}";
        def.Flow.Nodes.Single(n => n.Id == "tell").Config["message"] = "Paid by {{JOIN(paid_by, ', ')}}. [See the request]";
        def.Flow.Nodes.Single(n => n.Id == "board_ok").Config["expression"] = "IN(board_decision, [\"Approved\"]) || total < 150";
        Assert.Empty(await TeamCheck.IssuesAsync(db, def));
        def.Flow.Nodes.Single(n => n.Id == "tell").Config["to"] = "{{submitter.email}}, [Payroll]";   // a "who" setting: checked
        Assert.Contains(await TeamCheck.IssuesAsync(db, def), i => i.Message.Contains("no team called “Payroll”"));
    }

    [Fact]
    public async Task OverdueNotice_LetsItsRecipientsOpenTheRequest()
    {
        var runId = await SubmitTripAsync("Science");
        await using var db = Db();
        var task = await db.ApprovalTasks.SingleAsync(t => t.RunId == runId);
        task.DueNotify = ApprovalTask.Pack(new[] { "office@school.org" });
        await db.SaveChangesAsync();
        var run = await db.Runs.AsNoTracking().SingleAsync(r => r.Id == runId);
        var office = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(new[] { new System.Security.Claims.Claim("preferred_username", "office@school.org"), new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Email, "office@school.org") }, "test"));
        Assert.False(await new AccessService(db).CanViewRunAsync(office, run));    // not before they have been told
        task.OverdueSentAt = DateTime.UtcNow;
        await db.SaveChangesAsync();
        Assert.True(await new AccessService(db).CanViewRunAsync(office, run));
    }

    [Fact]
    public async Task Publishing_IsRefused_WhileATeamAStepNamesIsMissingOrEmpty()
    {
        await using var db = Db();
        (await db.Teams.SingleAsync(t => t.Name == "Superintendent")).Members = "";
        await db.SaveChangesAsync();
        var def = Json.ParseDefinition(SeedData.Templates.Single(t => t.Name == "Travel").Json);
        def.Flow.Nodes.Single(n => n.Id == "business").Config["approvers"] = "[Business Administrator], [Nobody Here]";
        var issues = await TeamCheck.IssuesAsync(db, def);
        Assert.All(issues, i => Assert.True(i.IsError));
        Assert.Equal(new[] { "business", "superintendent" }, issues.Select(i => i.Target).OrderBy(t => t).ToArray());
        Assert.Contains(issues, i => i.Message.Contains("no team called “Nobody Here”"));
        Assert.Contains(issues, i => i.Message.Contains("the team “Superintendent” has nobody in it yet"));
        Assert.Empty(await TeamCheck.IssuesAsync(db, Json.ParseDefinition(SeedData.Templates.Single(t => t.Name == "Purchase").Json)));   // names no team
    }

    [Fact]
    public async Task TeamCheck_AlsoReadsTheFormsWhenFinishedEmailList()
    {
        await using var db = Db();
        var def = Json.ParseDefinition(SeedData.Templates.Single(t => t.Name == "Purchase").Json);
        def.Form.NotifyWhenDone = "office@school.org, [Nobody Here]";
        var issue = Assert.Single(await TeamCheck.IssuesAsync(db, def));
        Assert.Equal(("form", (string?)null), (issue.Area, issue.Target));
        Assert.Contains("no team called “Nobody Here”", issue.Message);
        Assert.Equal(new[] { "Nobody Here" }, WorkflowEngine.TeamsNamedBy(def).ToArray());
    }
}
