using SchoolFlow.Core;
using SchoolFlow.Core.Expressions;
using SchoolFlow.Core.Workflows;

namespace SchoolFlow.Tests;

/// <summary>Queue #106 (audit fixes, Dec 8, 2026).</summary>
public class AuditFixesDec8Tests
{
    [Fact]
    public void A_long_chain_of_operators_is_refused_instead_of_building_a_very_deep_tree()
    {
        // 4000 characters of "1+1+…" would be about 2000 levels deep: too much for a small server stack.
        var chain = "1" + string.Concat(Enumerable.Repeat("+1", 1999));
        var ex = Assert.Throws<ExpressionException>(() => Parser.Parse(chain));
        Assert.Contains("too many steps in a row", ex.Message);
        Assert.Throws<ExpressionException>(() => Parser.Parse("a" + string.Concat(Enumerable.Repeat(".b", 1000))));
        Assert.Throws<ExpressionException>(() => Parser.Parse("1" + string.Concat(Enumerable.Repeat("*1", 1000))));

        // Ordinary long formulas still work, and the count is given back when a chain ends.
        Assert.Equal(200m, Formula.Evaluate("1" + string.Concat(Enumerable.Repeat("+1", 199)), new Scope()));
        var twoChains = "(" + "1" + string.Concat(Enumerable.Repeat("+1", 199)) + ") & (" + "1" + string.Concat(Enumerable.Repeat("*1", 199)) + ")";
        Assert.Equal("2001", Formula.Evaluate(twoChains, new Scope()));
    }

    [Fact]
    public void An_unclosed_placeholder_is_reported_not_thrown()
    {
        var def = new WorkflowDefinition
        {
            Form = { Fields = { new FieldDef { Key = "student", Label = "Student", Type = FieldTypes.Student } } },
        };
        def.Flow.Nodes.Add(new NodeDef { Id = "start", Type = NodeTypes.Start });
        def.Flow.Nodes.Add(new NodeDef { Id = "tell", Type = NodeTypes.Notify, Label = "Tell", Config = { ["to"] = "office@school.org", ["subject"] = "Trip", ["message"] = "Hello {{ student.name" } });
        def.Flow.Edges.Add(new EdgeDef { From = "start", To = "tell" });
        var issues = DefinitionValidator.Validate(def);
        Assert.Contains(issues, i => i.IsError && i.Message.Contains("missing its closing }}"));
        // The student check still sees what the unclosed placeholder reads.
        Assert.Contains(issues, i => i.IsError && i.Message.Contains("cannot be used in messages"));

        var approval = new NodeDef { Id = "ok", Type = NodeTypes.Approval, Config = { ["approvers"] = "{{ boss" } };
        Assert.Contains("boss", ResubmitGuard.StepNames(approval));
    }

    [Fact]
    public void A_correction_block_is_given_for_each_field_even_when_labels_start_alike()
    {
        var center = new FieldDef { Key = "center", Label = "Cost center", Type = FieldTypes.Currency };
        var cost = new FieldDef { Key = "cost", Label = "Cost", Type = FieldTypes.Text };
        var flow = new FlowDefinition();
        flow.Nodes.Add(new NodeDef { Id = "start", Type = NodeTypes.Start });
        flow.Nodes.Add(new NodeDef { Id = "ok", Type = NodeTypes.Approval, Config = { ["approvers"] = "{{ cost }}" } });
        flow.Edges.Add(new EdgeDef { From = "start", To = "ok" });
        var before = new Dictionary<string, object?> { ["center"] = 10m, ["cost"] = "a@school.org" };
        var after = new Dictionary<string, object?> { ["center"] = 20m, ["cost"] = "b@school.org" };
        var blocks = AnswerCorrections.Blocks(flow, flow.Nodes[1], new[] { center, cost }, before, after, alreadyApproved: true);
        Assert.Contains("Cost center went up after it was approved", blocks);
        Assert.Contains("Cost decides who approves or where the request goes", blocks);
    }
}
