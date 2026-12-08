using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using SchoolFlow.Web.Data;
using SchoolFlow.Web.Services;

namespace SchoolFlow.Web.Pages.Admin;

/// <summary>
/// Queue #105 (owner, Dec 7, 2026): secretaries and principals who may read and print every request sent by staff in
/// their building(s). The buildings are the locations on the district's staff list.
/// </summary>
public class BuildingViewersModel : PageModel
{
    private readonly AppDbContext _db;
    private readonly AuditService _audit;
    private readonly IStaffDirectory _staff;

    public BuildingViewersModel(AppDbContext db, AuditService audit, IStaffDirectory staff)
    {
        _db = db;
        _audit = audit;
        _staff = staff;
    }

    /// <summary>One set of building checkboxes (the add form is 0, each viewer's row 1, 2…).</summary>
    public sealed record BuildingPick(List<(string District, List<string> Buildings)> Choices, List<string> Selected, int Form);
    public BuildingPick Pick(List<string>? selected, int form) => new(Choices, selected ?? new List<string>(), form);

    public sealed record Viewer(string Email, string Name, List<string> Buildings, DateTime LastSeenAt);

    public List<Viewer> Viewers { get; private set; } = new();
    /// <summary>The buildings that can be chosen, by district (from the staff list, plus any already given).</summary>
    public List<(string District, List<string> Buildings)> Choices { get; private set; } = new();
    public string? StaffProblem { get; private set; }
    public List<string> HiddenForms { get; private set; } = new();

    public async Task OnGetAsync(CancellationToken ct)
    {
        var rows = await _db.BuildingViewers.AsNoTracking().OrderBy(v => v.Email).ThenBy(v => v.Building).ToListAsync(ct);
        var emails = rows.Select(r => r.Email).Distinct().ToList();
        var users = await _db.Users.AsNoTracking().Where(u => emails.Contains(u.Email)).ToDictionaryAsync(u => u.Email, ct);
        Viewers = rows.GroupBy(r => r.Email).Select(g => new Viewer(g.Key, users.TryGetValue(g.Key, out var u) ? u.Name : "",
                g.Select(r => r.Building).ToList(), users.TryGetValue(g.Key, out var seen) ? seen.LastSeenAt : default))
            .OrderBy(v => v.Name.Length == 0).ThenBy(v => v.Name).ThenBy(v => v.Email).ToList();
        var places = await PlacesAsync(ct);
        var given = rows.Select(r => r.Building).Where(b => !places.Any(p => string.Equals(p.Location, b, StringComparison.OrdinalIgnoreCase)));
        Choices = places.GroupBy(p => p.District.Length > 0 ? p.District : "Other", StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key).Select(g => (g.Key, g.Select(p => p.Location).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(l => l).ToList())).ToList();
        var extra = given.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(b => b).ToList();
        if (extra.Count > 0) Choices.Add(("No longer on the staff list", extra));
        var hidden = await Buildings.HiddenWorkflowIdsAsync(_db, ct);
        HiddenForms = await _db.Workflows.AsNoTracking().Where(w => hidden.Contains(w.Id)).OrderBy(w => w.Name).Select(w => w.Name).ToListAsync(ct);
    }

    private async Task<List<(string District, string Location)>> PlacesAsync(CancellationToken ct)
    {
        if (!_staff.IsConfigured) { StaffProblem = "The staff list is not connected, so there are no buildings to choose from."; return new(); }
        try
        {
            return (await _staff.PlacesAsync(ct)).Where(p => !string.IsNullOrWhiteSpace(p.Location) && p.Location.Trim().Length <= Buildings.MaxNameLength)
                .Select(p => ((p.District ?? "").Trim(), p.Location.Trim())).ToList();
        }
        catch (Exception ex) when (ex is Microsoft.Data.SqlClient.SqlException or InvalidOperationException)
        {
            StaffProblem = "The staff list could not be read just now, so only buildings already given can be chosen.";
            return new();
        }
    }

    private IActionResult Flash(string message, bool ok)
    {
        TempData["Flash"] = message;
        if (!ok) TempData["FlashKind"] = "bad";
        return RedirectToPage();
    }

    /// <summary>Gives a person these buildings (added to any they already have).</summary>
    public Task<IActionResult> OnPostAddAsync(string? email, string[]? buildings, CancellationToken ct) => SaveAsync(email, buildings, add: true, ct);

    /// <summary>Sets exactly which buildings a person watches (none removes them).</summary>
    public Task<IActionResult> OnPostSaveAsync(string? email, string[]? buildings, CancellationToken ct) => SaveAsync(email, buildings, add: false, ct);

    public Task<IActionResult> OnPostRemoveAsync(string? email, CancellationToken ct) => SaveAsync(email, Array.Empty<string>(), add: false, ct);

    private async Task<IActionResult> SaveAsync(string? email, string[]? buildings, bool add, CancellationToken ct)
    {
        email = (email ?? "").Trim().ToLowerInvariant();
        if (email.Length == 0 || email.Length > 320 || !System.Text.RegularExpressions.Regex.IsMatch(email, @"^[^@\s]+@[^@\s]+\.[^@\s]+$"))
            return Flash("Enter the person's email address.", false);
        // Only buildings offered on the page: the staff list's, or ones already given to someone.
        await OnGetAsync(ct);
        var offered = Choices.SelectMany(c => c.Buildings).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var chosen = (buildings ?? Array.Empty<string>()).Select(b => (b ?? "").Trim()).Where(b => b.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (chosen.Any(b => !offered.Contains(b))) return Flash("Choose buildings from the list.", false);
        if (add && chosen.Count == 0) return Flash("Tick at least one building.", false);

        var rows = await _db.BuildingViewers.Where(v => v.Email == email).ToListAsync(ct);
        var before = rows.Select(r => r.Building).ToList();
        var keep = add ? before.Concat(chosen).Distinct(StringComparer.OrdinalIgnoreCase).ToList() : chosen;
        _db.BuildingViewers.RemoveRange(rows.Where(r => !keep.Contains(r.Building, StringComparer.OrdinalIgnoreCase)));
        foreach (var building in keep.Where(b => !before.Contains(b, StringComparer.OrdinalIgnoreCase)))
            _db.BuildingViewers.Add(new BuildingViewer { Email = email, Building = offered.First(o => string.Equals(o, building, StringComparison.OrdinalIgnoreCase)),
                CreatedAt = DateTime.UtcNow, CreatedBy = User.Email() });
        var after = keep.OrderBy(b => b).ToList();
        if (after.SequenceEqual(before.OrderBy(b => b), StringComparer.OrdinalIgnoreCase)) return Flash("Nothing was changed.", true);
        _audit.Record(User, "buildings.viewer", email, after.Count == 0 ? $"Removed (had: {string.Join(", ", before)})."
            : $"Buildings: {string.Join(", ", after)}" + (before.Count > 0 ? $" (was: {string.Join(", ", before)})." : "."));
        await _db.SaveChangesAsync(ct);
        return Flash(after.Count == 0 ? $"{email} no longer sees any building's requests." : $"{email} now sees requests from {string.Join(", ", after)}.", true);
    }
}
