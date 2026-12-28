using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using SchoolFlow.Web.Data;
using SchoolFlow.Web.Services;

namespace SchoolFlow.Web.Pages.Admin;

/// <summary>
/// Queue #125: People and roles (and the Entra groups that grant roles), moved out of Settings into People &amp; Access.
/// Queue #124: the people list is searched and paged.
/// </summary>
public class PeopleModel : PageModel
{
    public const int PageSize = 25;
    private readonly AppDbContext _db;
    private readonly IConfiguration _config;
    private readonly IMemoryCache _cache;
    private readonly GroupDirectory _groupDirectory;
    private readonly AuditService _audit;
    private readonly StaffGate _gate;

    public PeopleModel(AppDbContext db, IConfiguration config, IMemoryCache cache, GroupDirectory groupDirectory, AuditService audit, StaffGate gate)
    {
        _gate = gate;
        _db = db;
        _config = config;
        _cache = cache;
        _groupDirectory = groupDirectory;
        _audit = audit;
    }

    public sealed record PersonRow(AppUser User, string EffectiveRole, string Source, bool Locked);

    [BindProperty(SupportsGet = true)] public string? Q { get; set; }
    [BindProperty(SupportsGet = true, Name = "p")] public int PageNumber { get; set; } = 1;
    public List<PersonRow> People { get; private set; } = new();
    public int Total { get; private set; }
    public int Everyone { get; private set; }
    public List<DirectoryGroup> Groups { get; private set; } = new();
    public HashSet<string> ConfigAdmins { get; private set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Queue #157: people let in although the staff list does not have them, and who was refused since the site started.</summary>
    public List<StaffException> AlsoAllowed { get; private set; } = new();
    public List<(string Email, DateTime AtUtc)> Refused { get; private set; } = new();
    public bool StaffOnly => _gate.IsOn;
    public bool StaffOnlySwitchedOff => _gate.SwitchedOff;
    public Pager Paging => new(PageNumber, PageSize, Total, false, PageUrl);

    public string PageUrl(int page) => "/Admin/People?p=" + page + (string.IsNullOrEmpty(Q) ? "" : "&q=" + Uri.EscapeDataString(Q));

    public async Task OnGetAsync()
    {
        ConfigAdmins = new HashSet<string>(_config.ConfiguredAdmins(), StringComparer.OrdinalIgnoreCase);
        Groups = await _db.DirectoryGroups.AsNoTracking().OrderBy(g => g.Name).ToListAsync();
        AlsoAllowed = await _db.StaffExceptions.AsNoTracking().OrderBy(x => x.Email).ToListAsync();
        Refused = _gate.Refused;

        var query = _db.Users.AsNoTracking();
        Everyone = await query.CountAsync();
        Q = (Q ?? "").Trim();
        if (Q.Length > 200) Q = Q[..200];
        // Every word must appear in the name or the email (so "smith science" or a partial address both work).
        foreach (var word in Q.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(5))
        {
            var w = word.ToLower();
            query = query.Where(u => u.Name.ToLower().Contains(w) || u.Email.ToLower().Contains(w));
        }
        Total = await query.CountAsync();
        PageNumber = Pager.Clamp(PageNumber, Total, PageSize);
        var users = await query.OrderBy(u => u.Name).ThenBy(u => u.Email).Skip((PageNumber - 1) * PageSize).Take(PageSize).ToListAsync();

        var grants = Groups.Where(g => g.Role is Roles.Admin or Roles.Builder).ToDictionary(g => g.ObjectId, g => (g.Role, g.Name));
        People = users.Select(u =>
        {
            var resolved = RoleResolver.Resolve(u.Role, ConfigAdmins.Contains(u.Email), u.EntraRole,
                u.Groups.Split(';', StringSplitOptions.RemoveEmptyEntries), grants);
            // "Locked" means the role shown does not come from the drop-down, so changing the drop-down alone would not lower it.
            return new PersonRow(u, resolved.Role, resolved.Source, resolved.Source is not ("set by an admin" or "default"));
        }).ToList();
    }

    public async Task<IActionResult> OnPostRoleAsync(string? email, string? role, string? q, int? p)
    {
        if (Array.IndexOf(Roles.All, role) < 0) return BadRequest();
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Email == email);
        if (user is null) return NotFound();
        if (user.Email == User.Email() && role != Roles.Admin)
            return Flash("You cannot remove your own admin role. Ask another admin to do it.", false, q, p);
        if (user.Role != role)
            _audit.Record(User, "role.changed", $"{user.Name} ({user.Email})", $"Role set by hand changed from {user.Role} to {role}.");
        user.Role = role!;
        await _db.SaveChangesAsync();
        _cache.Remove(RoleClaimsTransformation.CacheKey(user.Email));
        return Flash($"{user.Name} is now {role}.", true, q, p);
    }

