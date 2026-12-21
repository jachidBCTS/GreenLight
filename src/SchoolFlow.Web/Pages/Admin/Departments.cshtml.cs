using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using SchoolFlow.Core.Workflows;
using SchoolFlow.Web.Data;

namespace SchoolFlow.Web.Pages.Admin;

public class DepartmentsModel : PageModel
{
    /// <summary>After any change here, forms see the new list straight away (it is otherwise kept for 30 seconds).</summary>
    public override void OnPageHandlerExecuted(Microsoft.AspNetCore.Mvc.Filters.PageHandlerExecutedContext context) =>
        context.HttpContext.RequestServices.GetRequiredService<SchoolFlow.Web.Services.SchoolCalendar>().InvalidateLists();

    private readonly AppDbContext _db;
    private readonly SchoolFlow.Web.Services.AuditService _audit;
    private readonly SchoolFlow.Web.Services.IStaffDirectory _staff;

    private readonly IConfiguration _config;
    private readonly ILogger<DepartmentsModel> _log;

    public DepartmentsModel(AppDbContext db, SchoolFlow.Web.Services.AuditService audit, SchoolFlow.Web.Services.IStaffDirectory staff, IConfiguration config,
        ILogger<DepartmentsModel> log)
    {
        _log = log;
        _db = db;
        _audit = audit;
        _staff = staff;
        _config = config;
    }

    /// <summary>The district codes an admin can pick (queue #73): those in the settings file, and any already in use. Blank = both.</summary>
    public List<string> DistrictChoices { get; private set; } = new();

    public bool HasStaffList => _staff.IsConfigured;

    /// <summary>
    /// Adds every department on the district's staff list that is not here yet, switched off: an admin sets
    /// its final approver(s) and switches it on, so nobody can pick a department that has no approver.
    /// </summary>
    public async Task<IActionResult> OnPostFromStaffAsync(CancellationToken ct)
    {
        if (!_staff.IsConfigured) return Fail("The staff list is not connected (Staff:ConnectionString in the settings file).");
        IReadOnlyList<string> names;
        try { names = await _staff.DepartmentsAsync(ct); }
        catch (Exception ex) when (ex is Microsoft.Data.SqlClient.SqlException or InvalidOperationException)
        {
            return Fail("Could not read the staff list. " + SchoolFlow.Web.Services.ConnectionProblem.LogAndDescribe(_log, "Staff list", ex));
        }
        var existing = new HashSet<string>(await _db.Departments.Select(d => d.Name).ToListAsync(ct), StringComparer.OrdinalIgnoreCase);
        var added = names.Select(n => n.Trim()).Where(n => n.Length is > 0 and <= 200 && existing.Add(n)).ToList();
        foreach (var name in added) _db.Departments.Add(new Department { Name = name, IsActive = false });
        if (added.Count > 0)
        {
            _audit.Record(User, "department.created", "staff list", $"Added {added.Count} department(s) from the staff list, switched off: {string.Join(", ", added)}.");
            await _db.SaveChangesAsync(ct);
        }
        TempData["Flash"] = added.Count == 0
            ? "Every department on the staff list is already here."
            : $"Added {added.Count} department{(added.Count == 1 ? "" : "s")} from the staff list. They are switched off: open each one, add its final approver and tick Active.";
        return RedirectToPage();
    }

