using SchoolFlow.Core;
using SchoolFlow.Core.Expressions;
using SchoolFlow.Core.Workflows;

namespace SchoolFlow.Tests;

/// <summary>Board memos (queue #58/#59): filling in, student initials, the approved line, the reviewer's edits, the checker.</summary>
public sealed class MemoTests
{
    private static Dictionary<string, object?> Student(string first, string last) => new(StringComparer.OrdinalIgnoreCase)
    {
        ["id"] = "1", ["first"] = first, ["last"] = last, ["name"] = last + ", " + first,
    };

    [Fact]
    public void Initials_ForOneOrSeveralStudents()
    {
        var scope = new Scope(new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["a"] = Student("Rosa", "Jones"), ["b"] = Student("amy", "bell"), ["c"] = Student("Carl", "Diaz"), ["none"] = null,
        });
        Assert.Equal("R.J.", Values.ToText(Formula.Evaluate("INITIALS(a)", scope)));
        Assert.Equal("R.J. and A.B.", Values.ToText(Formula.Evaluate("INITIALS(a, none, b)", scope)));
        Assert.Equal("R.J., A.B. and C.D.", Values.ToText(Formula.Evaluate("INITIALS(a, b, c)", scope)));
        Assert.Equal("J.G.D.", Values.ToText(Formula.Evaluate("INITIALS(\"Jamie Guinta Doe\")", scope)));
        // student.name is "Last, First" as the roster writes it: first initial still comes first.
        Assert.Equal("M.O.", Values.ToText(Formula.Evaluate("INITIALS(\"Okafor, Maya\")", scope)));
        Assert.Equal("", Values.ToText(Formula.Evaluate("INITIALS(none)", scope)));
        // A name only, as the roster writes it.
        Assert.Equal("M.O.", Memos.Initials(new object?[] { new Dictionary<string, object?> { ["name"] = "Okafor, Maya" } }));
    }

    private static NodeDef MemoNode(string? approvedBy = null) => new()
    {
        Id = "memo", Type = NodeTypes.Memo, Label = "Board memo",
        Memo = new MemoDef
        {
            Heading = "Bergen County Technical Schools",
            To = "Pat Lee, Assistant Superintendent",
            Re = "Home Instruction Request for {{INITIALS(student)}} – {{school}}",
            ApprovedBy = approvedBy,
            Paragraphs =
            {
                new MemoParagraph { Text = "Home instruction for a {{school}} student, {{INITIALS(student)}}, which began {{TEXT(start, \"MMMM d, yyyy\")}}." },
                new MemoParagraph { Text = "Rate: {{TEXT(rate, \"C2\")}}.", When = "rate > 50" },
                new MemoParagraph { Text = "Never shown.", When = "rate > 500" },
            },
        },
    };

    [Fact]
    public void Freeze_KeepsStudentDetailsAsFormulas_AndFillsInTheRest()
    {
        var context = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["student"] = Student("Rosa", "Jones"), ["school"] = "BCA", ["start"] = new DateTime(2026, 11, 23), ["rate"] = 97m,
        };
        var flow = new FlowDefinition { Nodes = { MemoNode() } };
        var memo = Memos.Freeze(flow.Nodes[0], flow, context, new Scope(context), new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "student" });
        var stored = Json.Serialize(memo);
        Assert.DoesNotContain("Rosa", stored);
        Assert.DoesNotContain("R.J.", stored);
        Assert.Contains("INITIALS(student)", stored);
        Assert.Equal(2, memo.Paragraphs.Count);                                  // the third is left out by its rule
        Assert.Equal("Home instruction for a BCA student, R.J., which began November 23, 2026.",
            Memos.Show(memo.Paragraphs[0], f => Values.ToText(Formula.Evaluate(f, new Scope(context)))));
        Assert.Equal("Rate: $97.00.", Memos.Show(memo.Paragraphs[1], _ => "?"));
        Assert.Equal(new[] { "TO:", "DATE:", "RE:" }, memo.Header.Select(l => l.Label));
        Assert.Equal("Home Instruction Request for [restricted] – BCA", Memos.Show(memo.Header[2].Parts, _ => "[restricted]"));
        Assert.Equal("Interoffice Memorandum", Memos.Show(memo.Subheading, _ => ""));
        Assert.True(memo.HasLiveParts());
    }

    [Fact]
    public void ApprovedLine_FollowsWhoeverApprovedTheStepOrChainPosition()
    {
        var chain = new NodeDef { Id = "c", Type = NodeTypes.ApprovalChain, Config = { ["chainSource"] = "template", ["departmentSource"] = "field" } };
        var flow = new FlowDefinition { Nodes = { new NodeDef { Id = "ok", Type = NodeTypes.Approval, Label = "Principal" }, chain } };
        var at = new DateTime(2026, 11, 30, 10, 0, 0);
        var context = new Dictionary<string, object?>
        {
            ["approvals"] = new List<object?>
            {
                new Dictionary<string, object?> { ["node"] = "ok", ["approved"] = true, ["by"] = "Pat Principal (pat@school.org)", ["email"] = "pat@school.org", ["at"] = at, ["step"] = "Principal" },
            },
            ["chain"] = new Dictionary<string, object?>
            {
                ["node"] = "c",
                ["steps"] = new List<object?>
                {
                    new Dictionary<string, object?> { ["name"] = "Supervisor", ["status"] = "approved", ["by"] = "Sam (sam@school.org)", ["email"] = "sam@school.org", ["at"] = at },
                    new Dictionary<string, object?> { ["name"] = "Final approval", ["status"] = "approved", ["by"] = "Andrea (andrea@school.org)", ["email"] = "andrea@school.org", ["at"] = at.AddDays(1) },
                },
            },
        };
        var single = Memos.FindApproval("ok", flow, context)!;
        Assert.Equal(("pat@school.org", "Pat Principal", at), (single.Email, single.Name, single.At!.Value));
        Assert.Equal("sam@school.org", Memos.FindApproval("c:1", flow, context)!.Email);
        Assert.Equal("andrea@school.org", Memos.FindApproval("c:final", flow, context)!.Email);
        Assert.Null(Memos.FindApproval("c:2", flow, context));                     // position 2 is the final approver here
        Assert.Null(Memos.FindApproval("nope", flow, context));
        Assert.True(Memos.IsValidApprover(flow, "c:final"));
        Assert.False(Memos.IsValidApprover(flow, "ok:1"));
    }

    [Fact]
    public void ReviewerEdits_KeepOnlyThePlaceholdersTheMemoHad()
    {
        var memo = new FrozenMemo { Paragraphs = { new List<MemoPart> { new() { T = "For " }, new() { F = "INITIALS(student)" }, new() { T = "." } } } };
        Assert.Equal("For {{INITIALS(student)}}.", Memos.ToEditText(memo.Paragraphs[0]));
        Assert.Contains("was not in the memo", Memos.ApplyEdits(memo, new[] { "For {{student.name}}." }));
        Assert.Contains("missing its closing", Memos.ApplyEdits(memo, new[] { "For {{INITIALS(student)." }));
        Assert.Equal("The memo needs at least one paragraph.", Memos.ApplyEdits(memo, new[] { " ", "" }));
        Assert.Null(Memos.ApplyEdits(memo, new[] { "The student {{INITIALS(student)}} needs home instruction.", "", "Thank you," }));
        Assert.Equal(2, memo.Paragraphs.Count);
        Assert.Equal("INITIALS(student)", memo.Paragraphs[0][1].F);
        Assert.Equal("Thank you,", memo.Paragraphs[1].Single().T);
    }

    [Fact]
    public void Checker_ExplainsMemoMistakes()
    {
        var def = new WorkflowDefinition
        {
            Form = { Fields = { new FieldDef { Key = "student", Label = "Student", Type = FieldTypes.Student }, new FieldDef { Key = "rate", Label = "Rate", Type = FieldTypes.Currency } } },
        };
        var memo = MemoNode("nobody");
        memo.Memo!.Paragraphs.Add(new MemoParagraph { Text = "Grade 12", When = "student.grade = \"12\"" });
        def.Flow.Nodes.Add(new NodeDef { Id = "start", Type = NodeTypes.Start });
        def.Flow.Nodes.Add(memo);
        def.Flow.Edges.Add(new EdgeDef { From = "start", To = "memo" });
        var issues = DefinitionValidator.Validate(def);
        Assert.Contains(issues, i => i.IsError && i.Message.Contains("paragraph 4's “Show only when” uses student details"));
        Assert.Contains(issues, i => i.IsError && i.Message.Contains("the approved line must name an approval step"));
        // Student details in the memo's text are fine (they are looked up when shown), unlike in messages.
        Assert.DoesNotContain(issues, i => i.Message.Contains("cannot be used in messages"));

        memo.Memo = new MemoDef();
        Assert.Contains(DefinitionValidator.Validate(def), i => i.IsError && i.Message.Contains("write at least one paragraph"));
    }
}
