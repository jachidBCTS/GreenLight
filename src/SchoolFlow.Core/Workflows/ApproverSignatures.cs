using SchoolFlow.Core.Expressions;

namespace SchoolFlow.Core.Workflows;

/// <summary>
/// Signature lines assigned to approvers, DocuSign-style (owner, Dec 2, 2026, queue #49; chains #56).
/// An approval step's "signs" setting names a Signature field on the form; an approval chain step names one
/// per position ("signs.1", "signs.2", … and "signs.final" for the department's final approver). The requester
/// cannot fill those lines (read-only for them, enforced by the server); the approver signs by approving.
/// </summary>
public static class ApproverSignatures
{
    public const string ConfigKey = "signs";
    /// <summary>Chain positions that can sign: Step 1 to Step <see cref="MaxChainSteps"/>, and the final approver.</summary>
    public const int MaxChainSteps = 8;
    public const string Final = "final";
    /// <summary>When each line was signed (field key → UTC time), kept with the request.</summary>
    public const string TimesKey = "_signedat";

    /// <summary>Who signs a line: the step, and for a chain the position ("1", "2", …, "final"; "" for an approval step).</summary>
    public sealed record Owner(NodeDef Node, string Slot);

    /// <summary>The config key a chain position's line is kept under.</summary>
    public static string ChainKey(string slot) => ConfigKey + "." + slot;

    /// <summary>Every (slot, field key) a step names, in order.</summary>
    public static IEnumerable<(string Slot, string Key)> Named(NodeDef node)
    {
        if (node.Type == NodeTypes.Approval)
        {
            var key = node.Get(ConfigKey).Trim();
            if (key.Length > 0) yield return ("", key);
        }
        else if (node.Type == NodeTypes.ApprovalChain)
        {
            foreach (var slot in Enumerable.Range(1, MaxChainSteps).Select(i => i.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append(Final))
            {
                var key = node.Get(ChainKey(slot)).Trim();
                if (key.Length > 0) yield return (slot, key);
            }
        }
    }

    /// <summary>Signature field key → the step (and chain position) that signs it; the first, if several name it.</summary>
    public static Dictionary<string, Owner> Lines(WorkflowDefinition def)
    {
        var signatureKeys = def.Form.Fields.Where(f => f.Type == FieldTypes.Signature && !string.IsNullOrWhiteSpace(f.Key))
            .Select(f => f.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var lines = new Dictionary<string, Owner>(StringComparer.OrdinalIgnoreCase);
        foreach (var node in def.Flow.Nodes)
            foreach (var (slot, key) in Named(node))
                if (signatureKeys.Contains(key)) lines.TryAdd(key, new Owner(node, slot));
        return lines;
    }

    /// <summary>
    /// The chain position a request is at on this step: "" for an approval step; "1", "2", … or "final" (the
    /// department's final approver is always the chain's last step when the chain has one). Null if unknown.
    /// </summary>
    public static string? SlotNow(NodeDef node, IReadOnlyDictionary<string, object?> context)
    {
        if (node.Type == NodeTypes.Approval) return "";
        if (node.Type != NodeTypes.ApprovalChain) return null;
        if (context.GetValueOrDefault("chain") is not Dictionary<string, object?> chain
            || chain.GetValueOrDefault("steps") is not List<object?> steps
            || !Values.TryToNumber(chain.GetValueOrDefault("index"), out var position)) return null;
        var index = (int)position;
        if (index < 0 || index >= steps.Count) return null;
        var hasFinal = node.Get("departmentSource") is "field" or "fixed";
        return hasFinal && index == steps.Count - 1 ? Final : (index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>The form field the step signs at this position, if any.</summary>
    public static FieldDef? LineAt(WorkflowDefinition def, NodeDef node, string? slot)
    {
        if (slot is null) return null;
        var key = Named(node).Where(n => n.Slot == slot).Select(n => n.Key).FirstOrDefault();
        if (key is null) return null;
        return Lines(def).TryGetValue(key, out var owner) && owner.Node.Id == node.Id && owner.Slot == slot
            ? def.Form.Fields.First(f => string.Equals(f.Key, key, StringComparison.OrdinalIgnoreCase))
            : null;
    }

    /// <summary>The single approval step's line (queue #49).</summary>
    public static FieldDef? LineFor(WorkflowDefinition def, NodeDef node) => node.Type == NodeTypes.Approval ? LineAt(def, node, "") : null;

    public static string StepName(NodeDef node) => string.IsNullOrWhiteSpace(node.Label) ? "an approval step" : node.Label!.Trim();

    /// <summary>Who signs, in words: "the approver at “Principal”", "step 2 of “Approvals”", "the final approver at “Approvals”".</summary>
    public static string Who(Owner owner) => owner.Slot switch
    {
        "" => $"the approver at “{StepName(owner.Node)}”",
        Final => $"the department's final approver at “{StepName(owner.Node)}”",
        var n => $"the approver at step {n} of “{StepName(owner.Node)}”",
    };

    /// <summary>
    /// Makes the approvers' lines read-only for the person filling in the form: never what the browser
    /// sends, never required, no default. A request that is sent back keeps what approvers already signed.
    /// Changes <paramref name="def"/> in place; returns it for chaining.
    /// </summary>
    public static WorkflowDefinition LockForRequester(WorkflowDefinition def)
    {
        foreach (var (key, owner) in Lines(def))
        {
            var field = def.Form.Fields.First(f => string.Equals(f.Key, key, StringComparison.OrdinalIgnoreCase));
            field.ReadOnly = true;
            field.Required = false;
            field.RequiredWhen = null;
            field.Default = null;
            field.Help = $"Signed by {Who(owner)}." + (string.IsNullOrWhiteSpace(field.Help) ? "" : " " + field.Help!.Trim());
        }
        return def;
    }

    /// <summary>Clears the lines a step signs (its chain started again), with their pictures and times.</summary>
    public static void Clear(IDictionary<string, object?> context, NodeDef node)
    {
        foreach (var (_, key) in Named(node))
        {
            if (context.ContainsKey(key)) context[key] = null;
            foreach (var mapKey in new[] { "_signatures", TimesKey })
                if (context.TryGetValue(mapKey, out var map) && map is Dictionary<string, object?> entries) entries.Remove(key);
        }
    }

    /// <summary>When a line was signed, if recorded.</summary>
    public static DateTime? SignedAt(IReadOnlyDictionary<string, object?> context, string key) =>
        context.GetValueOrDefault(TimesKey) is Dictionary<string, object?> times && times.GetValueOrDefault(key) is { } value
        && DateTime.TryParse(Values.ToText(value), System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var at) ? at : null;

    /// <summary>Records when a line was signed.</summary>
    public static void MarkSigned(IDictionary<string, object?> context, string key, DateTime utc)
    {
        var times = context.TryGetValue(TimesKey, out var existing) && existing is Dictionary<string, object?> map ? map : Values.NewDict();
        times[key] = utc.ToString("o", System.Globalization.CultureInfo.InvariantCulture);
        context[TimesKey] = times;
    }
}
