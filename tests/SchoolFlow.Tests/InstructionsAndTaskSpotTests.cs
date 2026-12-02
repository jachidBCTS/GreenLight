using SchoolFlow.Core;
using SchoolFlow.Core.Forms;
using SchoolFlow.Core.Workflows;

namespace SchoolFlow.Tests;

/// <summary>Queue #60 (instructions block) and #61 (a form spot for a later task's answer).</summary>
public class InstructionsAndTaskSpotTests
{
    private static WorkflowDefinition Def(params FieldDef[] formFields)
    {
        var def = new WorkflowDefinition();
        def.Form.Fields.Add(new FieldDef { Key = "event_name", Label = "Event", Type = FieldTypes.Text, Required = true });
        def.Form.Fields.AddRange(formFields);
        def.Flow.Nodes.Add(new NodeDef { Id = "start", Type = NodeTypes.Start, Label = "Start" });
        def.Flow.Nodes.Add(new NodeDef
        {
            Id = "office", Type = NodeTypes.Task, Label = "Business office", Config = { ["assignees"] = "office@example.org" },
            Fields = new List<FieldDef> { new() { Key = "po_number", Label = "PO number", Type = FieldTypes.Text, Required = true } },
        });
        def.Flow.Nodes.Add(new NodeDef { Id = "end", Type = NodeTypes.End, Label = "End" });
        def.Flow.Edges.Add(new EdgeDef { From = "start", To = "office" });
        def.Flow.Edges.Add(new EdgeDef { From = "office", To = "end" });
        return def;
    }

    private static string Problems(WorkflowDefinition def, bool errorsOnly = true) =>
        string.Join("\n", DefinitionValidator.Validate(def).Where(i => !errorsOnly || i.IsError).Select(i => i.Message));

    [Fact]
    public void InstructionsBlock_NeedsNoTitle_ButWarnsWithoutText()
    {
        var withText = Def(new FieldDef { Key = "how_to", Type = FieldTypes.Instructions, Help = "Attach the agenda before you submit." });
        Assert.Equal("", Problems(withText));
        var empty = Def(new FieldDef { Key = "how_to", Type = FieldTypes.Instructions });
        Assert.Equal("", Problems(empty));
        Assert.Contains("no text", Problems(empty, errorsOnly: false));
    }

    [Fact]
    public void TaskSpot_MustNameAFieldATaskAsksFor()
    {
        Assert.Equal("", Problems(Def(new FieldDef { Key = "po_spot", Label = "Purchase Order Number", Type = FieldTypes.TaskAnswer, Source = "po_number" })));
        Assert.Contains("choose which task answer", Problems(Def(new FieldDef { Key = "po_spot", Label = "PO", Type = FieldTypes.TaskAnswer })));
        Assert.Contains("no Task step asks for 'nope'", Problems(Def(new FieldDef { Key = "po_spot", Label = "PO", Type = FieldTypes.TaskAnswer, Source = "nope" })));
    }

    [Fact]
    public void NeitherHoldsAnAnswer_SoTheBrowserCannotFillThemIn()
    {
        var def = Def(new FieldDef { Key = "how_to", Type = FieldTypes.Instructions, Help = "Read this." },
                      new FieldDef { Key = "po_spot", Label = "PO", Type = FieldTypes.TaskAnswer, Source = "po_number" });
        var result = FormEvaluator.Evaluate(def.Form, new Dictionary<string, object?> { ["event_name"] = "Conference", ["how_to"] = "x", ["po_spot"] = "PO-1", ["po_number"] = "PO-2" });
        Assert.True(result.IsValid);
        Assert.False(result.Values.ContainsKey("how_to"));
        Assert.False(result.Values.ContainsKey("po_spot"));
        Assert.False(result.Values.ContainsKey("po_number"));
    }
}
