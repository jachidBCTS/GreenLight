using SchoolFlow.Core;
using SchoolFlow.Web.Data;
using SchoolFlow.Web.Pages.Admin;
using SchoolFlow.Web.Services;

namespace SchoolFlow.Tests;

/// <summary>Fixes from the full code audit (Dec 20, 2026).</summary>
public sealed partial class RunServiceTests
{
    [Fact]
    public async Task Waiting_on_me_skips_a_step_the_person_I_stand_in_for_already_approved()
    {
        // Queue #141: the home page, Approvals and the menu badge follow the request page's rules.
        await using (var db = Db())
        {
            var workflow = new Workflow { Name = "Trips" };
            db.Workflows.Add(workflow);
            await db.SaveChangesAsync();
            var run = new WorkflowRun { WorkflowId = workflow.Id, WorkflowName = "Trips", Status = "WaitingApproval", SubmitterEmail = "t@school.org", CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
            db.Runs.Add(run);
            db.Delegations.Add(new Delegation { FromEmail = "principal@school.org", ToEmail = "deputy@school.org", StartsOn = DateTime.Today.AddDays(-1), EndsOn = DateTime.Today.AddDays(1) });
            await db.SaveChangesAsync();
            ApprovalTask Step(string title, string approvedBy)
            {
                var t = new ApprovalTask { RunId = run.Id, NodeId = title, Title = title, Rule = "all", Assignees = ApprovalTask.Pack(new[] { "principal@school.org", "nurse@school.org" }),
                    ApprovedBy = approvedBy, StandIns = ";deputy@school.org=principal@school.org;", CreatedAt = DateTime.UtcNow };
                t.RebuildExtra();
                return t;
            }
            db.ApprovalTasks.AddRange(Step("Done", ApprovalTask.Pack(new[] { "principal@school.org" })), Step("Open", ""));
            await db.SaveChangesAsync();
        }
        await using var check = Db();
        Assert.Equal(new[] { "Open" }, (await StandIns.WaitingOnAsync(check, "deputy@school.org")).Select(t => t.Title));
        Assert.Equal(new[] { "Open" }, (await StandIns.WaitingOnAsync(check, "principal@school.org")).Select(t => t.Title));
        Assert.Equal(2, (await StandIns.WaitingOnAsync(check, "nurse@school.org")).Count);
        Assert.Empty(await StandIns.WaitingOnAsync(check, ""));
    }

    [Fact]
    public void Removing_a_rate_matches_its_whole_name()
    {
        // Queue #154: rate "meal" is not in use just because a form reads rates.meal_extra.
        WorkflowDefinition Reading(string formula) => new() { Form = { Fields = { new FieldDef { Key = "x", Label = "X", Type = FieldTypes.Calculated, Formula = formula } } } };
        Assert.False(RatesModel.UsesRate(Reading("rates.meal_extra * 2"), "meal"));
        Assert.True(RatesModel.UsesRate(Reading("rates.meal_extra * 2"), "meal_extra"));
        Assert.True(RatesModel.UsesRate(Reading("days * RATES.Meal"), "meal"));
        Assert.False(RatesModel.UsesRate(Reading("days * 10"), "meal"));
    }
}