    /// <summary>Queue #157: lets someone in who is not on the staff list (a new hire, a long-term substitute).</summary>
    public async Task<IActionResult> OnPostAllowAsync(string? email, string? note, [FromServices] DomainPolicy domains)
    {
        email = (email ?? "").Trim().ToLowerInvariant();
        note = (note ?? "").Trim();
        if (note.Length > 300) note = note[..300];
        if (email.Length > 254 || !System.Text.RegularExpressions.Regex.IsMatch(email, @"^[^@\s;,]+@[^@\s;,]+\.[^@\s;,]+$")) return Flash("Enter the person's email address.", false);
        if (!domains.IsAllowed(email)) return Flash($"Only district addresses can be let in ({domains.Describe()}).", false);
        if (await _db.StaffExceptions.AnyAsync(x => x.Email == email)) return Flash($"{email} is already on the list.", false);
        _db.StaffExceptions.Add(new StaffException { Email = email, Note = note, CreatedBy = User.Email(), CreatedAt = DateTime.UtcNow });
        _audit.Record(User, "staff.allowed", email, "Let in although not on the staff list." + (note.Length > 0 ? " Note: " + note : ""));
        await _db.SaveChangesAsync();
        _gate.Forget(email);
        return Flash($"{email} can now sign in.", true);
    }

    public async Task<IActionResult> OnPostDisallowAsync(int id)
    {
        var row = await _db.StaffExceptions.FirstOrDefaultAsync(x => x.Id == id);
        if (row is null) return NotFound();
        _db.StaffExceptions.Remove(row);
        _audit.Record(User, "staff.allow-removed", row.Email, "From now on they get in only if the staff list has them.");
        await _db.SaveChangesAsync();
        _gate.Forget(row.Email);
        return Flash($"{row.Email} now gets in only if the staff list has them.", true);
    }

    public async Task<IActionResult> OnPostGroupAsync(int? id, string? name, string? objectId, string? role)
    {
        name = (name ?? "").Trim();
        objectId = (objectId ?? "").Trim().ToLowerInvariant();
        role = role is Roles.Admin or Roles.Builder ? role : "";
        if (name.Length == 0 || name.Length > 200) return Flash("Give the group a name (up to 200 characters).", false);
        if (!Guid.TryParse(objectId, out var parsed))
            return Flash("The Object ID must look like 1a2b3c4d-1111-2222-3333-1a2b3c4d5e6f. Copy it from the group's Overview page in Entra.", false);
        objectId = parsed.ToString("D");
        if (await _db.DirectoryGroups.AnyAsync(g => g.ObjectId == objectId && g.Id != (id ?? 0)))
            return Flash("That group is already registered.", false);

        DirectoryGroup group;
        if (id is int existing)
        {
            var found = await _db.DirectoryGroups.FirstOrDefaultAsync(g => g.Id == existing);
            if (found is null) return NotFound();
            group = found;
            // Queue #149: forms limited to the old ID would lock everyone out, as removing the group would.
            if (group.ObjectId != objectId && await FormsLimitedToAsync(group.ObjectId) is { Count: > 0 } limited)
                return Flash($"“{group.Name}” limits who can submit: {string.Join(", ", limited)}. Change those workflows before changing its Object ID.", false);
            if (group.Role != role || group.ObjectId != objectId)
                _audit.Record(User, "group.changed", name, $"Role granted changed from {Describe(group.Role)} to {Describe(role)} (group {objectId}).");
        }
        else
        {
            group = new DirectoryGroup();
            _db.DirectoryGroups.Add(group);
            _audit.Record(User, "group.registered", name, $"Grants {Describe(role)} (group {objectId}).");
        }
        group.Name = name;
        group.ObjectId = objectId;
        group.Role = role!;
        await _db.SaveChangesAsync();
        _groupDirectory.Invalidate();
        return Flash($"Saved {name}.", true);

        static string Describe(string? r) => string.IsNullOrEmpty(r) ? "no role" : r;
    }

    public async Task<IActionResult> OnPostRemoveGroupAsync(int id)
    {
        var group = await _db.DirectoryGroups.FirstOrDefaultAsync(g => g.Id == id);
        if (group is null) return NotFound();
        var users = await FormsLimitedToAsync(group.ObjectId);
        // Removing it silently would either open those forms to everyone or lock everyone out; make the admin decide.
        if (users.Count > 0)
            return Flash($"“{group.Name}” limits who can submit: {string.Join(", ", users)}. Change those workflows first.", false);
        _audit.Record(User, "group.removed", group.Name, $"Had granted {(group.Role.Length == 0 ? "no role" : group.Role)} (group {group.ObjectId}).");
        _db.DirectoryGroups.Remove(group);
        await _db.SaveChangesAsync();
        _groupDirectory.Invalidate();
        return Flash($"Removed {group.Name}.", true);
    }

    /// <summary>Names of the workflows whose "who can submit" list uses this group.</summary>
    private Task<List<string>> FormsLimitedToAsync(string objectId)
    {
        var needle = ";" + objectId + ";";
        return _db.Workflows.AsNoTracking().Where(w => w.AudienceGroups.Contains(needle)).Select(w => w.Name).ToListAsync();
    }

    /// <summary>Back to the same page of the same search, so changing a role on page 3 does not jump to page 1.</summary>
    private IActionResult Flash(string message, bool ok, string? q = null, int? p = null)
    {
        TempData["Flash"] = message;
        TempData["FlashKind"] = ok ? "ok" : "bad";
        q = (q ?? "").Trim();
        return RedirectToPage(new { q = q.Length > 0 ? q : null, p = p is > 1 ? p : null });
    }
}
