using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using SchoolFlow.Web.Data;
using SchoolFlow.Web.Services;

namespace SchoolFlow.Web.Pages.Admin;

/// <summary>Queue #29: choose a staff member and see Greenlight as they would, read only. Admins only (the Admin folder's rule).</summary>
public class ViewAsModel : PageModel
{
    private readonly AppDbContext _db;
    private readonly AuditService _audit;
    private readonly ViewAsService _viewAs;

    public ViewAsModel(AppDbContext db, AuditService audit, ViewAsService viewAs)
    {
        _db = db;
        _audit = audit;
        _viewAs = viewAs;
    }

    public sealed record Person(string Email, string Name, string Role, DateTime LastSeenAt);
    /// <summary>People who signed in most recently, to pick from.</summary>
    public List<Person> Recent { get; private set; } = new();
    [BindProperty(SupportsGet = true)]
    public string? Email { get; set; }
    public string? Problem { get; private set; }

    public async Task OnGetAsync() =>
        Recent = await _db.Users.AsNoTracking().OrderByDescending(u => u.LastSeenAt).Take(15)
            .Select(u => new Person(u.Email, u.Name, u.Role, u.LastSeenAt)).ToListAsync();

    public async Task<IActionResult> OnPostAsync()
    {
        var email = (Email ?? "").Trim().ToLowerInvariant();
        var target = email.Length == 0 ? null : await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Email == email);
        if (target is null)
        {
            // Greenlight only knows people once they have signed in: their groups and role come from that.
            Problem = email.Length == 0 ? "Enter the person's email address." : $"{email} has not signed in to Greenlight yet, so there is nothing to show as them.";
            await OnGetAsync();
            return Page();
        }
        if (target.Email == User.Email())
        {
            Problem = "That is you.";
            await OnGetAsync();
            return Page();
        }
        _viewAs.Start(HttpContext, User.Email(), target.Email);
        _audit.Record(User, "viewas.started", target.Email, $"Viewing Greenlight as {target.Name} ({target.Email}), read only, for up to {ViewAsService.Lasts.TotalMinutes:0} minutes.");
        await _db.SaveChangesAsync();
        TempData["Flash"] = $"You are now seeing Greenlight as {(target.Name.Length > 0 ? target.Name : target.Email)}. Nothing can be changed until you stop.";
        return Redirect("/");
    }
}
