using SchoolFlow.Core.Forms;

namespace SchoolFlow.Core.Workflows;

/// <summary>
/// "Correct answers" (queue #97): the person at an approval, approval chain or task step may fix the requester's
/// answers themselves (a typo, a wrong date) instead of sending the request back. The step's
/// <see cref="ConfigKey"/> setting lists the form fields they may change, or <see cref="All"/> for every field
/// that can be corrected. Everything else on the form stays as the requester sent it.
/// </summary>
public static class AnswerCorrections
{
    public const string ConfigKey = "editFields", All = "*";

    /// <summary>The steps that can have the setting: someone is asked to act on the request there.</summary>
    public static bool StepCanHave(string nodeType) => nodeType is NodeTypes.Approval or NodeTypes.ApprovalChain or NodeTypes.Task;

    /// <summary>
    /// Field types that can be corrected. Not: worked-out fields, files, signatures, students (only the number is
    /// kept and the person correcting may not see them), per diem rates (looked up), linked requests (queue #107:
    /// only the requester's own list) and layout.
    /// </summary>
    public static bool TypeCanBeCorrected(string type) =>
        !FieldTypes.IsLayout(type) && type is not (FieldTypes.Calculated or FieldTypes.Attachments or FieldTypes.Signature
            or FieldTypes.Student or FieldTypes.PerDiem or FieldTypes.Request);

    /// <summary>The keys the setting names (empty when the step has none).</summary>
    public static List<string> Named(NodeDef node) =>
        node.Get(ConfigKey).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>The form fields the person at this step may correct, in form order.</summary>
    public static List<FieldDef> Fields(WorkflowDefinition def, NodeDef node)
    {
        if (!StepCanHave(node.Type)) return new List<FieldDef>();
        var named = Named(node);
        if (named.Count == 0) return new List<FieldDef>();
        var all = named.Contains(All);
        var studentKeys = StudentData.KeysOf(def);
        // A read-only field keeps what the request was sent with, for everyone.
        return def.Form.Fields.Where(f => !string.IsNullOrWhiteSpace(f.Key) && TypeCanBeCorrected(f.Type) && !f.IsReadOnly && !studentKeys.Contains(f.Key)
                                          && (all || named.Contains(f.Key, StringComparer.OrdinalIgnoreCase)))
            .Where(f => !ApproverSignatures.Lines(def).ContainsKey(f.Key))
            .ToList();
    }

    /// <summary>
    /// The form as it is checked for a correction: every field that may not be corrected is read-only (it keeps
    /// the answer already on the request, passed as <c>locked</c>), and none of them can be "required" now.
    /// Changes <paramref name="def"/>: pass a freshly parsed copy.
    /// </summary>
    public static FormDefinition LockOthers(WorkflowDefinition def, IReadOnlySet<string> editable)
    {
        foreach (var field in def.Form.Fields.Where(f => !string.IsNullOrWhiteSpace(f.Key) && !editable.Contains(f.Key)))
        {
            field.ReadOnly = true;
            field.Required = false;
            field.RequiredWhen = null;
            field.Default = null;
        }
        return def.Form;
    }

    /// <summary>
    /// Why this correction cannot be made at the step (empty when it can). It must go back to the requester instead
    /// (Send back), so approvals start again where they must: an answer that decided the route or who approves
    /// (here or earlier) changed, or an amount went up after someone already approved.
    /// </summary>
    public static List<string> Blocks(FlowDefinition flow, NodeDef current, IEnumerable<FieldDef> fields,
        IDictionary<string, object?> before, IDictionary<string, object?> after, bool alreadyApproved)
    {
        var list = fields.Where(f => !FieldTypes.IsLayout(f.Type) && !string.IsNullOrWhiteSpace(f.Key)).ToList();
        var blocks = new List<string>();
        // One reason per field, matched by key (not by label: "Cost" must not be hidden by "Cost center went up").
        var named = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (alreadyApproved)
            foreach (var f in ResubmitGuard.Increased(list, before, after))
                if (named.Add(f.Key)) blocks.Add($"{Label(f)} went up after it was approved");
        var routing = ResubmitGuard.RoutingNames(flow, current.Id);
        routing.UnionWith(ResubmitGuard.StepNames(current));
        // #118: and what the steps still to come read, so a correction cannot skip a later approval or pick its approver.
        routing.UnionWith(ResubmitGuard.LaterRoutingNames(flow, current.Id));
        foreach (var field in list.Where(f => routing.Contains(f.Key)))
        {
            var changed = !ResubmitGuard.SameAnswer(field, before.TryGetValue(field.Key, out var o) ? o : null, after.TryGetValue(field.Key, out var n) ? n : null);
            if (changed && named.Add(field.Key))
                blocks.Add($"{Label(field)} decides who approves or where the request goes");
        }
        return blocks;
    }

    private static string Label(FieldDef field) => string.IsNullOrWhiteSpace(field.Label) ? field.Key : field.Label.Trim();
}
