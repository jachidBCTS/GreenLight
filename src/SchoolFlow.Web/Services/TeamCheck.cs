using Microsoft.EntityFrameworkCore;
using SchoolFlow.Core;
using SchoolFlow.Core.Workflows;
using SchoolFlow.Web.Data;

namespace SchoolFlow.Web.Services;

/// <summary>
/// Checks the [Team name] references in a workflow's steps against Admin → Teams. A team that does not
/// exist, or has nobody in it, would stop every request that reaches that step, so publishing is refused.
/// </summary>
public static class TeamCheck
{
    public static async Task<List<Issue>> IssuesAsync(AppDbContext db, WorkflowDefinition def, CancellationToken ct = default)
    {
        var used = def.Flow.Nodes.SelectMany(n => WorkflowEngine.TeamsNamedBy(n).Select(team => (Node: (NodeDef?)n, Team: team, Form: "")))
            // The form's "When a request is finished, also email" can name teams too.
            .Concat(WorkflowEngine.TeamsNamedIn(def.Form.NotifyWhenDone).Select(team => (Node: (NodeDef?)null, Team: team, Form: "When a request is finished, also email")))
            .Concat(WorkflowEngine.TeamsNamedIn(def.Form.SubmitForOthers).Select(team => (Node: (NodeDef?)null, Team: team, Form: "Who may submit for someone else"))).ToList();
        if (used.Count == 0) return new List<Issue>();
        var teams = (await db.Teams.AsNoTracking().ToListAsync(ct)).ToDictionary(t => t.Name, StringComparer.OrdinalIgnoreCase);
        var issues = new List<Issue>();
        foreach (var (node, name, setting) in used.DistinctBy(u => (u.Node?.Id, u.Form, u.Team.ToLowerInvariant())))
        {
            var step = node is null ? setting : string.IsNullOrWhiteSpace(node.Label) ? node.Type : node.Label;
            var (area, id) = node is null ? ("form", (string?)null) : ("flow", node.Id);
            if (!teams.TryGetValue(name, out var team))
                issues.Add(new Issue("error", area, id, $"“{step}”: there is no team called “{name}”. Add it under Admin → Teams, or correct the name."));
            else if (!team.MemberList.Any())
                issues.Add(new Issue("error", area, id, $"“{step}”: the team “{team.Name}” has nobody in it yet. Add people under Admin → Teams before publishing."));
        }
        return issues;
    }
}

/// <summary>
/// Audit fix (Dec 7, 2026): the approval chain templates a workflow's flow names. Saving or publishing a workflow
/// that names a chain that is not a shared template (someone's own chain, or one that was deleted) is an error.
/// </summary>
public static class ChainCheck
{
    /// <summary>The chain numbers the flow's approval-chain steps use (read loosely, so "012" counts as #12 for the in-use lock).</summary>
    /// <param name="anySource">For the in-use lock: count a chain number on any approval-chain step, whatever it is set to use now.</param>
    public static IEnumerable<(NodeDef Node, string Raw, long? Id)> Referenced(WorkflowDefinition def, bool anySource = false) =>
        def.Flow.Nodes.Where(n => n.Type == NodeTypes.ApprovalChain && (anySource || n.Get("chainSource") == "template"))
            .Select(n => (n, n.Get("chainId"), long.TryParse(n.Get("chainId").Trim(), out var id) ? id : (long?)null));

    /// <summary>The chain numbers a stored definition (draft or published JSON) uses; empty when it cannot be read.</summary>
    public static IEnumerable<long> IdsIn(WorkflowDefinition def) => Referenced(def, anySource: true).Select(r => r.Id).OfType<long>();

    public static async Task<List<Issue>> IssuesAsync(AppDbContext db, WorkflowDefinition def, CancellationToken ct = default)
    {
        var used = Referenced(def).Where(r => DefinitionValidator.TryParseId(r.Raw, out _)).ToList();
        if (used.Count == 0) return new List<Issue>();
        var ids = used.Select(r => r.Id!.Value).Where(id => id <= int.MaxValue).Select(id => (int)id).Distinct().ToList();
        var shared = (await db.ApprovalChains.AsNoTracking().Where(c => ids.Contains(c.Id) && c.OwnerEmail == "").Select(c => c.Id).ToListAsync(ct)).ToHashSet();
        return used.Where(r => r.Id!.Value > int.MaxValue || !shared.Contains((int)r.Id.Value))
            .Select(r => new Issue("error", "flow", r.Node.Id,
                $"“{(string.IsNullOrWhiteSpace(r.Node.Label) ? r.Node.Type : r.Node.Label)}”: the approval chain template it uses is not a shared template (it was deleted, or it is someone's own chain). Choose a shared template."))
            .ToList();
    }
}

/// <summary>
/// Queue #107: an "Earlier request" field names its workflows by name (so import files work on any site). A name with no
/// published form workflow on this site (renamed, not imported yet, or a ticket workflow) is an error.
/// </summary>
public static class LinkCheck
{
    public static async Task<List<Issue>> IssuesAsync(AppDbContext db, WorkflowDefinition def, CancellationToken ct = default)
    {
        var fields = def.Form.Fields.Where(f => f.Type == FieldTypes.Request && f.Link is not null && f.Link.Names().Count > 0).ToList();
        if (fields.Count == 0) return new List<Issue>();
        var names = (await db.Workflows.AsNoTracking().Where(w => w.PublishedJson != null && w.TriggerType == TriggerTypes.Form).Select(w => w.Name).ToListAsync(ct))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var issues = new List<Issue>();
        foreach (var f in fields)
            foreach (var name in f.Link!.Names().Where(n => !names.Contains(n)))
                issues.Add(new Issue("error", "form", f.Key, $"“{(string.IsNullOrWhiteSpace(f.Label) ? f.Key : f.Label)}”: there is no published form called “{name}”. Publish it first, or correct the name."));
        return issues;
    }
}
