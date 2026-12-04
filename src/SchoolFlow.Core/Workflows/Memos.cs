using SchoolFlow.Core.Expressions;

namespace SchoolFlow.Core.Workflows;

/// <summary>
/// The memo a "Make memo" step fills in (queue #58, owner Dec 2, 2026: one layout, the interoffice memo the board
/// resolution needs). Every text accepts {{formula}} placeholders; a paragraph can be shown only when a rule matches.
/// </summary>
public sealed class MemoDef
{
    /// <summary>A letterhead from the library (queue #72); null for the form's own letterhead.</summary>
    public int? Letterhead { get; set; }
    /// <summary>Bold line under the letterhead, e.g. the district's name.</summary>
    public string? Heading { get; set; }
    /// <summary>Line under the heading; blank for "Interoffice Memorandum".</summary>
    public string? Subheading { get; set; }
    public string? To { get; set; }
    public string? From { get; set; }
    /// <summary>
    /// Queue #65: TO/FROM from the staff list — email addresses (or {{field}}, [Team]); each becomes "Name, Title"
    /// from the staff list when the memo is made. When set, it is used instead of the typed line.
    /// </summary>
    public string? ToPeople { get; set; }
    public string? FromPeople { get; set; }
    /// <summary>Blank for the day the memo is made.</summary>
    public string? Date { get; set; }
    public string? Re { get; set; }
    /// <summary>
    /// The "Administratively Approved" line: whoever approved this step signs it with their name, title and date.
    /// "nodeId" for an approval step; "nodeId:1", "nodeId:2", … or "nodeId:final" for a position of an approval chain.
    /// Blank for no line.
    /// </summary>
    public string? ApprovedBy { get; set; }
    /// <summary>The line's words; blank for "Administratively Approved:".</summary>
    public string? ApprovedLabel { get; set; }
    public List<MemoParagraph> Paragraphs { get; set; } = new();
}

public sealed class MemoParagraph
{
    public string Text { get; set; } = "";
    /// <summary>Formula: the paragraph is only included when it is true. Blank = always.</summary>
    public string? When { get; set; }
}

/// <summary>
/// A piece of a made memo: text, fixed when the memo was made (<see cref="T"/>), or a formula worked out each time the
/// memo is shown (<see cref="F"/>). Only placeholders that use student details stay formulas, because a request keeps
/// nothing about a student but the number (owner's rule): the initials are looked up from the roster when shown.
/// </summary>
public sealed class MemoPart
{
    public string? T { get; set; }
    public string? F { get; set; }
}

public sealed class MemoLine
{
    public string Label { get; set; } = "";
    public List<MemoPart> Parts { get; set; } = new();
    /// <summary>Queue #65: people from the staff list; the web app fills <see cref="Parts"/> with "Name, Title" for each.</summary>
    public List<string>? Emails { get; set; }
}

/// <summary>Who signed the "Administratively Approved" line.</summary>
public sealed class MemoApproval
{
    public string Label { get; set; } = "";
    /// <summary>Queue #66: the step (or chain position) the line names, so it can be filled in when they approve later.</summary>
    public string Ref { get; set; } = "";
    public string Step { get; set; } = "";
    public string Email { get; set; } = "";
    public string Name { get; set; } = "";
    public string Title { get; set; } = "";
    public DateTime? At { get; set; }
}

/// <summary>A memo as it was made: kept with the request, so later edits to the workflow or answers never change it.</summary>
public sealed class FrozenMemo
{
    public string NodeId { get; set; } = "";
    public string Title { get; set; } = "";
    /// <summary>Made, but waiting for someone to check the wording (queue #59).</summary>
    public bool Draft { get; set; }
    /// <summary>The library letterhead the step chose when the memo was made (queue #72); null for the form's.</summary>
    public int? LetterheadId { get; set; }
    public List<MemoPart> Heading { get; set; } = new();
    public List<MemoPart> Subheading { get; set; } = new();
    public List<MemoLine> Header { get; set; } = new();
    public MemoApproval? Approved { get; set; }
    public List<List<MemoPart>> Paragraphs { get; set; } = new();

    /// <summary>Whether any part is worked out when shown (student details).</summary>
    public bool HasLiveParts() =>
        Heading.Concat(Subheading).Concat(Header.SelectMany(l => l.Parts)).Concat(Paragraphs.SelectMany(p => p)).Any(p => p.F is not null);
}

public static class Memos
{
    public const string DefaultSubheading = "Interoffice Memorandum";
    public const string DefaultApprovedLabel = "Administratively Approved:";
    public const string DefaultDate = "{{TEXT(TODAY(), \"MM/dd/yyyy\")}}";
    public const int MaxParagraphs = 40, MaxParagraphLength = 4000;

