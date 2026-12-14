using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SchoolFlow.Core;
using SchoolFlow.Core.Expressions;
using SchoolFlow.Core.Workflows;
using SchoolFlow.Web.Data;
using SchoolFlow.Web.Services;

namespace SchoolFlow.Web.Controllers;

public sealed class SaveChainRequest
{
    public string? Name { get; set; }
    public string? Description { get; set; }
    /// <summary>True for a template everyone can use (builders and admins only); false for the caller's own.</summary>
    public bool Shared { get; set; }
    public JsonElement Steps { get; set; }
}

/// <summary>Departments (read-only here; admins edit them on the Departments page) and approval chain templates.</summary>
[ApiController]
[Authorize]
[AutoValidateAntiforgeryToken]
[Route("api")]
public sealed class ChainsController : ControllerBase
{
    private const int MaxPersonalChains = 50;
    private readonly AppDbContext _db;
    public ChainsController(AppDbContext db) => _db = db;

    [HttpGet("departments")]
    public async Task<IActionResult> Departments(CancellationToken ct)
    {
        var rows = await _db.Departments.AsNoTracking().Where(d => d.IsActive).OrderBy(d => d.Name).ToListAsync(ct);
        return Ok(new
        {
            items = rows.Select(d => new { id = d.Id, name = d.Name, finalApprovers = d.FinalApproverList, rule = d.FinalRule, district = d.District ?? "" }),
            // Blank district = both districts (queue #73); the names each district goes by, as for locations.
            districts = SchoolCalendar.DistrictAliases(HttpContext.RequestServices.GetService<IConfiguration>()),
        });
    }

    [HttpGet("locations")]
    public async Task<IActionResult> Locations(CancellationToken ct)
    {
        var rows = await _db.Locations.AsNoTracking().Where(l => l.IsActive).OrderBy(l => l.Name)
            .Select(l => new { id = l.Id, name = l.Name, district = l.District ?? "" }).ToListAsync(ct);
        // The names each district goes by, so a form's district question ("Bergen County Technical
        // Schools") can narrow the list to the locations marked BCTS.
        var aliases = SchoolCalendar.DistrictAliases(HttpContext.RequestServices.GetService<IConfiguration>());
        return Ok(new { items = rows, districts = aliases });
    }

    /// <summary>
    /// The workflows (draft or published) whose flow uses each shared template. Owner, Nov 30, 2026: a template
    /// a workflow uses can only be changed or deleted by an administrator, because it decides who approves.
    /// </summary>
    private async Task<Dictionary<int, List<string>>> UsedByAsync(IEnumerable<int> chainIds, CancellationToken ct)
    {
        var ids = chainIds.ToList();
        var result = ids.ToDictionary(id => id, _ => new List<string>());
        if (ids.Count == 0) return result;
        var workflows = await _db.Workflows.AsNoTracking().Select(w => new { w.Name, w.DraftJson, w.PublishedJson }).ToListAsync(ct);
        // Read from each definition's approval-chain steps, not by text search, so "012" or spacing cannot hide a use.
        var refs = workflows.Select(w => (w.Name, Ids: ChainCheck.IdsIn(w.DraftJson).Union(ChainCheck.IdsIn(w.PublishedJson)).ToHashSet())).ToList();
        foreach (var id in ids)
            result[id] = refs.Where(r => r.Ids.Contains(id)).Select(r => r.Name).ToList();
        return result;
    }

    private static object Shape(ApprovalChainTemplate c, bool canEdit, IReadOnlyList<string>? usedBy = null) => new
    {
        id = c.Id,
        name = c.Name,
        description = c.Description,
        shared = c.OwnerEmail.Length == 0,
        canEdit,
        usedBy = usedBy ?? Array.Empty<string>(),
        steps = ChainValue.ToSteps(Json.ToValues("{\"steps\":" + c.StepsJson + "}"))
            .Select(s => new { name = s.Name, approvers = s.Approvers, rule = s.Rule }),
    };

