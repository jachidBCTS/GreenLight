using System.Text.Json;
using SchoolFlow.Core;

namespace SchoolFlow.Web.Services;

/// <summary>
/// Reading a workflow file (made by Export, or by the form designer skill), for a new workflow (Workflows → Import) and,
/// queue #129, for replacing the draft of an existing one.
/// </summary>
public static class WorkflowImport
{
    public const int MaxFileBytes = 600_000;

    public sealed record ImportFile(string Name, string Description, string Category, string Color, WorkflowDefinition Definition);

    /// <summary>Reads a workflow file; returns null and a plain reason when it is not one.</summary>
    public static ImportFile? Read(string text, out string? error)
    {
        error = null;
        try
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("schoolflow", out _)
                || !root.TryGetProperty("definition", out var definition) || definition.ValueKind != JsonValueKind.Object)
            {
                error = "That is not a Greenlight workflow file.";
                return null;
            }
            string Text(string property) => root.TryGetProperty(property, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()!.Trim() : "";
            return new ImportFile(Text("name"), Text("description"), Text("category"), Text("color"), Json.ParseDefinition(definition.GetRawText()));
        }
        catch (JsonException)
        {
            error = "That file could not be read as a workflow.";
            return null;
        }
    }

    /// <summary>A field whose answers saved drafts (and the builder) would lose.</summary>
    public sealed record GoneField(string Key, string Label);

    /// <summary>What replacing the draft with a file does (queue #129).</summary>
    public sealed class Outcome
    {
        public WorkflowDefinition Definition { get; init; } = new();
        /// <summary>Answer fields of the current draft or the live version that the file does not have.</summary>
        public List<GoneField> Gone { get; } = new();
        /// <summary>This site's own settings that were kept because the file leaves them blank, in plain words.</summary>
        public List<string> Kept { get; } = new();
    }

    /// <summary>The keys that hold answers: form fields and Task step fields (layout pieces hold none).</summary>
    private static IEnumerable<FieldDef> AnswerFields(WorkflowDefinition def) =>
        def.Form.Fields.Concat(def.Flow.Nodes.Where(n => n.Type == NodeTypes.Task).SelectMany(n => n.Fields ?? new()))
            .Where(f => f.Key.Length > 0 && !FieldTypes.IsLayout(f.Type));

    /// <summary>Site-specific step settings (numbers of this site's records) that a file usually leaves blank.</summary>
    private static readonly (string Key, string Source, string SourceValue, string Words)[] SiteStepSettings =
    {
        ("chainId", "chainSource", "template", "approval chain template"),
        ("departmentId", "departmentSource", "fixed", "department"),
    };

    /// <summary>
    /// The file's definition, with what belongs to this site carried over from the current draft where the file leaves it
    /// blank: "when finished, also email", the PDF folder and its file name, and the chain template / department a step
    /// with the same id uses. Name, description, category, colour, owners, who can submit and the letterhead are not
    /// part of the definition, so they stay as they are.
    /// </summary>
    public static Outcome Merge(WorkflowDefinition current, WorkflowDefinition? live, WorkflowDefinition file)
    {
        // A fresh copy, so the caller's object is not changed.
        var def = Json.ParseDefinition(Json.Serialize(file));
        var result = new Outcome { Definition = def };

        void KeepForm(Func<FormDefinition, string?> get, Action<FormDefinition, string> set, string words)
        {
            var mine = get(current.Form);
            if (string.IsNullOrWhiteSpace(get(def.Form)) && !string.IsNullOrWhiteSpace(mine))
            {
                set(def.Form, mine);
                result.Kept.Add(words);
            }
        }
        KeepForm(f => f.NotifyWhenDone, (f, v) => f.NotifyWhenDone = v, "“When finished, also email”");
        KeepForm(f => f.SavePdfFolder, (f, v) => f.SavePdfFolder = v, "the folder finished PDFs are saved to");
        KeepForm(f => f.SavePdfName, (f, v) => f.SavePdfName = v, "the saved PDF's file name");

        var before = current.Flow.Nodes.GroupBy(n => n.Id).ToDictionary(g => g.Key, g => g.First());
        foreach (var node in def.Flow.Nodes)
        {
            if (!before.TryGetValue(node.Id, out var old) || old.Type != node.Type) continue;
            foreach (var (key, source, sourceValue, words) in SiteStepSettings)
            {
                if (node.Get(source) != sourceValue || node.Get(key).Trim().Length > 0 || old.Get(source) != sourceValue || old.Get(key).Trim().Length == 0) continue;
                node.Config[key] = old.Get(key);
                result.Kept.Add($"the {words} chosen on “{(string.IsNullOrWhiteSpace(node.Label) ? node.Id : node.Label)}”");
            }
        }

        var now = AnswerFields(def).Select(f => f.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var f in AnswerFields(current).Concat(live is null ? Enumerable.Empty<FieldDef>() : AnswerFields(live)))
            if (!now.Contains(f.Key) && result.Gone.All(g => g.Key != f.Key))
                result.Gone.Add(new GoneField(f.Key, string.IsNullOrWhiteSpace(f.Label) ? f.Key : f.Label));
        return result;
    }
}