    /// <summary>Fills in a memo from the request as it is now.</summary>
    /// <param name="people">Turns a TO/FROM staff-list setting into addresses (the engine's people rules).</param>
    public static FrozenMemo Freeze(NodeDef node, FlowDefinition flow, IReadOnlyDictionary<string, object?> context, Scope scope, ISet<string> privateKeys,
        Func<string, List<string>>? people = null)
    {
        var def = node.Memo ?? new MemoDef();
        var memo = new FrozenMemo
        {
            NodeId = node.Id,
            LetterheadId = def.Letterhead,
            Title = string.IsNullOrWhiteSpace(node.Label) ? "Memo" : node.Label!.Trim(),
            Heading = Parts(def.Heading, scope, privateKeys),
            Subheading = Parts(string.IsNullOrWhiteSpace(def.Subheading) ? DefaultSubheading : def.Subheading, scope, privateKeys),
        };
        foreach (var (label, text, who) in new[] { ("TO:", def.To, def.ToPeople), ("FROM:", def.From, def.FromPeople),
                     ("DATE:", string.IsNullOrWhiteSpace(def.Date) ? DefaultDate : def.Date, null), ("RE:", def.Re, null) })
        {
            if (!string.IsNullOrWhiteSpace(who) && people is not null)
            {
                var emails = people(who!).Take(20).ToList();
                if (emails.Count > 0)
                {
                    // Until the web app looks the names up, the line shows the addresses.
                    memo.Header.Add(new MemoLine { Label = label, Emails = emails, Parts = { new MemoPart { T = string.Join("; ", emails) } } });
                    continue;
                }
            }
            var parts = Parts(text, scope, privateKeys);
            if (parts.Count > 0) memo.Header.Add(new MemoLine { Label = label, Parts = parts });
        }
        foreach (var paragraph in def.Paragraphs.Take(MaxParagraphs))
        {
            if (!string.IsNullOrWhiteSpace(paragraph.When))
            {
                bool include;
                try { include = Values.ToBool(Formula.Evaluate(paragraph.When, scope)); }
                catch (ExpressionException ex) { throw new ExpressionException($"A memo paragraph's “Show only when”: {ex.Message}"); }
                if (!include) continue;
            }
            var parts = Parts(paragraph.Text, scope, privateKeys);
            if (parts.Count > 0) memo.Paragraphs.Add(parts);
        }
        if (!string.IsNullOrWhiteSpace(def.ApprovedBy))
        {
            memo.Approved = FindApproval(def.ApprovedBy, flow, context) ?? new MemoApproval();
            memo.Approved.Label = string.IsNullOrWhiteSpace(def.ApprovedLabel) ? DefaultApprovedLabel : def.ApprovedLabel!.Trim();
            memo.Approved.Ref = def.ApprovedBy!.Trim();
        }
        return memo;
    }

    /// <summary>Text with placeholders worked out, except those that use student details (kept as formulas).</summary>
    public static List<MemoPart> Parts(string? template, Scope scope, ISet<string> privateKeys)
    {
        var parts = new List<MemoPart>();
        if (string.IsNullOrWhiteSpace(template)) return parts;
        var text = template.Replace("\r\n", "\n").Trim();
        var sb = new System.Text.StringBuilder();
        void Flush()
        {
            if (sb.Length > 0) parts.Add(new MemoPart { T = sb.ToString() });
            sb.Clear();
        }
        var i = 0;
        while (true)
        {
            var open = text.IndexOf("{{", i, StringComparison.Ordinal);
            if (open < 0) { sb.Append(text, i, text.Length - i); break; }
            var close = text.IndexOf("}}", open + 2, StringComparison.Ordinal);
            if (close < 0) throw new ExpressionException("A {{ placeholder is missing its closing }}");
            sb.Append(text, i, open - i);
            var source = text[(open + 2)..close].Trim();
            if (UsesAny(source, privateKeys))
            {
                Flush();
                parts.Add(new MemoPart { F = source });
            }
            else
            {
                try { sb.Append(Values.ToText(Formula.Evaluate(source, scope))); }
                catch (ExpressionException ex) { throw new ExpressionException($"In {{{{{source}}}}}: {ex.Message}"); }
            }
            i = close + 2;
        }
        Flush();
        return parts.Any(p => p.F is not null || !string.IsNullOrWhiteSpace(p.T)) ? parts : new List<MemoPart>();
    }

    /// <summary>Queue #66: the approved line names a step nobody has approved yet (filled in when they do).</summary>
    public static bool WaitsForApproval(FrozenMemo memo) =>
        memo.Approved is { } line && line.Ref.Length > 0 && line.Email.Length == 0 && line.Name.Length == 0;

