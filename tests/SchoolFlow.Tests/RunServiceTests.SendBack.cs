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
    // ---- send back, resubmit, withdraw, discussion ------------------------------------------

    private async Task<ActionResult> ActAsync(int runId, string email, ApprovalAction action, string? comment = null, bool admin = false)
    {
        await using var db = Db();
        var task = await db.ApprovalTasks.SingleAsync(t => t.RunId == runId && t.Status == ApprovalStatus.Pending);
        return await Service(db).DecideAsync(task.Id, email, email, admin, action, comment, default);
    }

    // ---- resubmitting after a send-back: route, chain and files are worked out again ------------

    [Fact]
    public async Task Resubmitted_UnderTheApprovalAmount_TakesTheNewRoute_InsteadOfFailing()
    {
        var runId = await SubmitPurchaseAsync(600);                       // $500 or more: needs the approver it names
        Assert.True((await ActAsync(runId, "boss@school.org", ApprovalAction.Return, "Can you find a cheaper one?")).Ok);
        await using (var db = Db())
        {
            var workflow = await db.Workflows.SingleAsync(w => w.Name == "Technology Purchase Request");
            var input = PurchaseInput(300);
            input.Remove("approver_email");                                // hidden now: the form no longer asks for it
            var (form, result) = await Service(db).ResubmitAsync(runId, input, "t@school.org", "T Teacher", default);
            Assert.True(result.Ok, result.Error);
        }
        await using var check = Db();
        var run = await check.Runs.SingleAsync(r => r.Id == runId);
        Assert.Equal(RunStatus.WaitingTicket, run.Status);                 // straight to the purchasing ticket, as a $300 order would
        Assert.Null(run.Error);
        Assert.Equal(0, await check.ApprovalTasks.CountAsync(t => t.RunId == runId && t.Status == ApprovalStatus.Pending));
        Assert.Contains(await check.RunEvents.Where(e => e.RunId == runId).ToListAsync(), e => e.Message.Contains("route has been worked out again"));
    }

    [Fact]
    public async Task Resubmitted_WithANewTitle_UpdatesRunTitleForLaterSteps()
    {
        var runId = await SubmitPurchaseAsync(600);
        Assert.True((await ActAsync(runId, "boss@school.org", ApprovalAction.Return, "Rename it")).Ok);
        await using (var db = Db())
        {
            var input = PurchaseInput(600);
            input[WorkflowRun.TitleKey] = "Laptops for room 12";
            Assert.True((await Service(db).ResubmitAsync(runId, input, "t@school.org", "T Teacher", default)).Result.Ok);
        }
        await using var check = Db();
        var run = await check.Runs.SingleAsync(r => r.Id == runId);
        Assert.Equal("Laptops for room 12", run.Title);
        Assert.Contains("\"title\":\"Laptops for room 12\"", run.ContextJson);   // {{run.title}} reads the new title
    }

    [Fact]
    public async Task Resubmitted_WithADifferentDepartmentOrChain_RebuildsTheChain()
    {
        var chain = new Dictionary<string, object?>
        {
            ["steps"] = new List<object?> { new Dictionary<string, object?> { ["name"] = "Team leader", ["approvers"] = new List<object?> { "lead@school.org" } } },
        };
        var runId = await SubmitTripAsync("Science", chain);
        await DecideAsync(runId, "lead@school.org");
        Assert.True((await ActAsync(runId, "principal@example.org", ApprovalAction.Return, "This is a maths trip")).Ok);
        async Task Resubmit(string department, object? withChain)
        {
            await using var db = Db();
            var input = TripInput(department, (await db.Departments.SingleAsync(d => d.Name == department)).Id, withChain);
            Assert.True((await Service(db).ResubmitAsync(runId, input, "t@school.org", "T Teacher", default)).Result.Ok);
        }

        // Same first step, new department: the team leader's approval stands; the new department's head decides.
        await Resubmit("Mathematics", chain);
        await using (var db = Db())
        {
            var task = await db.ApprovalTasks.SingleAsync(t => t.RunId == runId && t.Status == ApprovalStatus.Pending);
            Assert.Equal(("Final approval — Mathematics", "Step 2 of 2", ApprovalRules.All), (task.Title, task.Position, task.Rule));
            Assert.Equal(new[] { "admin@example.org", "principal@example.org" }, task.AssigneeList.OrderBy(a => a).ToArray());
        }
        Assert.True((await ActAsync(runId, "principal@example.org", ApprovalAction.Return, "Add the nurse first")).Ok);

        // A different first step: the chain starts again, so the new approver is asked first.
        var nurse = new Dictionary<string, object?>
        {
            ["steps"] = new List<object?> { new Dictionary<string, object?> { ["name"] = "Nurse", ["approvers"] = new List<object?> { "nurse@school.org" } } },
        };
        await Resubmit("Mathematics", nurse);
        await using var check = Db();
        var first = await check.ApprovalTasks.SingleAsync(t => t.RunId == runId && t.Status == ApprovalStatus.Pending);
        Assert.Equal(("Nurse", "Step 1 of 2"), (first.Title, first.Position));
        Assert.Contains(await check.RunEvents.Where(e => e.RunId == runId).ToListAsync(), e => e.Message.Contains("starts again from the first step"));
    }

    [Fact]
    public async Task Resubmitted_WithoutAFile_DeletesThatFile()
    {
        string kept, dropped;
        int runId;
        Directory.CreateDirectory(_uploads);
        await using (var db = Db())
        {
            var workflow = await db.Workflows.SingleAsync(w => w.Name == "Technology Purchase Request");
            foreach (var (fileId, file) in new[] { ("keep1", "quote-a.pdf"), ("drop1", "wrong.pdf") })
            {
                db.Attachments.Add(new Attachment { PublicId = fileId, StoredName = fileId + ".bin", FileName = file, Size = 10, WorkflowId = workflow.Id, OwnerEmail = "t@school.org", CreatedAt = DateTime.UtcNow });
                await File.WriteAllTextAsync(Path.Combine(_uploads, fileId + ".bin"), "x");
            }
            await db.SaveChangesAsync();
            var input = PurchaseInput(600);
            input["quotes"] = new List<object?> { new Dictionary<string, object?> { ["id"] = "keep1" }, new Dictionary<string, object?> { ["id"] = "drop1" } };
            var (form, id) = await Service(db).SubmitFormAsync(workflow, input, "t@school.org", "T Teacher", default);
            Assert.True(form.IsValid);
            runId = id!.Value;
            (kept, dropped) = ("keep1", "drop1");
        }
        Assert.True((await ActAsync(runId, "boss@school.org", ApprovalAction.Return, "Wrong quote attached")).Ok);
        await using (var db = Db())
        {
            var input = PurchaseInput(600);
            input["quotes"] = new List<object?> { new Dictionary<string, object?> { ["id"] = kept } };
            Assert.True((await Service(db).ResubmitAsync(runId, input, "t@school.org", "T Teacher", default)).Result.Ok);
        }
        await using var check = Db();
        Assert.Equal(new[] { kept }, await check.Attachments.Where(a => a.RunId == runId).Select(a => a.PublicId).ToArrayAsync());
        Assert.False(File.Exists(Path.Combine(_uploads, dropped + ".bin")));
        Assert.True(File.Exists(Path.Combine(_uploads, kept + ".bin")));
        Assert.Contains(await check.RunEvents.Where(e => e.RunId == runId).ToListAsync(), e => e.Message.Contains("Removed 1 file taken off the request: wrong.pdf"));
    }

    [Fact]
    public async Task FollowUp_IsNotCrowdedOut_ByItemsThatHaveHadAllTheirReminders()
    {
        var runId = await SubmitTripAsync("Science");
        await using (var db = Db())
        {
            // 700 old items that will never be reminded again, ahead of one that is due.
            for (var i = 0; i < 700; i++)
                db.ApprovalTasks.Add(new ApprovalTask { RunId = runId, NodeId = "old" + i, Title = "Old", Assignees = ApprovalTask.Pack(new[] { "x@school.org" }),
                    RemindDays = 2, ReminderCount = 5, CreatedAt = DateTime.UtcNow.AddDays(-90) });
            await db.SaveChangesAsync();
        }
        // Put the live item after the 700 old ones, as the newest pending item would be.
        await using (var db = Db())
        {
            var real = await db.ApprovalTasks.SingleAsync(t => t.RunId == runId && t.NodeId == "signoff");
            db.ApprovalTasks.Remove(real);
            await db.SaveChangesAsync();
            db.ApprovalTasks.Add(new ApprovalTask { RunId = runId, NodeId = "signoff", Title = real.Title, Assignees = real.Assignees, RemindDays = 2, CreatedAt = DateTime.UtcNow.AddDays(-14) });
            await db.SaveChangesAsync();
        }
        await using var check = Db();
        var (reminded, _) = await Service(check).FollowUpApprovalsAsync(DateTime.UtcNow, default);
        Assert.Equal(1, reminded);
        Assert.Contains(await check.Notifications.ToListAsync(), n => n.UserEmail == "principal@example.org" && n.Title.StartsWith("Reminder"));
    }

    [Fact]
    public async Task SentBack_ThenResubmitted_ReturnsToTheSameStep_KeepingEarlierApprovals()
    {
        var chain = new Dictionary<string, object?>
        {
            ["steps"] = new List<object?> { new Dictionary<string, object?> { ["name"] = "Team leader", ["approvers"] = new List<object?> { "lead@school.org" } } },
        };
        var runId = await SubmitTripAsync("Science", chain);
        await DecideAsync(runId, "lead@school.org");                                         // step 1 approved

        Assert.False((await ActAsync(runId, "principal@example.org", ApprovalAction.Return)).Ok);   // must say what to change
        Assert.True((await ActAsync(runId, "principal@example.org", ApprovalAction.Return, "Need 5 chaperones")).Ok);
        await using (var db = Db())
        {
            Assert.Equal(RunStatus.ChangesRequested, (await db.Runs.SingleAsync()).Status);
            Assert.Equal(0, await db.ApprovalTasks.CountAsync(t => t.Status == ApprovalStatus.Pending));
            var note = await db.Notifications.Where(n => n.UserEmail == "t@school.org").OrderBy(n => n.Id).LastAsync();
            Assert.StartsWith("Changes needed", note.Title);
            Assert.Contains("Need 5 chaperones", note.Body);

            // Only the requester can resubmit, and the answers are validated again.
            var input = TripInput("Science", (await db.Departments.SingleAsync(d => d.Name == "Science")).Id, chain);
            Assert.False((await Service(db).ResubmitAsync(runId, input, "other@school.org", "Other", default)).Result.Ok);
            input["chaperones"] = 1m;                                                        // breaks the 1-per-10 rule
            var invalid = await Service(db).ResubmitAsync(runId, input, "t@school.org", "T Teacher", default);
            Assert.False(invalid.Result.Ok);
            Assert.Contains("every 10 students", invalid.Form!.Fields["chaperones"].Errors.Single());
            Assert.Equal(RunStatus.ChangesRequested, (await db.Runs.AsNoTracking().SingleAsync()).Status);
        }
        await using (var db = Db())
        {
            var input = TripInput("Science", (await db.Departments.SingleAsync(d => d.Name == "Science")).Id, chain);
            input["chaperones"] = 5m;
            Assert.True((await Service(db).ResubmitAsync(runId, input, "t@school.org", "T Teacher", default)).Result.Ok);
        }
        await using (var db = Db())
        {
            var run = await db.Runs.SingleAsync();
            Assert.Equal(RunStatus.WaitingApproval, run.Status);
            Assert.Contains("\"chaperones\":5", run.ContextJson);
            var task = await db.ApprovalTasks.SingleAsync(t => t.Status == ApprovalStatus.Pending);
            Assert.Equal("Final approval — Science", task.Title);                            // back at the step that asked, not the start
            Assert.Equal("Step 2 of 2", task.Position);
            Assert.Equal(1, await db.ApprovalTasks.CountAsync(t => t.Status == ApprovalStatus.Approved));   // the team leader is not asked again
            Assert.Equal(1, await db.ApprovalTasks.CountAsync(t => t.Status == ApprovalStatus.Returned));
            Assert.Contains(await db.RunEvents.ToListAsync(), e => e.Message.Contains("Resubmitted with changes"));
            Assert.False((await Service(db).ResubmitAsync(runId, new(), "t@school.org", "T", default)).Result.Ok);   // nothing to resubmit now
        }
        await DecideAsync(runId, "principal@example.org");
        await using var done = Db();
        Assert.Equal(RunStatus.Completed, (await done.Runs.SingleAsync()).Status);
    }

    [Fact]
    public async Task Requester_CanWithdraw_WhileWaiting_ButNotOnceItHasMovedOn()
    {
        var waiting = await SubmitTripAsync("Science");
        var finished = await SubmitTripAsync("Science");
        await DecideAsync(finished, "principal@example.org");
        await using var db = Db();
        Assert.False((await Service(db).WithdrawAsync(waiting, "nosy@school.org", "Nosy", default)).Ok);     // not theirs
        Assert.False((await Service(db).WithdrawAsync(finished, "t@school.org", "T", default)).Ok);          // already approved
        Assert.True((await Service(db).WithdrawAsync(waiting, "t@school.org", "T Teacher", default)).Ok);
        Assert.False((await Service(db).WithdrawAsync(waiting, "t@school.org", "T Teacher", default)).Ok);   // already withdrawn

        await using var check = Db();
        Assert.Equal(RunStatus.Cancelled, (await check.Runs.SingleAsync(r => r.Id == waiting)).Status);
        Assert.Equal(ApprovalStatus.Cancelled, (await check.ApprovalTasks.SingleAsync(t => t.RunId == waiting)).Status);
        Assert.Contains(await check.Notifications.Where(n => n.UserEmail == "principal@example.org").ToListAsync(), n => n.Title.StartsWith("Withdrawn"));
        Assert.Contains(await check.RunEvents.Where(e => e.RunId == waiting).ToListAsync(), e => e.Message == "Withdrawn by T Teacher.");
    }

    [Fact]
    public async Task Discussion_NotifiesTheOtherPeopleInvolved_NotTheAuthor()
    {
        var runId = await SubmitTripAsync("Science");
        await using var db = Db();
        var run = await db.Runs.AsNoTracking().SingleAsync();
        var before = await db.Notifications.CountAsync();
        Assert.False((await Service(db).CommentAsync(run, "principal@example.org", "Pat", "   ", default)).Ok);
        Assert.True((await Service(db).CommentAsync(run, "principal@example.org", "Pat", "Which bus company?", default)).Ok);
        Assert.True((await Service(db).CommentAsync(run, "t@school.org", "T Teacher", "Coach USA", default)).Ok);

        var added = await db.Notifications.OrderBy(n => n.Id).Skip(before).ToListAsync();
        Assert.Equal(new[] { "t@school.org", "principal@example.org" }, added.Select(n => n.UserEmail).ToArray());
        Assert.Contains("Which bus company?", added[0].Body);
        Assert.Equal(2, await db.RunComments.CountAsync(c => c.RunId == runId));
    }
}
