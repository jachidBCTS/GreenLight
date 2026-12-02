using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using SchoolFlow.Core;
using SchoolFlow.Web.Data;

namespace SchoolFlow.Web.Pages;

public class StartModel : PageModel
{
    private readonly AppDbContext _db;
    public StartModel(AppDbContext db) => _db = db;

    public Workflow Workflow { get; private set; } = null!;
    public string FormJson { get; private set; } = "{}";
    /// <summary>Set when the form is outside its opening dates; the form is then not shown.</summary>
    public string? ClosedMessage { get; private set; }
    /// <summary>The form's letterhead image, if it has one.</summary>
    public string? LetterheadUrl { get; private set; }
    /// <summary>Testing the draft (queue #28): /Start/{id}?test=1, for the workflow's owners and admins.</summary>
    public bool Test { get; private set; }
    /// <summary>When testing: why the draft cannot be tested yet (the checker found problems).</summary>
    public string? TestProblem { get; private set; }

    public async Task<IActionResult> OnGetAsync(int id, string? test)
    {
        Test = test is "1" or "true";
        var workflow = await _db.Workflows.AsNoTracking().FirstOrDefaultAsync(w => w.Id == id);
        if (workflow is null) return NotFound();
        FormDefinition form;
        if (Test)
        {
            if (!SchoolFlow.Web.Services.AccessService.CanManage(User, workflow)) return NotFound();
            var draft = SchoolFlow.Core.Workflows.ApproverSignatures.LockForRequester(Json.ParseDefinition(workflow.DraftJson));
            if (draft.Trigger.Type != TriggerTypes.Form) return NotFound();
            var problems = SchoolFlow.Core.Workflows.DefinitionValidator.Validate(draft).Count(i => i.IsError);
            if (problems > 0) TestProblem = $"The checker found {problems} problem{(problems == 1 ? "" : "s")} in the draft. Fix {(problems == 1 ? "it" : "them")} in the builder, then test again.";
            form = draft.Form; // opening dates are not applied to a test
        }
        else
        {
            if (!workflow.IsLive || workflow.TriggerType != TriggerTypes.Form
                || !SchoolFlow.Web.Services.AccessService.CanSubmit(User, workflow)) return NotFound();
            form = SchoolFlow.Core.Workflows.ApproverSignatures.LockForRequester(Json.ParseDefinition(workflow.PublishedJson!)).Form;
            ClosedMessage = form.ClosedMessage(DateTime.Today);
        }
        Workflow = workflow;
        LetterheadUrl = await SchoolFlow.Web.Services.Letterhead.UrlAsync(_db, id);
        // Only the form part goes to the browser; the flow (approver rules, ticket templates) stays on the server.
        // "<" is escaped so field text can never close the surrounding <script> element.
        FormJson = Json.Serialize(form).Replace("<", "\\u003c");
        return Page();
    }
}