    /// <summary>One person on a TO/FROM line: "Name, Title" (either may be missing).</summary>
    public static string PersonLine(string name, string title) =>
        string.Join(", ", new[] { name.Trim(), title.Trim() }.Where(p => p.Length > 0));

    /// <summary>Whether a formula reads any of these names.</summary>
    public static bool UsesAny(string? source, ICollection<string> keys) =>
        keys.Count > 0 && Formula.TryParse(source, out var formula, out _) && formula!.References.Any(keys.Contains);

    /// <summary>Who approved the step (or chain position) the memo's approved line names, and when. Null if nobody has yet.</summary>
    public static MemoApproval? FindApproval(string reference, FlowDefinition flow, IReadOnlyDictionary<string, object?> context)
    {
        var (nodeId, slot) = SplitReference(reference);
        if (nodeId.Length == 0) return null;
        var history = (context.GetValueOrDefault("approvals") as List<object?> ?? new List<object?>()).OfType<Dictionary<string, object?>>()
            .Where(r => Values.ToText(r.GetValueOrDefault("node")) == nodeId && Values.ToBool(r.GetValueOrDefault("approved"))).ToList();
        if (slot is null)
        {
            var last = history.LastOrDefault();
            return last is null ? null : Approval(last, Values.ToText(last.GetValueOrDefault("step")));
        }
        if (context.GetValueOrDefault("chain") is not Dictionary<string, object?> chain || Values.ToText(chain.GetValueOrDefault("node")) != nodeId
            || chain.GetValueOrDefault("steps") is not List<object?> steps) return null;
        var hasFinal = flow.Nodes.FirstOrDefault(x => x.Id == nodeId)?.Get("departmentSource") is "field" or "fixed";
        int index;
        if (slot == ApproverSignatures.Final) index = steps.Count - 1;
        else if (int.TryParse(slot, out var n) && n >= 1) index = n - 1;
        else return null;
        if (index < 0 || index >= steps.Count || steps[index] is not Dictionary<string, object?> step) return null;
        // A numbered position never means the department's final approver, and "final" needs a chain that has one.
        if (slot != ApproverSignatures.Final && hasFinal && index == steps.Count - 1) return null;
        if (slot == ApproverSignatures.Final && !hasFinal) return null;
        if (Values.ToText(step.GetValueOrDefault("status")) != "approved") return null;
        var result = Approval(step, Values.ToText(step.GetValueOrDefault("name")));
        if (result.At is null)
        {
            // Older requests did not keep the time on the chain step: the matching decision in the history has it.
            var match = history.LastOrDefault(r => Values.ToText(r.GetValueOrDefault("by")) == Values.ToText(step.GetValueOrDefault("by")));
            if (match is not null) result.At = ToDateTime(match.GetValueOrDefault("at"));
        }
        return result;
    }

    private static MemoApproval Approval(Dictionary<string, object?> record, string step)
    {
        var email = Values.ToText(record.GetValueOrDefault("email")).Trim().ToLowerInvariant();
        var by = Values.ToText(record.GetValueOrDefault("by")).Trim();
        return new MemoApproval
        {
            Step = step,
            Email = email,
            // "Jane Doe (jane@school.org)" → "Jane Doe" until the name is looked up.
            Name = by.Contains(" (", StringComparison.Ordinal) ? by[..by.IndexOf(" (", StringComparison.Ordinal)] : by,
            At = ToDateTime(record.GetValueOrDefault("at")),
        };
    }

    private static DateTime? ToDateTime(object? value) => value switch
    {
        DateTime dt => dt,
        string s when DateTime.TryParse(s, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var parsed) => parsed,
        _ => null,
    };

    /// <summary>"node" → (node, null); "node:2" → (node, "2"); "node:final" → (node, "final").</summary>
    public static (string NodeId, string? Slot) SplitReference(string? reference)
    {
        var text = (reference ?? "").Trim();
        var colon = text.LastIndexOf(':');
        return colon < 0 ? (text, null) : (text[..colon], text[(colon + 1)..]);
    }

    /// <summary>What a memo's approved line may name: approval steps, and the positions of approval chains.</summary>
    public static bool IsValidApprover(FlowDefinition flow, string reference)
    {
        var (nodeId, slot) = SplitReference(reference);
        var node = flow.Nodes.FirstOrDefault(n => n.Id == nodeId);
        if (node is null) return false;
        if (node.Type == NodeTypes.Approval) return slot is null;
        if (node.Type != NodeTypes.ApprovalChain || slot is null) return false;
        if (slot == ApproverSignatures.Final) return node.Get("departmentSource") is "field" or "fixed";
        return int.TryParse(slot, out var n) && n >= 1 && n <= ApproverSignatures.MaxChainSteps && node.Get("chainSource") is "template" or "field";
    }

    // ---- showing and editing -------------------------------------------------------------

