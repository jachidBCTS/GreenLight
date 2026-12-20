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
        var held = Requests.DetailModel.HeldByWorksheet(all);
        foreach (var f in all.Where(f => !held.Contains(f.Key)))
        {
            if (Requests.DetailModel.LayoutEntry(f, all, _ => "", out var entry))
            {
                if (entry is not null) Fields.Add(entry);
                continue;
            }
            Fields.Add(new Answer(f.Label, "") { Blank = true, Half = Requests.DetailModel.IsHalf(f) });
        }
    }
}
