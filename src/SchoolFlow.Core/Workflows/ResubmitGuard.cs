using SchoolFlow.Core.Expressions;

namespace SchoolFlow.Core.Workflows;

/// <summary>
/// Decides whether a request that was sent back and resubmitted must start its approvals again, so an
/// approval given for one amount (or one route) cannot be carried over to a bigger amount or another route.
/// </summary>
public static class ResubmitGuard
{
    /// <summary>True when two stored answers are the same (numbers compare by value, so 5 equals 5.00).</summary>
    public static bool Same(object? a, object? b)
    {
        if (Values.IsBlank(a) && Values.IsBlank(b)) return true;
        if (Values.IsBlank(a) || Values.IsBlank(b)) return false;
        if (a is decimal x && b is decimal y) return x == y;
        return Json.Serialize(a!) == Json.Serialize(b!);
    }

    /// <summary>
    /// Whether an answer is unchanged. A student is the same student if the number is the same: the
    /// details come from the live roster and may differ between two reads (or be missing when the roster
    /// could not be reached), without the requester having changed anything.
    /// </summary>
    public static bool SameAnswer(FieldDef field, object? a, object? b) =>
        field.Type switch
        {
            FieldTypes.Student => string.Equals(Forms.FormEvaluator.StudentIdOf(a), Forms.FormEvaluator.StudentIdOf(b), StringComparison.OrdinalIgnoreCase),
            // The same person, even if the staff list has since changed their title or department.
            FieldTypes.Staff => Forms.FormEvaluator.StaffEmailOf(a) == Forms.FormEvaluator.StaffEmailOf(b),
            // Queue #107: the same earlier request (its answers are copied again when the form is sent).
            FieldTypes.Request => Forms.RequestLinks.IdOf(a) == Forms.RequestLinks.IdOf(b),
            _ => Same(a, b),
        };

    /// <summary>
    /// The money fields (currency, and calculated amounts shown as currency) whose value went up. Plain
    /// numbers (students, chaperones, miles) are not costs on their own; what they cost shows in a total.
    /// </summary>
    public static List<FieldDef> Increased(IEnumerable<FieldDef> fields, IDictionary<string, object?> before, IDictionary<string, object?> after)
    {
        var result = new List<FieldDef>();
        foreach (var field in fields)
        {
            if (FieldTypes.IsLayout(field.Type) || string.IsNullOrWhiteSpace(field.Key)) continue;
            // Audit fix (Dec 7, 2026): a table's money columns count too (their totals), even when no total field adds them up.
            if (field.Type == FieldTypes.Table)
            {
                var money = (field.Columns ?? new List<ColumnDef>())
                    .Where(c => !string.IsNullOrWhiteSpace(c.Key) && (c.Type == FieldTypes.Currency || (c.Type == FieldTypes.Calculated && c.Format == "currency"))).ToList();
                if (money.Any(c => ColumnTotal(after, field.Key, c.Key) > ColumnTotal(before, field.Key, c.Key))) result.Add(field);
                continue;
            }
            if (field.Type != FieldTypes.Currency && !(field.Type == FieldTypes.Calculated && field.Format == "currency")) continue;
            var now = after.TryGetValue(field.Key, out var n) ? n : null;
            if (now is not decimal newer) continue;
            var then = before.TryGetValue(field.Key, out var o) ? o : null;
            var older = then is decimal d ? d : Values.IsBlank(then) ? 0m : (decimal?)null;
            if (older is decimal value && newer > value) result.Add(field);
        }
        return result;
    }

    private static decimal ColumnTotal(IDictionary<string, object?> values, string tableKey, string columnKey) =>
        values.TryGetValue(tableKey, out var table) && table is List<object?> rows
            ? rows.OfType<Dictionary<string, object?>>().Sum(r => r.TryGetValue(columnKey, out var v) && v is decimal d ? d : 0m)
            : 0m;

