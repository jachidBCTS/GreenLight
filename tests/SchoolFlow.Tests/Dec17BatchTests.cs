using SchoolFlow.Core;
using SchoolFlow.Core.Workflows;
using SchoolFlow.Web.Services;

namespace SchoolFlow.Tests;

/// <summary>Queue #129 (import a file into an existing workflow) and #130 (a red warning that does not block).</summary>
public class Dec17BatchTests
{
    private static WorkflowDefinition Def(params FieldDef[] fields)
    {
        var def = new WorkflowDefinition();
        def.Form.Fields.AddRange(fields);
        def.Flow.Nodes.Add(new NodeDef { Id = "start", Type = NodeTypes.Start, Label = "Start" });
        def.Flow.Nodes.Add(new NodeDef { Id = "end", Type = NodeTypes.End, Label = "End" });
        def.Flow.Edges.Add(new EdgeDef { From = "start", To = "end" });
        return def;
    }

    private static FieldDef Text(string key, string label) => new() { Key = key, Label = label, Type = FieldTypes.Text };

    [Fact]
    public void Import_ListsFieldsThatDisappear_FromDraftLiveAndTasks()
    {
        var current = Def(Text("destination", "Destination"), Text("old_note", "Old note"),
            new FieldDef { Key = "how_to", Type = FieldTypes.Instructions, Help = "Read me" });
        current.Flow.Nodes.Insert(1, new NodeDef { Id = "office", Type = NodeTypes.Task, Fields = new() { Text("po_number", "PO number") } });
        var live = Def(Text("destination", "Destination"), Text("retired", "Retired question"));
        var file = Def(Text("destination", "Where to"), Text("new_one", "New question"));

        var outcome = WorkflowImport.Merge(current, live, file);

        Assert.Equal(new[] { "old_note", "po_number", "retired" }, outcome.Gone.Select(g => g.Key));
        Assert.Equal("Old note", outcome.Gone[0].Label);
        Assert.Equal("Where to", outcome.Definition.Form.Fields[0].Label);   // the file's form wins
        Assert.Empty(outcome.Kept);
    }

    [Fact]
    public void Import_KeepsThisSitesSettings_OnlyWhereTheFileLeavesThemBlank()
    {
        var current = Def(Text("destination", "Destination"));
        current.Form.NotifyWhenDone = "[Business Office]";
        current.Form.SavePdfFolder = @"\\server\share\Greenlight";
        current.Form.SavePdfName = "{form} {id}";
        current.Flow.Nodes.Insert(1, new NodeDef
        {
            Id = "chain", Type = NodeTypes.ApprovalChain, Label = "Approvals",
            Config = { ["chainSource"] = "template", ["chainId"] = "7", ["departmentSource"] = "fixed", ["departmentId"] = "3" },
        });
        var file = Def(Text("destination", "Destination"));
        file.Form.SavePdfName = "{title}";
        file.Flow.Nodes.Insert(1, new NodeDef
        {
            Id = "chain", Type = NodeTypes.ApprovalChain, Label = "Approvals",
            Config = { ["chainSource"] = "template", ["departmentSource"] = "fixed", ["departmentId"] = "9" },
        });

        var outcome = WorkflowImport.Merge(current, null, file);
        var form = outcome.Definition.Form;
        var chain = outcome.Definition.Flow.Nodes.Single(n => n.Id == "chain");

        Assert.Equal("[Business Office]", form.NotifyWhenDone);
        Assert.Equal(@"\\server\share\Greenlight", form.SavePdfFolder);
        Assert.Equal("{title}", form.SavePdfName);          // the file says something: it wins
        Assert.Equal("7", chain.Get("chainId"));            // blank in the file: this site's template kept
        Assert.Equal("9", chain.Get("departmentId"));       // set in the file: it wins
        Assert.Equal(3, outcome.Kept.Count);
        Assert.Null(file.Form.NotifyWhenDone);              // the file's own object is not changed
    }

    [Fact]
    public void Import_DoesNotCarryAChainOver_WhenTheStepNoLongerUsesATemplate()
    {
        var current = Def();
        current.Flow.Nodes.Insert(1, new NodeDef { Id = "chain", Type = NodeTypes.ApprovalChain, Config = { ["chainSource"] = "template", ["chainId"] = "7" } });
        var file = Def();
        file.Flow.Nodes.Insert(1, new NodeDef { Id = "chain", Type = NodeTypes.ApprovalChain, Config = { ["chainSource"] = "field", ["chainField"] = "approvers" } });
        var chain = WorkflowImport.Merge(current, null, file).Definition.Flow.Nodes.Single(n => n.Id == "chain");
        Assert.Equal("", chain.Get("chainId"));
    }

    [Fact]
    public void Import_ReadsOnlyWorkflowFiles()
    {
        Assert.Null(WorkflowImport.Read("{\"name\":\"x\"}", out var notOurs));
        Assert.Equal("That is not a Greenlight workflow file.", notOurs);
        Assert.Null(WorkflowImport.Read("not json", out var broken));
        Assert.Equal("That file could not be read as a workflow.", broken);
        var ok = WorkflowImport.Read("{\"schoolflow\":1,\"name\":\" Travel \",\"definition\":{\"form\":{\"fields\":[{\"key\":\"a\",\"label\":\"A\",\"type\":\"text\"}]}}}", out _);
        Assert.Equal("Travel", ok!.Name);
        Assert.Equal("a", ok.Definition.Form.Fields.Single().Key);
    }

    [Fact]
    public void WarningBlock_IsAnInstructionsBlock_ThatTheCheckerAccepts()
    {
        var warning = new FieldDef { Key = "own_request", Type = FieldTypes.Instructions, Format = "warning", Help = "Staff with different costs need their own request.", VisibleWhen = "same_costs == \"No\"" };
        var def = Def(new FieldDef { Key = "same_costs", Label = "Same costs?", Type = FieldTypes.Radio, Options = new() { "Yes", "No" } }, warning);
        Assert.DoesNotContain(DefinitionValidator.Validate(def), i => i.IsError);
        Assert.True(FieldTypes.IsWarningBlock(warning));
        Assert.False(FieldTypes.IsWarningBlock(new FieldDef { Type = FieldTypes.Instructions }));
        Assert.False(FieldTypes.IsWarningBlock(new FieldDef { Type = FieldTypes.Calculated, Format = "warning" }));
    }
}
