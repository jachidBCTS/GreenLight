using Microsoft.EntityFrameworkCore;
using SchoolFlow.Core;
using SchoolFlow.Core.Forms;
using SchoolFlow.Core.Workflows;
using SchoolFlow.Web.Data;
using SchoolFlow.Web.Services;

namespace SchoolFlow.Tests;

public sealed partial class RunServiceTests
{
    // ---- queue #122: automatic request title -------------------------------------------------

    [Fact]
    public async Task TitlePattern_MakesTheTitle_AndIgnoresATypedOne_OnSubmitAndResubmit()
    {
        await using (var db = Db())
        {
            var workflow = await db.Workflows.SingleAsync(w => w.Name == "Technology Purchase Request");
            var def = Json.ParseDefinition(workflow.PublishedJson!);
            def.Form.TitlePattern = "{{title}} for {{department.name}} - {{INITIALS(submitter.name)}}";
            workflow.PublishedJson = System.Text.Json.JsonSerializer.Serialize(def, Json.Options);
            await db.SaveChangesAsync();
        }
        int runId;
        await using (var db = Db())
        {
            var workflow = await db.Workflows.SingleAsync(w => w.Name == "Technology Purchase Request");
            var input = PurchaseInput(600);
            input[WorkflowRun.TitleKey] = "Typed title";
            var (form, id) = await Service(db).SubmitFormAsync(workflow, input, "t@school.org", "Terry Teacher", default);
            Assert.True(form.IsValid);
            runId = id!.Value;
        }
        await using (var db = Db())
            Assert.Equal("Projector for Mathematics - T.T.", (await db.Runs.SingleAsync(r => r.Id == runId)).Title);

        Assert.True((await ActAsync(runId, "boss@school.org", ApprovalAction.Return, "Other item")).Ok);
        await using (var db = Db())
        {
            var input = PurchaseInput(600);
            input["title"] = "Laptop";
            input[WorkflowRun.TitleKey] = "Typed again";
            Assert.True((await Service(db).ResubmitAsync(runId, input, "t@school.org", "Terry Teacher", default)).Result.Ok);
        }
        await using var check = Db();
        var run = await check.Runs.SingleAsync(r => r.Id == runId);
        Assert.Equal("Laptop for Mathematics - T.T.", run.Title);
        Assert.Contains("\"title\":\"Laptop for Mathematics - T.T.\"", run.ContextJson);   // {{run.title}} reads it
    }

    [Fact]
    public void TitlePattern_AllowsStudentsOnlyAsInitials()
    {
        WorkflowDefinition Def(string pattern)
        {
            var def = new WorkflowDefinition
            {
                Form =
                {
                    Fields =
                    {
                        new FieldDef { Key = "student_name", Label = "Student", Type = FieldTypes.Student },
                        new FieldDef { Key = "campus", Label = "Campus", Type = FieldTypes.Text },
                        new FieldDef { Key = "student_school", Label = "School", Type = FieldTypes.Calculated, Formula = "student_name.school" },
                    },
                    TitlePattern = pattern,
                },
            };
            def.Flow.Nodes.Add(new NodeDef { Id = "start", Type = NodeTypes.Start });
            def.Flow.Nodes.Add(new NodeDef { Id = "end", Type = NodeTypes.End });
            def.Flow.Edges.Add(new EdgeDef { From = "start", To = "end" });
            return def;
        }
        string Errors(string pattern) => string.Join("\n", DefinitionValidator.Validate(Def(pattern)).Where(i => i.IsError).Select(i => i.Message));

        Assert.Equal("", Errors("Home Instruction – {{INITIALS(student_name)}} – {{campus}}"));
        Assert.Equal("", Errors("{{ INITIALS(student_name.name) }}"));
        Assert.Contains("only be used as initials", Errors("Home Instruction – {{student_name.name}}"));
        Assert.Contains("only be used as initials", Errors("{{ UPPER(student_name.name) }}"));
        Assert.Contains("Automatic request title", Errors("Broken {{ campus"));
        // Queue #127: INITIALS only lets a student's name through, not other details or tricks.
        Assert.Contains("only be used as initials", Errors("{{ INITIALS(student_name.school) }}"));
        Assert.Contains("only be used as initials", Errors("{{ INITIALS(student_school) }}"));
        Assert.Contains("only be used as initials", Errors("{{ INITIALS(IF(student_name.grade == \"12\", \"Senior\", \"Junior\")) }}"));
        Assert.Contains("only be used as initials", Errors("{{ INITIALS(MID(student_name.name, 1, 1)) }}"));
        Assert.Equal("", Errors("{{ INITIALS(student_name, campus) }}"));

        var form = Def("Trip – {{campus}}").Form;
        Assert.Equal("Trip – Main", RequestTitle.From(form, new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase) { ["campus"] = "Main" }));
        Assert.Null(RequestTitle.From(new FormDefinition(), new Dictionary<string, object?>()));
    }
}
