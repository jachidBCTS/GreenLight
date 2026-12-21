using Microsoft.EntityFrameworkCore;
using SchoolFlow.Core;
using SchoolFlow.Core.Workflows;
using SchoolFlow.Web.Data;

namespace SchoolFlow.Web.Services;

/// <summary>
/// Queue #154: "which workflows use this?" for the in-use locks and lists (approval chains, teams, rates, letterheads,
/// student access), read from each workflow's draft and published definition after parsing them, not by text search,
/// and from the version each request still in progress runs on.
/// </summary>
public static class WorkflowUsage
{
    /// <summary>Each workflow's name with what <paramref name="named"/> finds in its draft and published definitions
    /// and in the definitions of its requests that are not finished.
    /// A definition that cannot be read names nothing (it cannot run either).</summary>
    public static async Task<List<(string Name, HashSet<T> Used)>> ScanAsync<T>(AppDbContext db, Func<WorkflowDefinition, IEnumerable<T>> named,
        IEqualityComparer<T>? comparer = null, CancellationToken ct = default)
    {
        var rows = await db.Workflows.AsNoTracking().Select(w => new { w.Id, w.Name, w.DraftJson, w.PublishedJson }).ToListAsync(ct);
        var result = rows.ToDictionary(w => w.Id, w => (w.Name, Used: Named(w.DraftJson).Concat(Named(w.PublishedJson)).ToHashSet(comparer)));

        // Scan fix: requests still in progress run on the version they were sent with, which may use something the
        // workflow's current draft and live version no longer do (a chain, a team). Those count as "in use" too.
        var finished = new[] { RunStatus.Completed, RunStatus.Rejected, RunStatus.Cancelled };
        var open = await db.Runs.AsNoTracking().Where(r => r.DefinitionId != null && !finished.Contains(r.Status))
            .Select(r => new { r.WorkflowId, r.WorkflowName, DefinitionId = r.DefinitionId!.Value }).Distinct().ToListAsync(ct);
        if (open.Count > 0)
        {
            var ids = open.Select(r => r.DefinitionId).Distinct().ToList();
            var definitions = new Dictionary<int, List<T>>();
            foreach (var chunk in ids.Chunk(500))
                foreach (var d in await db.RunDefinitions.AsNoTracking().Where(d => chunk.Contains(d.Id)).Select(d => new { d.Id, d.Json }).ToListAsync(ct))
                    definitions[d.Id] = Named(d.Json).ToList();
            foreach (var r in open)
            {
                if (!definitions.TryGetValue(r.DefinitionId, out var used) || used.Count == 0) continue;
                if (!result.TryGetValue(r.WorkflowId, out var entry))
                    result[r.WorkflowId] = entry = (r.WorkflowName, new HashSet<T>(comparer));
                entry.Used.UnionWith(used);
            }
        }
        return result.Values.Select(v => (v.Name, v.Used)).ToList();

        IEnumerable<T> Named(string? json)
        {
            if (string.IsNullOrWhiteSpace(json)) return Enumerable.Empty<T>();
            try { return named(Json.ParseDefinition(json)).ToList(); }
            catch (Exception) { return Enumerable.Empty<T>(); }
        }
    }

    /// <summary>Names of the workflows whose draft, published definition or unfinished requests <paramref name="uses"/> it.</summary>
    public static async Task<List<string>> NamesAsync(AppDbContext db, Func<WorkflowDefinition, bool> uses, CancellationToken ct = default) =>
        (await ScanAsync(db, d => uses(d) ? new[] { true } : Array.Empty<bool>(), null, ct)).Where(w => w.Used.Count > 0).Select(w => w.Name).ToList();
}
