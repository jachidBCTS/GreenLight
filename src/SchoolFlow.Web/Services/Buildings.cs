using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using SchoolFlow.Core;
using SchoolFlow.Web.Data;

namespace SchoolFlow.Web.Services;

/// <summary>
/// Queue #105 (owner, Dec 7, 2026): building viewers. A secretary or principal watches one or more buildings and may
/// open, read and print every request sent by staff whose staff-list location is one of them — read-only, like a
/// request shared with them: no deciding, no messages, no private messages, students only as their own student
/// access allows, no spreadsheet export. Forms switched to "Hide from building viewers" never show. Test requests never show.
/// </summary>
public static class Buildings
{
    public const int MaxLength = 1000;
    public const int MaxNameLength = 200;

    /// <summary>A building name as stored: ";" would break the packed list, so it becomes a space; trimmed.</summary>
    public static string Clean(string? name) => (name ?? "").Replace(";", " ").Trim();

    /// <summary>The building names packed as ";A;B;" (trimmed, no duplicates), or "" for none.</summary>
    public static string Pack(IEnumerable<string?> names)
    {
        var clean = names.Select(Clean).Where(n => n.Length is > 0 and <= MaxNameLength)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var packed = "";
        foreach (var name in clean)
        {
            var next = (packed.Length == 0 ? ";" : packed) + name + ";";
            if (next.Length > MaxLength) break;
            packed = next;
        }
        return packed;
    }

    public static List<string> Unpack(string? packed) =>
        (packed ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    /// <summary>Requests sent from any of these buildings (for a database query).</summary>
    public static Expression<Func<WorkflowRun, bool>> SentFromAny(IReadOnlyCollection<string> buildings)
    {
        var run = Expression.Parameter(typeof(WorkflowRun), "r");
        var column = Expression.Property(run, nameof(WorkflowRun.Buildings));
        var contains = typeof(string).GetMethod(nameof(string.Contains), new[] { typeof(string) })!;
        Expression body = Expression.Constant(false);
        foreach (var building in buildings.Distinct(StringComparer.OrdinalIgnoreCase))
            body = Expression.OrElse(body, Expression.Call(column, contains, Expression.Constant(";" + building + ";")));
        body = Expression.AndAlso(Expression.NotEqual(column, Expression.Constant(null, typeof(string))), body);
        return Expression.Lambda<Func<WorkflowRun, bool>>(body, run);
    }

    /// <summary>The buildings this person watches.</summary>
    public static async Task<List<string>> WatchedByAsync(AppDbContext db, string email, CancellationToken ct = default)
    {
        email = email.Trim().ToLowerInvariant();
        if (email.Length == 0) return new List<string>();
        return await db.BuildingViewers.AsNoTracking().Where(v => v.Email == email).OrderBy(v => v.Building).Select(v => v.Building).ToListAsync(ct);
    }

    /// <summary>Forms whose current published setting hides their requests from building viewers.</summary>
    public static async Task<HashSet<int>> HiddenWorkflowIdsAsync(AppDbContext db, CancellationToken ct = default) =>
        (await db.Workflows.AsNoTracking().Where(w => w.PublishedJson != null && w.PublishedJson.Contains("hideFromBuildingViewers"))
            .Select(w => new { w.Id, w.PublishedJson }).ToListAsync(ct))
        .Where(w => Json.ParseDefinition(w.PublishedJson!).Form.HideFromBuildingViewers == true).Select(w => w.Id).ToHashSet();

    /// <summary>
    /// Requests building viewers may see: the form still exists and is not hidden from them. Fails closed — requests of a
    /// deleted form never show, since whether it was hidden can no longer be checked (PR #27 review).
    /// </summary>
    public static async Task<IQueryable<WorkflowRun>> VisibleOnlyAsync(AppDbContext db, IQueryable<WorkflowRun> query, CancellationToken ct = default)
    {
        var hidden = await HiddenWorkflowIdsAsync(db, ct);
        query = query.Where(r => db.Workflows.Any(w => w.Id == r.WorkflowId));
        return hidden.Count > 0 ? query.Where(r => !hidden.Contains(r.WorkflowId)) : query;
    }

    /// <summary>Whether this person may open the request as a viewer of the building it was sent from.</summary>
    public static async Task<bool> CanViewAsync(AppDbContext db, WorkflowRun run, string email, CancellationToken ct = default)
    {
        if (run.IsTest || string.IsNullOrEmpty(run.Buildings) || email.Length == 0) return false;
        var mine = await WatchedByAsync(db, email, ct);
        var sentFrom = Unpack(run.Buildings);
        if (!mine.Any(b => sentFrom.Contains(b, StringComparer.OrdinalIgnoreCase))) return false;
        // Fail closed: a deleted form's requests never show (its "hide" setting is gone with it).
        var published = await db.Workflows.AsNoTracking().Where(w => w.Id == run.WorkflowId).Select(w => new { w.PublishedJson }).SingleOrDefaultAsync(ct);
        if (published is null) return false;
        return published.PublishedJson is null || !published.PublishedJson.Contains("hideFromBuildingViewers")
            || Json.ParseDefinition(published.PublishedJson).Form.HideFromBuildingViewers != true;
    }
}
