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
    // ---- Dec 2 batch: assigned signature lines (#49), "complete" emails and sharing (#50), PDFs (#51) ----

    private async Task<Workflow> AddWorkflowAsync(WorkflowDefinition def, string name)
    {
        await using var db = Db();
        var json = Json.Serialize(def);
        var workflow = new Workflow { Name = name, DraftJson = json, PublishedJson = json, PublishedVersion = 1, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
        db.Workflows.Add(workflow);
        await db.SaveChangesAsync();
        return workflow;
    }

    [Fact]
    public async Task ApproverSignatureLine_IsLockedForTheRequester_AndSignedByApproving()
    {
        var def = new WorkflowDefinition
        {
            Form = { Fields =
            {
                new FieldDef { Key = "item", Label = "Item", Type = FieldTypes.Text, Required = true },
                new FieldDef { Key = "principal_sig", Label = "Principal signature", Type = FieldTypes.Signature, Required = true },
            } },
            Flow =
            {
                Nodes =
                {
                    new NodeDef { Id = "start", Type = NodeTypes.Start },
                    new NodeDef { Id = "ok", Type = NodeTypes.Approval, Label = "Principal", Config = { ["approvers"] = "boss@school.org", [ApproverSignatures.ConfigKey] = "principal_sig" } },
                    new NodeDef { Id = "end", Type = NodeTypes.End },
                },
                Edges = { new EdgeDef { From = "start", To = "ok" }, new EdgeDef { From = "ok", Port = "approved", To = "end" }, new EdgeDef { From = "ok", Port = "rejected", To = "end" } },
            },
        };
        Assert.DoesNotContain(DefinitionValidator.Validate(def), i => i.IsError && i.Message.Contains("Approver signs"));
        var workflow = await AddWorkflowAsync(def, "Signed by the principal");
        int picture, runId;
        await using (var db = Db())
        {
            var image = new SignatureImage { OwnerEmail = "boss@school.org", Data = SignatureTests.Png(600, 200), Width = 600, Height = 200, CreatedAt = DateTime.UtcNow };
            db.SignatureImages.Add(image);
            db.Users.Add(new AppUser { Email = "boss@school.org", Name = "Boss Person", LastSeenAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
            picture = image.Id;
            (await db.Users.SingleAsync(u => u.Email == "boss@school.org")).SignatureImageId = picture;
            await db.SaveChangesAsync();
            // The requester cannot fill in the principal's line (and it is not required of them).
            var (form, id) = await Service(db).SubmitFormAsync(workflow, new Dictionary<string, object?> { ["item"] = "Bus", ["principal_sig"] = "T Teacher" }, "t@school.org", "T Teacher", default);
            Assert.True(form.IsValid, string.Join(" | ", form.Fields.SelectMany(f => f.Value.Errors)));
            runId = id!.Value;
            var context = Json.ToValues((await db.Runs.SingleAsync(r => r.Id == runId)).ContextJson);
            Assert.True(Values.IsBlank(context.GetValueOrDefault("principal_sig")));
        }
        await using (var db = Db())
        {
            var task = await db.ApprovalTasks.SingleAsync(t => t.RunId == runId);
            var result = await Service(db).DecideAsync(task.Id, "boss@school.org", "Boss Person", false, true, null, default);
            Assert.True(result.Ok, result.Error);
        }
        await using (var check = Db())
        {
            var run = await check.Runs.SingleAsync(r => r.Id == runId);
            Assert.Equal(RunStatus.Completed, run.Status);
            var context = Json.ToValues(run.ContextJson);
            Assert.Equal("Boss Person", Values.ToText(context["principal_sig"]));
            Assert.Equal(picture, Signatures.PictureFor(context, "principal_sig"));
            Assert.Contains(await check.RunEvents.Where(e => e.RunId == runId).Select(e => e.Message).ToListAsync(), m => m.Contains("“Principal signature” signed by Boss Person"));
        }
    }

    [Fact]
    public async Task ChainFinalApprover_SignsTheLineForThatPosition()
    {
        long science;
        await using (var db = Db()) science = (await db.Departments.SingleAsync(d => d.Name == "Science")).Id;
        var def = new WorkflowDefinition
        {
            Form = { Fields = { new FieldDef { Key = "head_sig", Label = "Head signature", Type = FieldTypes.Signature, Required = true } } },
            Flow =
            {
                Nodes =
                {
                    new NodeDef { Id = "start", Type = NodeTypes.Start },
                    new NodeDef { Id = "chain", Type = NodeTypes.ApprovalChain, Label = "Approvals",
                        Config = { ["departmentSource"] = "fixed", ["departmentId"] = science.ToString(), [ApproverSignatures.ChainKey(ApproverSignatures.Final)] = "head_sig" } },
                    new NodeDef { Id = "end", Type = NodeTypes.End },
                },
                Edges = { new EdgeDef { From = "start", To = "chain" }, new EdgeDef { From = "chain", Port = "approved", To = "end" }, new EdgeDef { From = "chain", Port = "rejected", To = "end" } },
            },
        };
        Assert.DoesNotContain(DefinitionValidator.Validate(def), i => i.IsError);
        var workflow = await AddWorkflowAsync(def, "Chain signed");
        int runId;
        await using (var db = Db())
        {
            var (form, id) = await Service(db).SubmitFormAsync(workflow, new Dictionary<string, object?> { ["head_sig"] = "T Teacher" }, "t@school.org", "T Teacher", default);
            Assert.True(form.IsValid, string.Join(" | ", form.Fields.SelectMany(f => f.Value.Errors)));
            runId = id!.Value;
            Assert.True(Values.IsBlank(Json.ToValues((await db.Runs.SingleAsync(r => r.Id == runId)).ContextJson).GetValueOrDefault("head_sig")));
        }
        await using (var db = Db())
        {
            var task = await db.ApprovalTasks.SingleAsync(t => t.RunId == runId);
            var approver = task.AssigneeList.First();
            var ok = await Service(db).DecideAsync(task.Id, approver, "Pat Principal", false, true, null, default);
            Assert.True(ok.Ok, ok.Error);
        }
        await using var check = Db();
        var context = Json.ToValues((await check.Runs.SingleAsync(r => r.Id == runId)).ContextJson);
        Assert.Equal("Pat Principal", Values.ToText(context["head_sig"]));
        Assert.NotNull(ApproverSignatures.SignedAt(context, "head_sig"));
    }

    [Fact]
    public async Task FinishedRequest_EmailsTheFormsList_SharesIt_AndQueuesItsPdf()
    {
        var def = new WorkflowDefinition
        {
            Form =
            {
                Fields = { new FieldDef { Key = "item", Label = "Item", Type = FieldTypes.Text } },
                NotifyWhenDone = "office@school.org, t@school.org",
                SavePdfFolder = @"\\imageserver\ingest\Greenlight",
                SavePdfName = "{form} {id} {requester}",
            },
            Flow = { Nodes = { new NodeDef { Id = "start", Type = NodeTypes.Start }, new NodeDef { Id = "end", Type = NodeTypes.End } }, Edges = { new EdgeDef { From = "start", To = "end" } } },
        };
        Assert.DoesNotContain(DefinitionValidator.Validate(def), i => i.IsError);
        var workflow = await AddWorkflowAsync(def, "Done right away");
        int runId;
        await using (var db = Db())
        {
            var (form, id) = await Service(db).SubmitFormAsync(workflow, new Dictionary<string, object?> { ["item"] = "Chairs" }, "t@school.org", "T Teacher", default);
            Assert.True(form.IsValid);
            runId = id!.Value;
        }
        await using var check = Db();
        var run = await check.Runs.SingleAsync(r => r.Id == runId);
        Assert.Equal(RunStatus.Completed, run.Status);
        Assert.Contains(";office@school.org;", run.SharedWith);
        Assert.DoesNotContain("t@school.org", run.SharedWith);          // the requester has their own email and access
        var office = await check.Notifications.Where(n => n.UserEmail == "office@school.org").ToListAsync();
        Assert.Single(office);
        Assert.StartsWith("Complete: ", office[0].Title);
        Assert.Equal($"/Requests/Detail/{runId}", office[0].Link);
        Assert.Single(await check.Notifications.Where(n => n.UserEmail == "t@school.org" && n.Title.StartsWith("Completed")).ToListAsync());
        var access = new AccessService(check);
        var officePerson = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(new[] { new System.Security.Claims.Claim("preferred_username", "office@school.org") }, "test"));
        var stranger = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(new[] { new System.Security.Claims.Claim("preferred_username", "stranger@school.org") }, "test"));
        Assert.True(await access.CanViewRunAsync(officePerson, run));
        Assert.False(await access.CanManageRunAsync(officePerson, run));
        Assert.False(await access.CanViewRunAsync(stranger, run));
        var pdf = await check.PdfExports.SingleAsync(x => x.RunId == runId);
        Assert.Equal(PdfExportStatus.Pending, pdf.Status);
        Assert.Equal(@"\\imageserver\ingest\Greenlight", pdf.Folder);
        Assert.Equal($"Done right away {runId} T Teacher.pdf", pdf.FileName);
    }

    [Fact]
    public async Task EmailALink_SharesAFinishedRequest_WithDistrictAddressesOnly()
    {
        var def = new WorkflowDefinition
        {
            Form = { Fields = { new FieldDef { Key = "item", Label = "Item", Type = FieldTypes.Text } } },
            Flow = { Nodes = { new NodeDef { Id = "start", Type = NodeTypes.Start }, new NodeDef { Id = "end", Type = NodeTypes.End } }, Edges = { new EdgeDef { From = "start", To = "end" } } },
        };
        var workflow = await AddWorkflowAsync(def, "Shareable");
        int runId;
        await using (var db = Db())
            runId = (await Service(db).SubmitFormAsync(workflow, new Dictionary<string, object?> { ["item"] = "Desk" }, "t@school.org", "T Teacher", default)).RunId!.Value;
        var domains = new[] { "school.org" };
        await using (var db = Db())
        {
            var outside = await Service(db).ShareLinkAsync(runId, "t@school.org", "T Teacher", "friend@gmail.com", null, domains, default);
            Assert.False(outside.Ok);
            var tooMany = await Service(db).ShareLinkAsync(runId, "t@school.org", "T Teacher", string.Join(",", Enumerable.Range(1, 11).Select(i => $"p{i}@school.org")), null, domains, default);
            Assert.False(tooMany.Ok);
        }
        await using (var db = Db())
        {
            var ok = await Service(db).ShareLinkAsync(runId, "t@school.org", "T Teacher", "a@school.org; B@school.org", "For your files", domains, default);
            Assert.True(ok.Ok, ok.Error);
        }
        await using var check = Db();
        var run = await check.Runs.SingleAsync(r => r.Id == runId);
        Assert.Contains(";a@school.org;", run.SharedWith);
        Assert.Contains(";b@school.org;", run.SharedWith);
        Assert.Equal(2, await check.Notifications.CountAsync(n => n.Title.StartsWith("Shared with you")));
        Assert.Contains(await check.AuditEntries.ToListAsync(), a => a.Action == "request.link-emailed");
    }

    // ---- Nov 29 batch: test requests (queue #28), go live (#31) ------------------------------

    private async Task<int> SubmitTestPurchaseAsync(decimal price, Action<Workflow>? change = null)
    {
        await using var db = Db();
        var workflow = await db.Workflows.SingleAsync(w => w.Name == "Technology Purchase Request");
        change?.Invoke(workflow);
        var (form, runId) = await Service(db).SubmitFormAsync(workflow, PurchaseInput(price), "t@school.org", "T Teacher", default, test: true);
        Assert.True(form.IsValid, string.Join(" | ", form.Fields.SelectMany(f => f.Value.Errors.Select(e => f.Key + ": " + e))));
        return runId!.Value;
    }

    [Fact]
    public async Task TestRequest_AsksOnlyTheTester_AndNeverTouchesFreshservice()
    {
        var runId = await SubmitTestPurchaseAsync(900);
        int taskId;
        await using (var db = Db())
        {
            var run = await db.Runs.SingleAsync(r => r.Id == runId);
            Assert.True(run.IsTest);
            Assert.Null(run.DepartmentId);              // never in a department approver's list
            var task = await db.ApprovalTasks.SingleAsync();
            taskId = task.Id;
            Assert.True(task.IsAssignedTo("t@school.org"));
            Assert.False(task.IsAssignedTo("boss@school.org"));
            Assert.Contains(await db.RunEvents.Where(e => e.RunId == runId).Select(e => e.Message).ToListAsync(),
                m => m.Contains("would ask boss@school.org") && m.Contains("asked of you instead"));
            // Nobody but the tester hears about it, and what they get says it is a test.
            var notes = await db.Notifications.ToListAsync();
            Assert.NotEmpty(notes);
            Assert.All(notes, n => Assert.Equal("t@school.org", n.UserEmail));
            Assert.All(notes, n => Assert.StartsWith("[Test] ", n.Title));

            var forward = await Service(db).ForwardAsync(taskId, "t@school.org", "T Teacher", false, false, "someone@school.org", null, null, default);
            Assert.False(forward.Ok);
        }
        await using (var db = Db())
        {
            var ok = await Service(db).DecideAsync(taskId, "t@school.org", "T Teacher", false, true, null, default);
            Assert.True(ok.Ok, ok.Error);
        }
        await using (var db = Db())
        {
            var run = await db.Runs.SingleAsync(r => r.Id == runId);
            Assert.Equal(RunStatus.WaitingTicket, run.Status);    // the ticket step ran, against the simulator
            Assert.Empty(_freshservice.Calls);                    // ...not the site's Freshservice
            // A real ticket event with the same number does not move a test request on.
            var outcome = await Service(db).HandleTicketEventAsync(Json.ToValues($"{{\"ticket\":{{\"id\":\"INC-{run.WaitingTicketId}\",\"status\":4}}}}"), default);
            Assert.Equal(RunStatus.WaitingTicket, (await db.Runs.AsNoTracking().SingleAsync(r => r.Id == runId)).Status);
        }
    }

    [Fact]
    public async Task TestRequest_RunsTheDraft_EvenWhenNotPublished()
    {
        var runId = await SubmitTestPurchaseAsync(300, w =>
        {
            w.DraftJson = w.PublishedJson!;
            w.PublishedJson = null; // never published: only a test can run it
        });
        await using var db = Db();
        var run = await db.Runs.SingleAsync(r => r.Id == runId);
        Assert.True(run.IsTest);
        Assert.Equal(RunStatus.WaitingTicket, run.Status);
    }

    [Fact]
    public async Task Retention_DeletesTestRequestsAfterSevenDays_AndNothingElse()
    {
        var oldTest = await SubmitTestPurchaseAsync(300);
        var newTest = await SubmitTestPurchaseAsync(300);
        var real = await SubmitPurchaseAsync(300);
        var now = DateTime.UtcNow;
        await using (var db = Db())
        {
            foreach (var r in await db.Runs.Where(r => r.Id == oldTest || r.Id == real).ToListAsync()) r.CreatedAt = now.AddDays(-8);
            await db.SaveChangesAsync();
            var result = await new RetentionService(db, Files(db), Config).PurgeAsync(now, default);
            Assert.Equal(1, result.TestRequests);
            Assert.Equal(0, result.Requests);
        }
        await using (var db = Db())
        {
            Assert.Equal(new[] { newTest, real }.OrderBy(i => i), (await db.Runs.Select(r => r.Id).ToListAsync()).OrderBy(i => i));
            Assert.Contains(await db.AuditEntries.ToListAsync(), a => a.Action == "retention.tests");
        }
    }

    [Fact]
    public async Task GoLive_ClearsTestData_Once_AndKeepsTheSetUp()
    {
        await SubmitPurchaseAsync(900);
        await SubmitTestPurchaseAsync(900);
        int workflows;
        await using (var db = Db())
        {
            workflows = await db.Workflows.CountAsync();
            db.ApprovalChains.Add(new ApprovalChainTemplate { Name = "Mine", OwnerEmail = "t@school.org", UpdatedAt = DateTime.UtcNow });
            db.ApprovalChains.Add(new ApprovalChainTemplate { Name = "Shared", OwnerEmail = "", UpdatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
            var goLive = new GoLiveService(db, new RetentionService(db, Files(db), Config), Files(db));
            Assert.False((await goLive.StatusAsync()).IsLive);

            var wrongWord = await goLive.GoLiveAsync("admin@school.org", "Admin", new GoLiveService.Choices(true, true, true, true), "go", default);
            Assert.False(wrongWord.Ok);
            Assert.Equal(2, await db.Runs.CountAsync());

            var done = await goLive.GoLiveAsync("admin@school.org", "Admin", new GoLiveService.Choices(true, true, true, false), "go live", default);
            Assert.True(done.Ok, done.Message);
        }
        await using (var db = Db())
        {
            Assert.Equal(0, await db.Runs.CountAsync());
            Assert.Equal(0, await db.ApprovalTasks.CountAsync());
            Assert.Equal(0, await db.Notifications.CountAsync());
            Assert.Equal(workflows, await db.Workflows.CountAsync());
            Assert.Equal(new[] { "Shared" }, await db.ApprovalChains.Select(c => c.Name).ToListAsync());
            Assert.Contains(await db.AuditEntries.ToListAsync(), a => a.Action == "site.live");
            var goLive = new GoLiveService(db, new RetentionService(db, Files(db), Config), Files(db));
            Assert.True((await goLive.StatusAsync()).IsLive);
            // One way only: the clear-out cannot be used again.
            var again = await goLive.GoLiveAsync("admin@school.org", "Admin", new GoLiveService.Choices(true, false, false, false), "GO LIVE", default);
            Assert.False(again.Ok);
        }
    }

    private static System.Security.Claims.ClaimsPrincipal Signed(string email, string role = Roles.Staff) =>
        new(new System.Security.Claims.ClaimsIdentity(new[]
        {
            new System.Security.Claims.Claim("preferred_username", email),
            new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Role, role),
        }, "test", "name", System.Security.Claims.ClaimTypes.Role));

    [Fact]
    public async Task TestRequest_IsHiddenFromOtherAdmins_AndOnlyTheTesterCanAct()
    {
        var runId = await SubmitTestPurchaseAsync(900);
        await using (var db = Db())
        {
            var run = await db.Runs.SingleAsync(r => r.Id == runId);
            var access = new AccessService(db);
            Assert.True(await access.CanViewRunAsync(Signed("t@school.org"), run));
            Assert.True(await access.CanManageRunAsync(Signed("t@school.org"), run));
            Assert.False(await access.CanViewRunAsync(Signed("admin@school.org", Roles.Admin), run));
            Assert.False(await access.CanManageRunAsync(Signed("admin@school.org", Roles.Admin), run));

            var taskId = (await db.ApprovalTasks.SingleAsync(t => t.RunId == runId)).Id;
            var byAdmin = await Service(db).DecideAsync(taskId, "admin@school.org", "Admin", true, true, null, default);
            Assert.False(byAdmin.Ok);
        }
        await using (var db = Db())
            Assert.Equal(RunStatus.WaitingApproval, (await db.Runs.SingleAsync(r => r.Id == runId)).Status);
    }

    [Fact]
    public async Task GoLive_KeepingRequests_KeepsSignaturePicturesTheyUse()
    {
        await using (var db = Db())
        {
            db.SignatureImages.Add(new SignatureImage { OwnerEmail = "t@school.org", Data = new byte[] { 1 }, CreatedAt = DateTime.UtcNow, UsedAt = DateTime.UtcNow });
            db.SignatureImages.Add(new SignatureImage { OwnerEmail = "t@school.org", Data = new byte[] { 2 }, CreatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
            var goLive = new GoLiveService(db, new RetentionService(db, Files(db), Config), Files(db));
            var done = await goLive.GoLiveAsync("admin@school.org", "Admin", new GoLiveService.Choices(false, true, false, false), "go live", default);
            Assert.True(done.Ok, done.Message);
        }
        await using (var db = Db())
            Assert.Equal(new byte[] { 1 }, (await db.SignatureImages.SingleAsync()).Data);
    }
}
