using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using SchoolFlow.Web.Data;
using SchoolFlow.Web.Services;

namespace SchoolFlow.Web.Pages.Account;

/// <summary>Ends "View as" (queue #29). Reached from the bar at the top while viewing, so the page's own user is the person being viewed.</summary>
public class StopViewAsModel : PageModel
{
    public IActionResult OnGet() => Redirect("/");

    public async Task<IActionResult> OnPostAsync([FromServices] AppDbContext db, [FromServices] AuditService audit)
    {
        var session = ViewAsService.Current(HttpContext);
        ViewAsService.Stop(HttpContext);
        if (session is not null)
        {
            audit.Record(session.AdminEmail, session.AdminName, "viewas.stopped", session.TargetEmail, $"Stopped viewing Greenlight as {session.TargetName}.");
            await db.SaveChangesAsync();
        }
        TempData["Flash"] = "You are back to your own view.";
        return Redirect("/Admin/ViewAs");
    }
}