    /// <summary>A part as text: fixed text, or its formula worked out now (<paramref name="live"/>).</summary>
    public static string Show(MemoPart part, Func<string, string> live) => part.F is null ? part.T ?? "" : live(part.F);

    public static string Show(IEnumerable<MemoPart> parts, Func<string, string> live) => string.Concat(parts.Select(p => Show(p, live)));

    /// <summary>A paragraph as the reviewer edits it: student placeholders stay as {{formula}}.</summary>
    public static string ToEditText(IEnumerable<MemoPart> parts) => string.Concat(parts.Select(p => p.F is null ? p.T ?? "" : "{{" + p.F + "}}"));

    /// <summary>
    /// Reads a reviewer's wording back (queue #59). Text is taken as typed; a {{placeholder}} may only be one the
    /// memo already had (the student details), so a reviewer can move or drop them but never add new ones.
    /// A blank paragraph is left out. Returns an error message, or null.
    /// </summary>
    public static string? ApplyEdits(FrozenMemo memo, IReadOnlyList<string> edited)
    {
        if (edited.Count > MaxParagraphs) return $"A memo can have at most {MaxParagraphs} paragraphs.";
        var allowed = memo.Paragraphs.SelectMany(p => p).Concat(memo.Header.SelectMany(l => l.Parts))
            .Where(p => p.F is not null).Select(p => p.F!.Trim()).ToHashSet(StringComparer.Ordinal);
        var result = new List<List<MemoPart>>();
        foreach (var raw in edited)
        {
            var text = (raw ?? "").Replace("\r\n", "\n").Trim();
            if (text.Length == 0) continue;
            if (text.Length > MaxParagraphLength) return $"A paragraph can be at most {MaxParagraphLength} characters.";
            var parts = new List<MemoPart>();
            var i = 0;
            while (true)
            {
                var open = text.IndexOf("{{", i, StringComparison.Ordinal);
                if (open < 0) { if (i < text.Length) parts.Add(new MemoPart { T = text[i..] }); break; }
                var close = text.IndexOf("}}", open + 2, StringComparison.Ordinal);
                if (close < 0) return "A {{ is missing its closing }}. Put back the part filled in from the request, or remove both.";
                if (open > i) parts.Add(new MemoPart { T = text[i..open] });
                var source = text[(open + 2)..close].Trim();
                if (!allowed.Contains(source))
                    return $"“{{{{{source}}}}}” was not in the memo. Only the parts already filled in from the request (shown in {{{{ }}}}) can be used.";
                parts.Add(new MemoPart { F = source });
                i = close + 2;
            }
            result.Add(parts);
        }
        if (result.Count == 0) return "The memo needs at least one paragraph.";
        memo.Paragraphs = result;
        return null;
    }

    // ---- initials ----------------------------------------------------------------------------

    /// <summary>
    /// INITIALS(): a person's initials ("R.J."). A student gives first + last; a list or several values give
    /// "R.J., A.B. and C.D.". Blank values are skipped.
    /// </summary>
    public static string Initials(IEnumerable<object?> values)
    {
        var each = new List<string>();
        void Add(object? value)
        {
            switch (value)
            {
                case null: return;
                case List<object?> list: foreach (var item in list) Add(item); return;
                case Dictionary<string, object?> record:
                {
                    var first = Values.ToText(record.GetValueOrDefault("first")).Trim();
                    var last = Values.ToText(record.GetValueOrDefault("last")).Trim();
                    var name = Values.ToText(record.GetValueOrDefault("name")).Trim();
                    if (first.Length + last.Length > 0) Push(Letters(first) + Letters(last));
                    else Push(NameInitials(name));
                    return;
                }
                // A plain name, e.g. student.name, which the roster writes as "Last, First".
                default: Push(NameInitials(Values.ToText(value).Trim())); return;
            }
        }
        void Push(string initials) { if (initials.Length > 0) each.Add(initials); }
        foreach (var v in values) Add(v);
        return each.Count switch
        {
            0 => "",
            1 => each[0],
            _ => string.Join(", ", each.Take(each.Count - 1)) + " and " + each[^1],
        };
    }

    private static string Letters(string name)
    {
        var word = name.Trim();
        var letter = word.FirstOrDefault(char.IsLetter);
        return letter == default ? "" : char.ToUpperInvariant(letter) + ".";
    }

    /// <summary>"Last, First" (as the roster writes names) gives F.L.; anything else, each word's first letter.</summary>
    private static string NameInitials(string name)
    {
        var comma = name.IndexOf(',');
        return comma < 0 ? Words(name) : Letters(name[(comma + 1)..]) + Letters(name[..comma]);
    }

    private static string Words(string text) =>
        string.Concat(text.Split(new[] { ' ', '\t', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(Letters));
}