    /// <summary>
    /// Queue #117: adds every school (the staff list's Location) that is not here yet, switched off, with its district
    /// (the staff list's district turned into its code; a name found in both districts = Both).
    /// </summary>
    public async Task<IActionResult> OnPostSchoolsFromStaffAsync(CancellationToken ct)
    {
        if (!_staff.IsConfigured) return Fail("The staff list is not connected (Staff:ConnectionString in the settings file).");
        IReadOnlyList<(string District, string Location)> places;
        try { places = await _staff.PlacesAsync(ct); }
        catch (Exception ex) when (ex is Microsoft.Data.SqlClient.SqlException or InvalidOperationException)
        {
            return Fail("Could not read the staff list. " + SchoolFlow.Web.Services.ConnectionProblem.LogAndDescribe(_log, "Staff list", ex));
        }
        var aliases = SchoolFlow.Web.Services.SchoolCalendar.DistrictAliases(_config);
        string? Code(string? district)
        {
            var d = (district ?? "").Trim();
            if (d.Length == 0) return null;
            return aliases.TryGetValue(d, out var code) ? code : d.Length <= 40 ? d : null;
        }
        var schools = places
            .Select(p => (Name: (p.Location ?? "").Trim(), District: Code(p.District)))
            .Where(p => p.Name.Length is > 0 and <= 200)
            .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => (Name: g.First().Name, District: g.Select(p => p.District ?? "").Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1 ? g.First().District : null))
            .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
        var existing = new HashSet<string>(await _db.Departments.Select(d => d.Name).ToListAsync(ct), StringComparer.OrdinalIgnoreCase);
        var added = schools.Where(p => existing.Add(p.Name)).ToList();
        foreach (var school in added) _db.Departments.Add(new Department { Name = school.Name, District = school.District, IsActive = false });
        if (added.Count > 0)
        {
            _audit.Record(User, "department.created", "staff list", $"Added {added.Count} school(s) from the staff list, switched off: {string.Join(", ", added.Select(a => a.Name))}.");
            await _db.SaveChangesAsync(ct);
        }
        TempData["Flash"] = added.Count == 0
            ? "Every school on the staff list is already here."
            : $"Added {added.Count} school{(added.Count == 1 ? "" : "s")} from the staff list. They are switched off: open each one you need, add its final approver and tick Active. Delete the ones you don't need.";
        return RedirectToPage();
    }

    /// <summary>
    /// Queue #117: deletes entries no request refers to (one, the ticked ones, or every switched-off one).
    /// Ones with requests are skipped: they can only be switched off.
    /// </summary>
    public async Task<IActionResult> OnPostDeleteAsync(int[]? ids, bool allOff, CancellationToken ct)
    {
        var used = (await _db.Runs.Where(r => r.DepartmentId != null).Select(r => r.DepartmentId!.Value).Distinct().ToListAsync(ct)).ToHashSet();
        // Scan fix: a step can also name one department ("fixed"); deleting it would stop that workflow.
        foreach (var (_, named) in await SchoolFlow.Web.Services.WorkflowUsage.ScanAsync(_db, FixedDepartmentsIn, ct: ct)) used.UnionWith(named);
        var wanted = allOff
            ? await _db.Departments.Where(d => !d.IsActive).ToListAsync(ct)
            : await _db.Departments.Where(d => (ids ?? Array.Empty<int>()).Contains(d.Id)).ToListAsync(ct);
        var gone = wanted.Where(d => !used.Contains(d.Id)).ToList();
        var kept = wanted.Count - gone.Count;
        if (gone.Count == 0)
            return Fail(wanted.Count == 0 ? "Nothing was chosen to delete." : "Those are used by requests or chosen in a workflow step, so they can only be switched off.");
        _db.Departments.RemoveRange(gone);
        _audit.Record(User, "department.deleted", gone.Count == 1 ? gone[0].Name : "several",
            $"Deleted {gone.Count} department(s)/school(s): {string.Join(", ", gone.Select(d => d.Name))}.");
        await _db.SaveChangesAsync(ct);
        TempData["Flash"] = $"Deleted {(gone.Count == 1 ? gone[0].Name : $"{gone.Count} entries")}."
            + (kept > 0 ? $" {kept} used by requests or workflows {(kept == 1 ? "was" : "were")} kept (switch {(kept == 1 ? "it" : "them")} off instead)." : "");
        return RedirectToPage();
    }

    /// <summary>The departments a definition's approval-chain steps name directly ("A department I choose").</summary>
    public static IEnumerable<long> FixedDepartmentsIn(SchoolFlow.Core.WorkflowDefinition def) =>
        def.Flow.Nodes.Where(n => n.Type == SchoolFlow.Core.NodeTypes.ApprovalChain && n.Get("departmentSource") == "fixed")
            .Select(n => DefinitionValidator.TryParseId(n.Get("departmentId"), out var id) ? id : (long?)null).OfType<long>();

    public List<Department> Departments { get; private set; } = new();
    public Dictionary<int, int> RunCounts { get; private set; } = new();

    public async Task OnGetAsync()
    {
        Departments = await _db.Departments.AsNoTracking().OrderByDescending(d => d.IsActive).ThenBy(d => d.Name).ToListAsync();
        DistrictChoices = SchoolFlow.Web.Services.SchoolCalendar.DistrictAliases(_config).Values
            .Concat(Departments.Select(d => d.District ?? "")).Where(d => d.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(d => d).ToList();
        RunCounts = (await _db.Runs.Where(r => r.DepartmentId != null).GroupBy(r => r.DepartmentId!.Value)
            .Select(g => new { g.Key, Count = g.Count() }).ToListAsync()).ToDictionary(x => (int)x.Key, x => x.Count);
    }

    public async Task<IActionResult> OnPostSaveAsync(int? id, string? name, string? approvers, string? rule, bool active, string? district)
    {
        name = (name ?? "").Trim();
        if (name.Length == 0 || name.Length > 200) return Fail("Give the department or school a name (up to 200 characters).");
        district = (district ?? "").Trim();
        if (district.Length > 40) return Fail("The district is too long (40 characters at most).");

        var entries = (approvers ?? "").Split(new[] { ',', ';', ' ', '\n', '\r', '\t' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(e => e.Trim().ToLowerInvariant()).Distinct().ToList();
        var invalid = entries.Where(e => !System.Text.RegularExpressions.Regex.IsMatch(e, @"^[^@\s]+@[^@\s]+\.[^@\s]+$") || e.Length > 320).ToList();
        if (invalid.Count > 0) return Fail($"Not an email address: {string.Join(", ", invalid.Take(3))}");
        if (entries.Count > 10) return Fail("A department can have at most 10 final approvers.");

        if (await _db.Departments.AnyAsync(d => d.Name == name && d.Id != (id ?? 0)))
            return Fail($"There is already a department or school called “{name}”.");

        Department department;
        if (id is int existing)
        {
            var found = await _db.Departments.FirstOrDefaultAsync(d => d.Id == existing);
            if (found is null) return NotFound();
            department = found;
            if (department.IsActive != active)
                _audit.Record(User, "department.switched", name, active ? "Switched on." : "Switched off.");
            department.IsActive = active;
        }
        else
        {
            department = new Department { IsActive = true };
            _db.Departments.Add(department);
        }
        var newApprovers = entries.Count == 0 ? "" : ApprovalTask.Pack(entries);
        var newRule = ApprovalRules.Normalize(rule);
        // Final approvers decide requests and can see their department's requests, so changes are recorded.
        if (id is null)
            _audit.Record(User, "department.created", name, $"Final approvers: {(entries.Count == 0 ? "none" : string.Join(", ", entries))} ({newRule}); district: {(district.Length == 0 ? "both" : district)}.");
        else if (department.FinalApprovers != newApprovers || department.FinalRule != newRule)
            _audit.Record(User, "department.approvers", name,
                $"Final approvers changed from [{string.Join(", ", department.FinalApproverList)}] ({department.FinalRule}) to [{string.Join(", ", entries)}] ({newRule}).");
        var newDistrict = district.Length == 0 ? null : district;
        if (id is not null && (department.District ?? "") != district)
            _audit.Record(User, "department.district", name, $"District changed from {(string.IsNullOrEmpty(department.District) ? "both" : department.District)} to {(newDistrict ?? "both")}.");
        // #118: renaming or switching off a department changes where requests go, so it is recorded too.
        if (id is not null && department.Name != name)
            _audit.Record(User, "department.renamed", name, $"Renamed from “{department.Name}”.");
        department.District = newDistrict;
        department.Name = name;
        department.FinalApprovers = newApprovers;
        department.FinalRule = newRule;
        await _db.SaveChangesAsync();
        TempData["Flash"] = $"Saved {name}.";
        if (id is int saved) TempData["OpenDepartment"] = saved;
        return RedirectToPage();
    }

    private IActionResult Fail(string message)
    {
        TempData["Flash"] = message;
        TempData["FlashKind"] = "bad";
        return RedirectToPage();
    }
}