    [HttpGet("chains")]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        var email = User.Email();
        var rows = await _db.ApprovalChains.AsNoTracking()
            .Where(c => c.OwnerEmail == "" || (c.OwnerEmail == email && email != ""))
            .OrderBy(c => c.Name).ToListAsync(ct);
        var sharedRows = rows.Where(c => c.OwnerEmail.Length == 0).ToList();
        var used = await UsedByAsync(sharedRows.Select(c => c.Id), ct);
        return Ok(new
        {
            // Builders may change shared templates no workflow uses; one in use is admins only (owner, Nov 30, 2026).
            shared = sharedRows.Select(c => Shape(c, User.IsAdmin() || (User.IsBuilder() && used[c.Id].Count == 0), used[c.Id])),
            mine = rows.Where(c => c.OwnerEmail.Length > 0).Select(c => Shape(c, true)),
            canManageShared = User.IsBuilder(),
        });
    }

    /// <summary>Validates the request and copies it onto the template. Returns an error message, or null.</summary>
    private static string? Apply(ApprovalChainTemplate chain, SaveChainRequest request, IReadOnlyCollection<string> allowedDomains)
    {
        var name = (request.Name ?? "").Trim();
        if (name.Length == 0) return "Give the approval chain a name.";
        if (name.Length > 200) return "The name is too long (200 characters at most).";

        var raw = Values.NewDict();
        raw["name"] = name;
        raw["steps"] = request.Steps.ValueKind == JsonValueKind.Array ? Json.ToValue(request.Steps) : new List<object?>();
        var errors = new List<string>();
        var cleaned = ChainValue.Normalize(raw, null, errors, allowedDomains);
        if (cleaned is null) return "Add at least one step.";
        if (errors.Count > 0) return string.Join(" ", errors.Take(3));

        var description = (request.Description ?? "").Trim();
        chain.Name = name;
        chain.Description = description.Length > 500 ? description[..500] : description;
        chain.StepsJson = Json.Serialize(cleaned["steps"]!);
        chain.UpdatedAt = DateTime.UtcNow;
        return null;
    }

    [HttpPost("chains")]
    public async Task<IActionResult> Create([FromBody] SaveChainRequest request, CancellationToken ct)
    {
        var email = User.Email();
        if (email.Length == 0) return BadRequest(new { error = "Your account has no email address." });
        if (request.Shared && !User.IsBuilder()) return NotFound();
        if (!request.Shared && await _db.ApprovalChains.CountAsync(c => c.OwnerEmail == email, ct) >= MaxPersonalChains)
            return BadRequest(new { error = $"You can save up to {MaxPersonalChains} approval chains. Delete one you no longer use." });

        var chain = new ApprovalChainTemplate { OwnerEmail = request.Shared ? "" : email };
        var error = Apply(chain, request, HttpContext.RequestServices.GetRequiredService<DomainPolicy>().Domains);
        if (error is not null) return BadRequest(new { error });
        _db.ApprovalChains.Add(chain);
        if (request.Shared)
            HttpContext.RequestServices.GetRequiredService<AuditService>().Record(User, "chain.created", chain.Name, Truncate("Steps: " + chain.StepsJson));
        await _db.SaveChangesAsync(ct);
        return Ok(Shape(chain, true));
    }

    private async Task<ApprovalChainTemplate?> FindEditableAsync(int id, CancellationToken ct)
    {
        var chain = await _db.ApprovalChains.FirstOrDefaultAsync(c => c.Id == id, ct);
        if (chain is null) return null;
        var email = User.Email();
        var allowed = chain.OwnerEmail.Length == 0 ? User.IsBuilder() : (email.Length > 0 && chain.OwnerEmail == email);
        return allowed ? chain : null; // someone else's personal chain looks the same as a missing one
    }

    [HttpPut("chains/{id:int}")]
    public async Task<IActionResult> Update(int id, [FromBody] SaveChainRequest request, CancellationToken ct)
    {
        var chain = await FindEditableAsync(id, ct);
        if (chain is null) return NotFound();
        if (await InUseByOthersAsync(chain, ct) is string usedBy) return BadRequest(new { error = usedBy });
        var before = chain.StepsJson;
        var error = Apply(chain, request, HttpContext.RequestServices.GetRequiredService<DomainPolicy>().Domains);
        if (error is not null) return BadRequest(new { error });
        // A shared template routes live requests, so every change to one is on record (security review, Nov 30, 2026).
        if (chain.OwnerEmail.Length == 0 && before != chain.StepsJson)
            HttpContext.RequestServices.GetRequiredService<AuditService>().Record(User, "chain.updated", chain.Name,
                Truncate($"Steps were: {before} Now: {chain.StepsJson}"));
        await _db.SaveChangesAsync(ct);
        return Ok(Shape(chain, true));
    }

    /// <summary>
    /// Turns one of your own chains into a shared template (builders and admins; owner, Nov 23, 2026).
    /// The chain is moved, not copied, so it leaves "My chains". Requests already using it are unaffected.
    /// </summary>
    [HttpPost("chains/{id:int}/share")]
    public async Task<IActionResult> Share(int id, CancellationToken ct)
    {
        var email = User.Email();
        var chain = await _db.ApprovalChains.FirstOrDefaultAsync(c => c.Id == id && c.OwnerEmail == email && email != "", ct);
        if (chain is null) return NotFound();
        if (!User.IsBuilder()) return NotFound();
        if (await _db.ApprovalChains.AnyAsync(c => c.OwnerEmail == "" && c.Name == chain.Name, ct))
            return BadRequest(new { error = $"There is already a shared template called “{chain.Name}”. Rename this chain first." });
        chain.OwnerEmail = "";
        HttpContext.RequestServices.GetRequiredService<AuditService>().Record(User, "chain.shared", chain.Name, "Personal approval chain made a shared template.");
        await _db.SaveChangesAsync(ct);
        return Ok(Shape(chain, true));
    }

    [HttpDelete("chains/{id:int}")]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        var chain = await FindEditableAsync(id, ct);
        if (chain is null) return NotFound();
        if (await InUseByOthersAsync(chain, ct) is string usedBy) return BadRequest(new { error = usedBy });
        if (chain.OwnerEmail.Length == 0)
        {
            // A shared template may be wired into a workflow's flow; refuse rather than break it.
            var users = (await UsedByAsync(new[] { chain.Id }, ct))[chain.Id];
            if (users.Count > 0)
                return BadRequest(new { error = "This chain is used by: " + string.Join(", ", users) + ". Change those workflows first." });
            HttpContext.RequestServices.GetRequiredService<AuditService>().Record(User, "chain.deleted", chain.Name, Truncate("Steps were: " + chain.StepsJson));
        }
        _db.ApprovalChains.Remove(chain);
        await _db.SaveChangesAsync(ct);
        return Ok(new { ok = true });
    }

    /// <summary>For a non-admin: why a shared template a workflow uses cannot be changed by them; null when it can.</summary>
    private async Task<string?> InUseByOthersAsync(ApprovalChainTemplate chain, CancellationToken ct)
    {
        if (chain.OwnerEmail.Length > 0 || User.IsAdmin()) return null;
        var used = (await UsedByAsync(new[] { chain.Id }, ct))[chain.Id];
        return used.Count == 0 ? null
            : $"This template is used by {string.Join(", ", used)}. Only an administrator can change a template a workflow uses.";
    }

    private static string Truncate(string text) => text.Length > 1900 ? text[..1900] + "…" : text;
}
