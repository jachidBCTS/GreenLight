using SchoolFlow.Core;
using SchoolFlow.Core.Expressions;
using SchoolFlow.Core.Workflows;
using SchoolFlow.Web.Data;

namespace SchoolFlow.Web.Services;

/// <summary>
/// A memo as shown to one person (memo page, PDF and the request page, queue #70): student details are worked out
/// from the roster now, and only for people who may see the request's students.
/// </summary>
public sealed class MemoView
{
    public sealed record Line(string Label, string Text);

    public RunMemo Row { get; init; } = null!;
    public FrozenMemo Made { get; init; } = new();
    public string Heading { get; init; } = "";
    public string Subheading { get; init; } = "";
    public List<Line> Header { get; init; } = new();
    public List<string> Paragraphs { get; init; } = new();
    /// <summary>Student details are hidden from this person (or the roster could not be reached).</summary>
    public bool Restricted { get; init; }
    /// <summary>The letterhead shown above the memo on the request page (queue #101): the memo step's own, else the form's.</summary>
    public string? LetterheadUrl { get; set; }

    public static MemoView Build(RunMemo row, IDictionary<string, object?> context, bool seesStudents, bool rosterProblem)
    {
        var made = System.Text.Json.JsonSerializer.Deserialize<FrozenMemo>(row.ContentJson, Json.Options) ?? new FrozenMemo();
        var scope = new Scope(context);
        var restricted = false;
        string Live(string formula)
        {
            if (!seesStudents)
            {
                restricted = true;
                return rosterProblem ? "[student details unavailable]" : "[restricted]";
            }
            try { return Values.ToText(Formula.Evaluate(formula, scope)); }
            catch (ExpressionException) { return "[could not be worked out]"; }
        }
        var heading = Memos.Show(made.Heading, Live);
        var subheading = Memos.Show(made.Subheading, Live);
        var header = made.Header.Select(l => new Line(l.Label, Memos.Show(l.Parts, Live))).ToList();
        var paragraphs = made.Paragraphs.Select(p => Memos.Show(p, Live)).ToList();
        return new MemoView { Row = row, Made = made, Heading = heading, Subheading = subheading, Header = header, Paragraphs = paragraphs, Restricted = restricted };
    }
}
