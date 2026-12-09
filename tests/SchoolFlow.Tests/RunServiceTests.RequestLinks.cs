using Microsoft.EntityFrameworkCore;
using SchoolFlow.Core;
using SchoolFlow.Core.Expressions;
using SchoolFlow.Core.Forms;
using SchoolFlow.Core.Workflows;
using SchoolFlow.Web.Data;
using SchoolFlow.Web.Services;

namespace SchoolFlow.Tests;

/// <summary>Queue #107 (owner, Dec 8, 2026): "Earlier request" fields.</summary>
public sealed partial class RunServiceTests
{
    private static WorkflowDefinition BusForm(string status = "") => new()
    {
        Form = new FormDefinition
        {
            Fields = new List<FieldDef>
            {
                new() { Key = "trip", Label = "Your trip", Type = FieldTypes.Request, Required = true, Link = new LinkSettings { Workflows = new() { "field trip request" }, Status = status } },
                new() { Key = "destination", Label = "Destination", Type = FieldTypes.Text },
                new() { Key = "trip_date", Label = "Day", Type = FieldTypes.Date },
                new() { Key = "where", Label = "Where", Type = FieldTypes.Calculated, Formula = "trip.destination & \" (#\" & trip._id & \")\"" },
            },
        },
        Flow = new FlowDefinition
        {
            Nodes = new() { new NodeDef { Id = "s", Type = NodeTypes.Start }, new NodeDef { Id = "e", Type = NodeTypes.End } },
            Edges = new() { new EdgeDef { From = "s", Port = "next", To = "e" } },
        },
    };

    private RequestLinkService Links(AppDbContext db) => new(db, new DefinitionStore(), new AccessService(db));

    [Fact]
    public async Task EarlierRequest_ListsOnlyMyRequests_ChecksThePickOnTheServer_AndKeepsItsAnswers()
    {
        var mine = await SubmitTripAsync("Science");
        var theirs = await SubmitTripAsync("Science", email: "other@school.org");
        var bus = await AddWorkflowAsync("Bus Request", BusForm());

        await using (var db = Db())
        {
            var link = BusForm().Form.Fields[0].Link!;
            var choices = (await Links(db).ChoicesAsync(link, "t@school.org", false, null, default)).Select(r => r.Id).ToList();
            Assert.Equal(new[] { mine }, choices);
            // The principal is asked on both, so both are theirs to pick (newest first).
            Assert.Equal(new[] { theirs, mine }, (await Links(db).ChoicesAsync(link, "principal@example.org", false, null, default)).Select(r => r.Id));
            Assert.Empty(await Links(db).ChoicesAsync(new LinkSettings { Workflows = new() { "field trip request" }, Status = LinkSettings.Done }, "t@school.org", false, null, default));
            Assert.Single(await Links(db).ChoicesAsync(new LinkSettings { Workflows = new() { "field trip request" }, Status = LinkSettings.Open }, "t@school.org", false, null, default));

            // Someone else's request is refused, whatever the browser sends.
            var (refused, none) = await Service(db).SubmitFormAsync(bus, new() { ["trip"] = (decimal)theirs }, "t@school.org", "T Teacher", default);
            Assert.Null(none);
            Assert.NotEmpty(refused.Fields["trip"].Errors);
            var (faked, none2) = await Service(db).SubmitFormAsync(bus, new() { ["trip"] = new Dictionary<string, object?> { ["_id"] = (decimal)theirs, ["destination"] = "Fake" } }, "t@school.org", "T", default);
            Assert.Null(none2);

            // Picking it fills in the answers with the same field names.
            var picked = await Links(db).PickableAsync(BusForm().Form.Fields[0], mine, "t@school.org", false, null, default);
            Assert.NotNull(picked);
            var fill = RequestLinks.Fill(BusForm().Form, picked!.Value.Def.Form, RequestLinkService.Linked(picked.Value.Run, picked.Value.Def).Answers);
            Assert.Equal("Science Museum", fill["destination"]);
            Assert.True(fill.ContainsKey("trip_date"));
            Assert.False(fill.ContainsKey("where"));   // worked out, never filled in
        }

        int busRun;
        await using (var db = Db())
        {
            var (form, runId) = await Service(db).SubmitFormAsync(bus, new() { ["trip"] = (decimal)mine, ["destination"] = "Changed by me" }, "t@school.org", "T Teacher", default);
            Assert.True(form.IsValid, string.Join(" | ", form.Fields.SelectMany(f => f.Value.Errors)));
            Assert.Equal($"Science Museum (#{mine})", form.Values["where"]);   // formulas read the earlier request's answers
            busRun = runId!.Value;
        }
        await using (var db = Db())
        {
            var run = await db.Runs.SingleAsync(r => r.Id == busRun);
            Assert.Equal($";{mine};", run.LinksTo);
            var stored = (Dictionary<string, object?>)Json.ToValues(run.ContextJson)["trip"]!;
            Assert.Equal("Science Museum", stored["destination"]);
            Assert.Equal("Field Trip Request", stored["_workflow"]);
            Assert.Equal("Changed by me", Json.ToValues(run.ContextJson)["destination"]);

            // "Linked requests" on the trip: the requester may open the bus request; the other teacher sees only its number.
            var forMe = await Links(db).LinkedFromAsync(Person7("t@school.org"), await db.Runs.SingleAsync(r => r.Id == mine), default);
            Assert.True(Assert.Single(forMe).CanOpen);
            var shown = await Links(db).ShowAsync(Person7("other@school.org"), new[] { busRun }, default);
            Assert.False(shown[busRun].CanOpen);
            Assert.Equal($"Request #{busRun}", shown[busRun].Text);
        }
    }

    [Fact]
    public async Task EarlierRequest_CancelledAndTestRequests_AreNotOffered_AndTheCheckerNeedsAWorkflow()
    {
        var cancelled = await SubmitTripAsync("Science");
        await using (var db = Db())
        {
            Assert.True((await Service(db).WithdrawAsync(cancelled, "t@school.org", "T Teacher", default)).Ok);
            var test = await SubmitTripAsync("Science");
            (await db.Runs.SingleAsync(r => r.Id == test)).IsTest = true;
            await db.SaveChangesAsync();
            var link = BusForm().Form.Fields[0].Link!;
            Assert.Empty(await Links(db).ChoicesAsync(link, "t@school.org", false, null, default));
            Assert.Single(await Links(db).ChoicesAsync(link, "t@school.org", true, null, default));   // testing the form: own test requests too

            Assert.Contains(DefinitionValidator.Validate(new WorkflowDefinition { Form = new FormDefinition { Fields = new() { new FieldDef { Key = "x", Label = "X", Type = FieldTypes.Request } } } }),
                i => i.IsError && i.Message.Contains("choose the workflow"));
            var renamed = BusForm();
            renamed.Form.Fields[0].Link!.Workflows = new() { "No Such Form" };
            Assert.Contains(await LinkCheck.IssuesAsync(db, renamed), i => i.IsError && i.Message.Contains("No Such Form"));
            Assert.Empty(await LinkCheck.IssuesAsync(db, BusForm()));
        }
    }
}
