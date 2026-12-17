using Microsoft.EntityFrameworkCore;
using SchoolFlow.Core;
using SchoolFlow.Core.Workflows;
using SchoolFlow.Web.Data;
using SchoolFlow.Web.Services;

namespace SchoolFlow.Tests;

/// <summary>Queue #97: the person at a step corrects some of the requester's answers.</summary>
public sealed partial class RunServiceTests
{
    /// <summary>The starter purchase form, with its approval step allowed to correct these answers.</summary>
    private async Task<WorkflowDefinition> PurchaseDefinitionAsync()
    {
        await using var db = Db();
        return Json.ParseDefinition((await db.Workflows.SingleAsync(w => w.Name == "Technology Purchase Request")).PublishedJson!);
    }

    private async Task<int> SubmitCorrectablePurchaseAsync(string editFields, decimal price = 600)
    {
        var def = await PurchaseDefinitionAsync();
        def.Flow.Nodes.Single(n => n.Id == "approval").Config[AnswerCorrections.ConfigKey] = editFields;
        Assert.Empty(DefinitionValidator.Validate(def).Where(i => i.Severity == "error"));
        var workflow = await AddWorkflowAsync("Correctable purchase " + Guid.NewGuid().ToString("N")[..6], def);
        await using var db = Db();
        var (form, runId) = await Service(db).SubmitFormAsync(workflow, PurchaseInput(price), "t@school.org", "T Teacher", default);
        Assert.True(form.IsValid);
        return runId!.Value;
    }

    private async Task<ActionResult> CorrectAsync(int runId, string email, Dictionary<string, object?> input, string? note = null, bool admin = false)
    {
        await using var db = Db();
        var task = await db.ApprovalTasks.SingleAsync(t => t.RunId == runId && t.Status == ApprovalStatus.Pending);
        return (await Service(db).CorrectAnswersAsync(task.Id, input, note, email, email, admin, default)).Result;
    }

    [Fact]
    public async Task Correction_ChangesOnlyTheStepsAnswers_KeepsTheStep_AndTellsTheRequester()
    {
        var runId = await SubmitCorrectablePurchaseAsync("justification,needed_by");
        var result = await CorrectAsync(runId, "boss@school.org", new Dictionary<string, object?>
        {
            ["justification"] = "Old one broke in room 12",
            ["approver_email"] = "someone.else@school.org",   // not one this step may correct: ignored
        }, note: "Added the room");
        Assert.True(result.Ok, result.Error);

        await using var check = Db();
        var run = await check.Runs.SingleAsync(r => r.Id == runId);
        Assert.Equal(RunStatus.WaitingApproval, run.Status);
        var context = Json.ToValues(run.ContextJson);
        Assert.Equal("Old one broke in room 12", context["justification"]);
        Assert.Equal("boss@school.org", context["approver_email"]);
        Assert.Equal("Old one broke", ((Dictionary<string, object?>)context["_previous"]!)["justification"]);
        Assert.Equal(1, await check.ApprovalTasks.CountAsync(t => t.RunId == runId && t.Status == ApprovalStatus.Pending));
        var events = await check.RunEvents.Where(e => e.RunId == runId).ToListAsync();
        Assert.True(events.Any(e => e.Message.StartsWith("Answers corrected by boss@school.org") && e.Message.Contains("adjusted: Justification") && e.Message.Contains("Added the room")), string.Join(" | ", events.Select(e => e.Message)));
        Assert.Contains(await check.Notifications.Where(n => n.UserEmail == "t@school.org").ToListAsync(), n => n.Title.StartsWith("Answers corrected"));
        Assert.Contains(await check.AuditEntries.ToListAsync(), a => a.Action == "answers.corrected");
    }

