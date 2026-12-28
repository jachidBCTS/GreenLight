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

    /// <summary>Queue #159: this person may submit the form for another staff member.</summary>
    public bool MaySubmitForOthers { get; private set; }

    public async Task<IActionResult> OnGetAsync(int id, string? test)
    {
        Test = test is "1" or "true";
        var found = await new SchoolFlow.Web.Services.AccessService(_db).FormToFillAsync(User, id, Test);
        if (found is null) return NotFound();
        var (workflow, def) = found.Value;
        var form = def.Form;
        if (Test)
        {
            var problems = SchoolFlow.Core.Workflows.DefinitionValidator.Validate(def).Count(i => i.IsError);
            if (problems > 0) TestProblem = $"The checker found {problems} problem{(problems == 1 ? "" : "s")} in the draft. Fix {(problems == 1 ? "it" : "them")} in the builder, then test again.";
        }
        else ClosedMessage = form.ClosedMessage(DateTime.Today); // opening dates are not applied to a test
        Workflow = workflow;
        LetterheadUrl = await SchoolFlow.Web.Services.Letterhead.UrlAsync(_db, id);
        MaySubmitForOthers = !Test && await HttpContext.RequestServices.GetRequiredService<SchoolFlow.Web.Services.RunService>()
            .MaySubmitForOthersAsync(form, SchoolFlow.Web.Services.UserExtensions.Email(User), HttpContext.RequestAborted);
        form.SubmitForOthers = null;   // names people: not for the browser
        // Only the form part goes to the browser; the flow (approver rules, ticket templates) stays on the server.
        // "<" is escaped so field text can never close the surrounding <script> element.
        FormJson = Json.Serialize(form).Replace("<", "\\u003c");
        return Page();
    }
}
