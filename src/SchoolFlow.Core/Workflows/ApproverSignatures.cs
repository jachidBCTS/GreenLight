namespace SchoolFlow.Core.Workflows;

/// <summary>
/// Signature lines assigned to an approval step, DocuSign-style (owner, Dec 2, 2026, queue #49).
/// An approval step's "signs" setting names a Signature field on the form. The requester cannot fill
/// that line (it is read-only for them, enforced by the server); the approver signs it by approving.
/// </summary>
public static class ApproverSignatures
{
    public const string ConfigKey = "signs";

    /// <summary>Signature field key → the approval step that signs it (the first, if several name it).</summary>
    public static Dictionary<string, NodeDef> Lines(WorkflowDefinition def)
    {
        var signatureKeys = def.Form.Fields.Where(f => f.Type == FieldTypes.Signature && !string.IsNullOrWhiteSpace(f.Key))
            .Select(f => f.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var lines = new Dictionary<string, NodeDef>(StringComparer.OrdinalIgnoreCase);
        foreach (var node in def.Flow.Nodes.Where(n => n.Type == NodeTypes.Approval))
        {
            var key = node.Get(ConfigKey).Trim();
            if (key.Length > 0 && signatureKeys.Contains(key)) lines.TryAdd(key, node);
        }
        return lines;
    }

    /// <summary>The form field an approval step signs, if any.</summary>
    public static FieldDef? LineFor(WorkflowDefinition def, NodeDef node)
    {
        if (node.Type != NodeTypes.Approval) return null;
        var key = node.Get(ConfigKey).Trim();
        if (key.Length == 0) return null;
        return Lines(def).TryGetValue(key, out var owner) && owner.Id == node.Id
            ? def.Form.Fields.First(f => string.Equals(f.Key, key, StringComparison.OrdinalIgnoreCase))
            : null;
    }

    public static string StepName(NodeDef node) => string.IsNullOrWhiteSpace(node.Label) ? "an approval step" : node.Label!.Trim();

    /// <summary>
    /// Makes the approvers' lines read-only for the person filling in the form: never what the browser
    /// sends, never required, no default. A request that is sent back keeps what approvers already signed.
    /// Changes <paramref name="def"/> in place; returns it for chaining.
    /// </summary>
    public static WorkflowDefinition LockForRequester(WorkflowDefinition def)
    {
        foreach (var (key, node) in Lines(def))
        {
            var field = def.Form.Fields.First(f => string.Equals(f.Key, key, StringComparison.OrdinalIgnoreCase));
            field.ReadOnly = true;
            field.Required = false;
            field.RequiredWhen = null;
            field.Default = null;
            field.Help = $"Signed by the approver at “{StepName(node)}”." + (string.IsNullOrWhiteSpace(field.Help) ? "" : " " + field.Help!.Trim());
        }
        return def;
    }
}
