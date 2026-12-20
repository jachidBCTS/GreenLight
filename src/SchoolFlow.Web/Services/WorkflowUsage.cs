using Microsoft.EntityFrameworkCore;
using SchoolFlow.Core;
using SchoolFlow.Web.Data;

namespace SchoolFlow.Web.Services;

/// <summary>
/// Queue #154: "which workflows use this?" for the in-use locks and lists (approval chains, teams, rates, letterheads,
/// student access), read from each workflow's draft and published definition after parsing them, not by text search.
/// </summary>
public static class WorkflowUsage
{
    /// <summary>Each workflow's name with what <paramref name="named"/> finds in its draft and published definitions.
    /// A definition that cannot be read names nothing (it cannot run either).</summary>
    public static async Task<List<(string Name, HashSet<T> Used)>> ScanAsync<T>(AppDbContext db, Func<WorkflowDefinition, IEnumerable<T>> named,
        IEqualityComparer<T>? comparer = null, CancellationToken ct = default)
    {
        var rows = await db.Workflows.AsNoTracking().Select(w => new { w.Name, w.DraftJson, w.PublishedJson }).ToListAsync(ct);
        return rows.Select(w => (w.Name, Named(w.DraftJson).Concat(Named(w.PublishedJson)).ToHashSet(comparer))).ToList();

        IEnumerable<T> Named(string? json)
        {
            if (string.IsNullOrWhiteSpace(json)) return Enumerable.Empty<T>();
            try { return named(Json.ParseDefinition(json)).ToList(); }
            catch (Exception) { return Enumerable.Empty<T>(); }
        }
    }

    /// <summary>Names of the workflows whose draft or published definition <paramref name="uses"/> it.</summary>
    public static async Task<List<string>> NamesAsync(AppDbContext db, Func<WorkflowDefinition, bool> uses, CancellationToken ct = default) =>
        (await ScanAsync(db, d => uses(d) ? new[] { true } : Array.Empty<bool>(), null, ct)).Where(w => w.Used.Count > 0).Select(w => w.Name).ToList();
}
