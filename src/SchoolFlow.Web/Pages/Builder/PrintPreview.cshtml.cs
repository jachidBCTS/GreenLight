using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using SchoolFlow.Core;
using SchoolFlow.Web.Data;
using SchoolFlow.Web.Services;
using Answer = SchoolFlow.Web.Pages.Requests.DetailModel.Answer;

namespace SchoolFlow.Web.Pages.Builder;

/// <summary>
/// Queue #133: the saved draft's form laid out as its printout would be — every question as an empty box, every page
/// break starting a new printed page — so page breaks can be placed before anyone fills the form in. Same layout as
/// the request printout (<c>_PrintForm</c>); fields with a "show only when" rule are all shown. Builders and the
/// workflow's owners only, like the builder itself.
/// </summary>
public class PrintPreviewModel : PageModel
{
    private readonly AppDbContext _db;

    public PrintPreviewModel(AppDbContext db) => _db = db;

    public int Id { get; private set; }
    public string Name { get; private set; } = "";
    public string? LetterheadUrl { get; private set; }
    public List<Answer> Fields { get; } = new();
    public bool HasSignatureField { get; private set; }

    public async Task<IActionResult> OnGetAsync(int id)
    {
        var workflow = await _db.Workflows.AsNoTracking().FirstOrDefaultAsync(w => w.Id == id);
        if (workflow is null || !AccessService.CanManage(User, workflow)) return NotFound();
        var def = Json.ParseDefinition(workflow.DraftJson);
        if (def.Trigger.Type != TriggerTypes.Form) return NotFound();
        Id = id;
        Name = workflow.Name;
        LetterheadUrl = await Letterhead.UrlAsync(_db, id);
        var placed = new HashSet<string>(def.Form.Fields.Where(f => f.Type == FieldTypes.TaskAnswer).Select(f => (f.Source ?? "").Trim()), StringComparer.OrdinalIgnoreCase);
        Add(def.Form.Fields);
        // What task steps add later, under the step's name (as on a finished request's printout).
        foreach (var node in def.Flow.Nodes.Where(n => n.Type == NodeTypes.Task && n.Fields is { Count: > 0 }))
        {
            var rest = node.Fields!.Where(f => !placed.Contains(f.Key)).ToList();
            if (rest.Count == 0) continue;
            Fields.Add(new Answer(string.IsNullOrWhiteSpace(node.Label) ? "Task" : node.Label, "Filled in by this task step", Heading: true));
            Add(rest);
        }
        HasSignatureField = def.Form.Fields.Any(f => f.Type == FieldTypes.Signature);
        return Page();
    }

    private void Add(List<FieldDef> all)
    {
        var byKey = new Dictionary<string, FieldDef>(StringComparer.OrdinalIgnoreCase);
        foreach (var x in all.Where(x => !string.IsNullOrWhiteSpace(x.Key))) byKey.TryAdd(x.Key, x);
        var held = all.Where(x => x.Type == FieldTypes.Worksheet).SelectMany(x => x.Rows ?? new List<WorksheetRow>())
            .SelectMany(r => r.FieldKeys()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var f in all)
        {
            if (held.Contains(f.Key)) continue;
            switch (f.Type)
            {
                case FieldTypes.Section or FieldTypes.Page:
                    Fields.Add(new Answer(f.Label, f.Help ?? "") { Kind = f.Type == FieldTypes.Page ? "page" : "section" });
                    continue;
                case FieldTypes.Break:
                    Fields.Add(new Answer("", "") { Kind = "break" });
                    continue;
                case FieldTypes.Instructions:
                    if (!FieldTypes.IsWarningBlock(f)) Fields.Add(new Answer(f.Label, f.Help ?? "") { Kind = "instructions" });
                    continue;
                case FieldTypes.Worksheet:
                    var title = all.Any(x => x.Type == FieldTypes.Page && x.Label == f.Label) ? "" : f.Label;
                    Fields.Add(new Answer(title, f.Help ?? "") { Kind = "worksheet", Lines = Requests.DetailModel.BuildWorksheetLines(f, byKey, _ => "") });
                    continue;
            }
            Fields.Add(new Answer(f.Label, "")
            {
                Blank = true,
                Half = f.Width == "half" && f.Type is not (FieldTypes.Table or FieldTypes.TextArea or FieldTypes.ApprovalChain or FieldTypes.Attachments),
            });
        }
    }
}