    [Fact]
    public async Task Correction_UpdatesTheAutomaticTitle()
    {
        // Queue #128: a corrected answer used in the automatic title changes the title too.
        var def = await PurchaseDefinitionAsync();
        def.Flow.Nodes.Single(n => n.Id == "approval").Config[AnswerCorrections.ConfigKey] = "justification";
        def.Form.TitlePattern = "{{title}}: {{justification}}";
        var workflow = await AddWorkflowAsync("Titled purchase " + Guid.NewGuid().ToString("N")[..6], def);
        int runId;
        await using (var db = Db())
        {
            var (form, id) = await Service(db).SubmitFormAsync(workflow, PurchaseInput(600), "t@school.org", "T Teacher", default);
            Assert.True(form.IsValid);
            runId = id!.Value;
        }
        await using (var db = Db())
            Assert.Equal("Projector: Old one broke", (await db.Runs.SingleAsync(r => r.Id == runId)).Title);

        Assert.True((await CorrectAsync(runId, "boss@school.org", new Dictionary<string, object?> { ["justification"] = "Lamp failed" })).Ok);
        await using var check = Db();
        var run = await check.Runs.SingleAsync(r => r.Id == runId);
        Assert.Equal("Projector: Lamp failed", run.Title);
        Assert.Equal("Projector: Lamp failed", ((Dictionary<string, object?>)Json.ToValues(run.ContextJson)["run"]!)["title"]);
    }

    [Fact]
    public async Task Correction_OnlyByThePersonAtTheStep_AndOnlyWhenTheStepAllowsIt()
    {
        var runId = await SubmitCorrectablePurchaseAsync("justification");
        var input = new Dictionary<string, object?> { ["justification"] = "Changed" };
        Assert.False((await CorrectAsync(runId, "nosy@school.org", input)).Ok);
        Assert.False((await CorrectAsync(runId, "t@school.org", input)).Ok);          // not the requester either
        Assert.False((await CorrectAsync(runId, "boss@school.org", new Dictionary<string, object?> { ["justification"] = "Old one broke" })).Ok); // nothing changed

        var plain = await SubmitPurchaseAsync(600);                                             // the starter form: no correcting
        Assert.False((await CorrectAsync(plain, "boss@school.org", input)).Ok);
    }

    [Fact]
    public async Task Correction_ThatDecidesTheRouteOrTheApprover_MustBeSentBackInstead()
    {
        var runId = await SubmitCorrectablePurchaseAsync(AnswerCorrections.All);
        // approver_email names this step's approver.
        var result = await CorrectAsync(runId, "boss@school.org", new Dictionary<string, object?> { ["approver_email"] = "other@school.org" });
        Assert.False(result.Ok);
        Assert.Contains("Send back", result.Error);
        // The items make the total, which the condition before this step reads.
        var cheaper = PurchaseInput(550)["items"];
        result = await CorrectAsync(runId, "boss@school.org", new Dictionary<string, object?> { ["items"] = cheaper });
        Assert.False(result.Ok);
        Assert.Contains("decides who approves", result.Error);

        await using var check = Db();
        Assert.Contains("\"approver_email\":\"boss@school.org\"", (await check.Runs.SingleAsync(r => r.Id == runId)).ContextJson);
    }

    [Fact]
    public async Task Correction_Setting_IsChecked_AndLimitedToAnswersThatCanBeCorrected()
    {
        var def = await PurchaseDefinitionAsync();
        var approval = def.Flow.Nodes.Single(n => n.Id == "approval");
        approval.Config[AnswerCorrections.ConfigKey] = "total,missing_field";
        var issues = DefinitionValidator.Validate(def).Where(i => i.Severity == "error").Select(i => i.Message).ToList();
        Assert.Contains(issues, m => m.Contains("cannot be corrected"));
        Assert.Contains(issues, m => m.Contains("'missing_field', which is not a field"));

        approval.Config[AnswerCorrections.ConfigKey] = AnswerCorrections.All;
        var keys = AnswerCorrections.Fields(def, approval).Select(f => f.Key).ToList();
        Assert.Contains("justification", keys);
        Assert.DoesNotContain("total", keys);                                                  // worked out
        Assert.Empty(AnswerCorrections.Fields(def, def.Flow.Nodes.Single(n => n.Type == NodeTypes.Start)));
    }
}