    /// <summary>
    /// The names read by the steps that brought the request to <paramref name="currentNodeId"/>: the
    /// conditions on the way, and the settings of the earlier approval steps (who approves, which chain,
    /// which department). A change to any of them could have sent the request to different approvers.
    /// </summary>
    public static HashSet<string> RoutingNames(FlowDefinition flow, string? currentNodeId)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (currentNodeId is null) return names;
        // Every step from which the current one can be reached (and the current one itself).
        var earlier = new HashSet<string> { currentNodeId };
        var queue = new Queue<string>(earlier);
        while (queue.Count > 0)
        {
            var id = queue.Dequeue();
            foreach (var edge in flow.Edges.Where(e => e.To == id))
                if (earlier.Add(edge.From)) queue.Enqueue(edge.From);
        }
        Collect(flow, earlier, currentNodeId, names);
        return names;
    }

    /// <summary>
    /// Security review #118 (Dec 14, 2026): the names read by the steps still to come after <paramref name="currentNodeId"/>
    /// (conditions, calculated steps, and who later approval, chain and task steps ask). A correction made at the
    /// current step must not change them, or it could skip a later approval or pick a different approver.
    /// </summary>
    public static HashSet<string> LaterRoutingNames(FlowDefinition flow, string? currentNodeId)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (currentNodeId is null) return names;
        var later = new HashSet<string>();
        var queue = new Queue<string>(new[] { currentNodeId });
        while (queue.Count > 0)
        {
            var id = queue.Dequeue();
            foreach (var edge in flow.Edges.Where(e => e.From == id))
                if (edge.To != currentNodeId && later.Add(edge.To)) queue.Enqueue(edge.To);
        }
        Collect(flow, later, null, names, includeTasks: true);
        return names;
    }

    private static void Collect(FlowDefinition flow, HashSet<string> nodeIds, string? skipStepOf, HashSet<string> names, bool includeTasks = false)
    {
        // Calculated steps anywhere in the flow: a condition may read one set elsewhere.
        // Scan fix: a list, not a dictionary: two branches may each set the same name, and both count.
        var variables = flow.Nodes.Where(n => n.Type == NodeTypes.SetVariable)
            .Select(n => (Name: n.Get("name").Trim(), Expression: n.Get("expression"))).ToList();
        foreach (var node in flow.Nodes.Where(n => nodeIds.Contains(n.Id)))
        {
            switch (node.Type)
            {
                case NodeTypes.Condition:
                    AddFormula(names, node.Get("expression"));
                    break;
                case NodeTypes.Approval:
                case NodeTypes.ApprovalChain:
                    // The step being returned to works out its approvers again on its own (a chain keeps
                    // approvals only for steps that are unchanged), so only the steps before it count here.
                    if (node.Id == skipStepOf) break;
                    names.UnionWith(StepNames(node));
                    break;
                case NodeTypes.Task when includeTasks:
                    names.UnionWith(StepNames(node));
                    break;
                case NodeTypes.Memo when includeTasks:
                    // Scan fix: who checks a memo's wording is worked out when the step runs, like a task's assignees.
                    foreach (var expression in Template.GetExpressionsLenient(node.Get("reviewers"))) AddFormula(names, expression);
                    break;
            }
        }
        // A condition on a calculated step ("needs_board") really depends on what that step reads.
        for (var pass = 0; pass < 10; pass++)
        {
            var added = false;
            foreach (var (name, expression) in variables)
                if (names.Contains(name))
                    foreach (var read in References(expression))
                        added |= names.Add(read);
            if (!added) break;
        }
    }

    /// <summary>
    /// The names a step's own settings read to work out who is asked (approvers, chain, department, assignees).
    /// Not its instructions, due date, reminders, escalation or which answers it may correct.
    /// </summary>
    public static HashSet<string> StepNames(NodeDef node)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in node.Config)
        {
            if (key is "instructions" or "dueDate" or "dueNotify" or "remindDays" or "escalateDays" or "escalateTo" or AnswerCorrections.ConfigKey) continue;
            if (key is "chainField" or "departmentField") { if (!string.IsNullOrWhiteSpace(value)) names.Add(value.Trim()); continue; }
            foreach (var expression in Template.GetExpressionsLenient(value)) AddFormula(names, expression);   // an unclosed {{ must not throw
        }
        return names;
    }

    private static void AddFormula(HashSet<string> names, string? source)
    {
        foreach (var name in References(source)) names.Add(name);
    }

    private static IEnumerable<string> References(string? source) =>
        Formula.TryParse(source, out var formula, out _) && formula is not null ? formula.References : Enumerable.Empty<string>();

    /// <summary>
    /// Why approvals already given must be asked for again, or an empty list when they can stand.
    /// <paramref name="fields"/> are the request's own fields (form and tasks) as they were answered.
    /// </summary>
    public static List<string> Reasons(FlowDefinition flow, string? currentNodeId, IEnumerable<FieldDef> fields,
        IDictionary<string, object?> before, IDictionary<string, object?> after)
    {
        var list = fields.Where(f => !FieldTypes.IsLayout(f.Type) && !string.IsNullOrWhiteSpace(f.Key)).ToList();
        var reasons = Increased(list, before, after).Select(f => $"{Label(f)} went up").ToList();
        var routing = RoutingNames(flow, currentNodeId);
        foreach (var field in list.Where(f => routing.Contains(f.Key)))
        {
            var changed = !SameAnswer(field, before.TryGetValue(field.Key, out var o) ? o : null, after.TryGetValue(field.Key, out var n) ? n : null);
            if (changed && !reasons.Contains($"{Label(field)} went up")) reasons.Add($"{Label(field)} changed");
        }
        return reasons;
    }

    /// <summary>A field as people see it: its label, or its key (answer corrections use this too).</summary>
    internal static string Label(FieldDef field) => string.IsNullOrWhiteSpace(field.Label) ? field.Key : field.Label.Trim();
}
