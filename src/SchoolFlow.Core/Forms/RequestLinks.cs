using SchoolFlow.Core.Expressions;

namespace SchoolFlow.Core.Forms;

/// <summary>
/// Queue #107 (owner, Dec 8, 2026): "Earlier request" fields. The answer is a copy of the picked request's answers as
/// they were when the form was sent (formulas read them as <c>travel.trip_name</c>), plus <c>_id</c>, <c>_title</c>,
/// <c>_date</c> and <c>_workflow</c>. Field keys start with a letter, so these never clash with an answer.
/// </summary>
public static class RequestLinks
{
    public const string IdKey = "_id", TitleKey = "_title", DateKey = "_date", WorkflowKey = "_workflow";

    /// <summary>Answers never copied from an earlier request: student IDs (student data stays per person), files,
    /// signatures, approval chains and other links. "Never copy" is about starting a new request of the SAME form from an
    /// old one (a trip date changes every time); a linked request is the same trip, so its dates are exactly what is wanted.</summary>
    public static bool IsCopyable(FieldDef field) =>
        !FieldTypes.IsLayout(field.Type)
        && field.Type is not (FieldTypes.Student or FieldTypes.Attachments or FieldTypes.Signature or FieldTypes.ApprovalChain or FieldTypes.Request);

    /// <summary>The request number an answer names: a number, or a link answer's <c>_id</c>. Null for none.</summary>
    public static int? IdOf(object? raw)
    {
        var value = Values.Normalize(raw);
        if (value is Dictionary<string, object?> dict) value = Values.Normalize(dict.GetValueOrDefault(IdKey));
        if (value is string text && int.TryParse(text.Trim().TrimStart('#'), out var parsed)) return parsed > 0 ? parsed : null;
        return Values.TryToNumber(value, out var n) && n > 0 && n <= int.MaxValue && n == decimal.Truncate(n) ? (int)n : null;
    }

    /// <summary>The answers of a request's form that may be copied (from its stored answers).</summary>
    public static Dictionary<string, object?> Snapshot(FormDefinition form, IDictionary<string, object?> context)
    {
        var answers = Values.NewDict();
        foreach (var f in form.Fields.Where(f => !string.IsNullOrWhiteSpace(f.Key) && IsCopyable(f)))
            if (context.TryGetValue(f.Key, out var v) && !Values.IsBlank(v)) answers[f.Key] = v;
        return answers;
    }

    /// <summary>The answer stored for a linked request.</summary>
    public static Dictionary<string, object?> Value(LinkedRequest linked)
    {
        var value = Values.NewDict();
        foreach (var kv in linked.Answers) if (!kv.Key.StartsWith('_')) value[kv.Key] = kv.Value;
        value[IdKey] = (decimal)linked.Id;
        value[TitleKey] = linked.Title;
        value[DateKey] = linked.Sent.ToString("yyyy-MM-dd");
        value[WorkflowKey] = linked.Workflow;
        return value;
    }

    /// <summary>The copied answers in a stored link answer (everything but the <c>_</c> keys).</summary>
    public static Dictionary<string, object?> AnswersIn(Dictionary<string, object?> value)
    {
        var answers = Values.NewDict();
        foreach (var kv in value) if (!kv.Key.StartsWith('_')) answers[kv.Key] = kv.Value;
        return answers;
    }

    /// <summary>
    /// Which answers on the new form picking this request fills in: fields with the same key on both forms, of the same
    /// type (or text taking a text, choice or email answer). Read-only and worked-out fields are left alone. The person
    /// can still change what was filled in; the server checks the answers again like any other.
    /// </summary>
    public static Dictionary<string, object?> Fill(FormDefinition form, FormDefinition linkedForm, IReadOnlyDictionary<string, object?> answers)
    {
        var fill = Values.NewDict();
        var sources = new Dictionary<string, FieldDef>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in linkedForm.Fields.Where(f => !string.IsNullOrWhiteSpace(f.Key) && IsCopyable(f))) sources.TryAdd(f.Key, f);
        foreach (var target in form.Fields.Where(f => !string.IsNullOrWhiteSpace(f.Key)))
        {
            if (!IsCopyable(target) || target.IsReadOnly || target.Type is FieldTypes.Calculated or FieldTypes.PerDiem) continue;
            if (!sources.TryGetValue(target.Key, out var source) || !Fits(target.Type, source.Type)) continue;
            var value = answers.FirstOrDefault(kv => string.Equals(kv.Key, target.Key, StringComparison.OrdinalIgnoreCase)).Value;
            if (!Values.IsBlank(value)) fill[target.Key] = value;
        }
        return fill;
    }

    /// <summary>The field keys picking a request of <paramref name="linkedForm"/> would fill in (for the builder).</summary>
    public static List<string> Matching(FormDefinition form, FormDefinition linkedForm)
    {
        var sources = linkedForm.Fields.Where(f => !string.IsNullOrWhiteSpace(f.Key) && IsCopyable(f))
            .GroupBy(f => f.Key, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        return form.Fields.Where(t => !string.IsNullOrWhiteSpace(t.Key) && IsCopyable(t) && !t.IsReadOnly && t.Type is not (FieldTypes.Calculated or FieldTypes.PerDiem)
                && sources.TryGetValue(t.Key, out var s) && Fits(t.Type, s.Type)).Select(t => t.Key).ToList();
    }

    private static bool Fits(string target, string source) =>
        target == source || (target is FieldTypes.Text or FieldTypes.TextArea && source is FieldTypes.Text or FieldTypes.TextArea or FieldTypes.Select or FieldTypes.Radio or FieldTypes.Email);

    /// <summary>Checks a link answer against the requests the person may link; null directory (preview, tests, the server
    /// working out stored answers again) keeps a well-formed answer as given.</summary>
    internal static object? Normalize(string key, object? raw, LinkDirectory? links, List<string> errors)
    {
        if (Values.IsBlank(raw)) return null;
        var id = IdOf(raw);
        if (id is null)
        {
            errors.Add("Pick one of your requests from the list.");
            return null;
        }
        if (links is null)
        {
            if (Values.Normalize(raw) is Dictionary<string, object?> given) return given;
            var bare = Values.NewDict();
            bare[IdKey] = (decimal)id.Value;
            return bare;
        }
        if (!links.ByField.TryGetValue(key, out var linked) || linked.Id != id.Value)
        {
            errors.Add("That request is not one you can pick here. Choose one from the list.");
            return null;
        }
        return Value(linked);
    }
}
