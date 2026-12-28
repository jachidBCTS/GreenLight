using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using SchoolFlow.Core.Workflows;
using SchoolFlow.Web.Data;

namespace SchoolFlow.Web.Services;

/// <summary>
/// Queue #88 (feature review, Dec 5, 2026): someone left or changed role. Finds everywhere a person is named
/// (waiting approvals and tasks, teams, departments, shared approval chains, workflows, stand-ins) and hands it
/// to someone else. Workflows are only listed: changing one is a new version, so the admin edits it in the builder.
/// Requests the person submitted and finished history stay as they are.
/// </summary>
public sealed class PersonReplace
{
    private static readonly Regex AnyEmail = new(@"(?<![\w.%+'-])[\w.%+'-]+@[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)*\.[A-Za-z]{2,}(?![\w-])", RegexOptions.Compiled);
    private readonly AppDbContext _db;
    private readonly RunService _runs;

    public PersonReplace(AppDbContext db, RunService runs)
    {
        _db = db;
        _runs = runs;
    }

    public sealed record Item(int Id, string Name, string? Link = null);

    public sealed class Usage
    {
        /// <summary>Waiting approvals/tasks that ask the person (handed over), with the request each is on.</summary>
        public List<Item> Waiting { get; } = new();
        /// <summary>Waiting steps the person can act on only as a stand-in or because it was escalated to them.</summary>
        public List<Item> StandInOrEscalated { get; } = new();
        public List<Item> Teams { get; } = new();
        public List<Item> Departments { get; } = new();
        public List<Item> Chains { get; } = new();
        public List<Item> Workflows { get; } = new();
        public List<Item> StandIns { get; } = new();
        /// <summary>Queue #156: requests they sent that are still open, and access that is theirs personally. Not part of <see cref="Total"/> (handled on their own).</summary>
        public List<Item> OwnRequests { get; } = new();
        public bool StudentAccess { get; set; }
        public string StudentScope { get; set; } = "";
        public List<string> BuildingsWatched { get; } = new();
        public bool AlsoAllowed { get; set; }
        public bool HasAccess => StudentAccess || BuildingsWatched.Count > 0 || AlsoAllowed;
        public int Total => Waiting.Count + StandInOrEscalated.Count + Teams.Count + Departments.Count + Chains.Count + Workflows.Count + StandIns.Count;
    }

    /// <summary>The address as a whole word in a piece of text (JSON, a packed list), any letter case.</summary>
    public static Regex Exact(string email) =>
        new($@"(?<![\w.%+'-]){Regex.Escape(email)}(?![\w-]|\.[A-Za-z0-9])", RegexOptions.IgnoreCase);

    /// <summary>Every email address written into teams, departments, shared chains and workflows (for the staff-list check).</summary>
    public async Task<Dictionary<string, List<string>>> NamedPeopleAsync(CancellationToken ct)
    {
        var found = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        void Add(string text, string where)
        {
            foreach (Match m in AnyEmail.Matches(text ?? ""))
            {
                var email = m.Value.ToLowerInvariant();
                if (!found.TryGetValue(email, out var list)) found[email] = list = new();
                if (!list.Contains(where)) list.Add(where);
            }
        }
        foreach (var t in await _db.Teams.AsNoTracking().ToListAsync(ct)) Add(t.Members, $"team “{t.Name}”");
        foreach (var d in await _db.Departments.AsNoTracking().Where(d => d.IsActive).ToListAsync(ct)) Add(d.FinalApprovers, $"department “{d.Name}”");
        foreach (var c in await _db.ApprovalChains.AsNoTracking().ToListAsync(ct)) Add(c.StepsJson, $"approval chain “{c.Name}”");
        foreach (var w in await _db.Workflows.AsNoTracking().Select(w => new { w.Name, w.DraftJson, w.PublishedJson }).ToListAsync(ct))
            Add(w.DraftJson + " " + w.PublishedJson, $"workflow “{w.Name}”");
        return found;
    }

    public async Task<Usage> FindAsync(string email, CancellationToken ct)
    {
        email = email.Trim().ToLowerInvariant();
        var usage = new Usage();
        var exact = Exact(email);
        var needle = ";" + email + ";";
        var tasks = await _db.ApprovalTasks.AsNoTracking()
            .Where(t => t.Status == ApprovalStatus.Pending && (t.Assignees.Contains(needle) || t.Extra.Contains(needle))).ToListAsync(ct);
        var runIds = tasks.Select(t => t.RunId).Distinct().ToList();
        var runs = await _db.Runs.AsNoTracking().Where(r => runIds.Contains(r.Id)).Select(r => new { r.Id, r.PublicId, r.WorkflowName, r.Title, r.IsTest }).ToDictionaryAsync(r => r.Id, ct);
        foreach (var t in tasks.Where(t => runs.ContainsKey(t.RunId) && !runs[t.RunId].IsTest).OrderBy(t => t.RunId))
        {
            var run = runs[t.RunId];
            var item = new Item(t.Id, $"{run.WorkflowName} #{run.Id}{(run.Title.Length > 0 ? " · " + run.Title : "")} — {t.Title}", WorkflowRun.UrlOf(run.PublicId));
            (t.IsAssignedTo(email) ? usage.Waiting : usage.StandInOrEscalated).Add(item);
        }
        foreach (var t in await _db.Teams.AsNoTracking().OrderBy(t => t.Name).ToListAsync(ct))
            if (t.MemberList.Any(m => m.Equals(email, StringComparison.OrdinalIgnoreCase))) usage.Teams.Add(new(t.Id, t.Name, "/Admin/Teams"));
        foreach (var d in await _db.Departments.AsNoTracking().OrderBy(d => d.Name).ToListAsync(ct))
            if (d.FinalApproverList.Any(m => m.Equals(email, StringComparison.OrdinalIgnoreCase))) usage.Departments.Add(new(d.Id, d.Name, "/Admin/Departments"));
        // Shared chains only: a personal chain is its owner's to change.
        foreach (var c in await _db.ApprovalChains.AsNoTracking().Where(c => c.OwnerEmail == "").OrderBy(c => c.Name).ToListAsync(ct))
            if (exact.IsMatch(c.StepsJson)) usage.Chains.Add(new(c.Id, c.Name, "/Chains"));
        foreach (var w in await _db.Workflows.AsNoTracking().OrderBy(w => w.Name).Select(w => new { w.Id, w.Name, w.DraftJson, w.PublishedJson }).ToListAsync(ct))
            if (exact.IsMatch(w.DraftJson) || exact.IsMatch(w.PublishedJson ?? "")) usage.Workflows.Add(new(w.Id, w.Name, $"/Builder/Edit/{w.Id}"));
        var today = DateTime.Now.Date;
        foreach (var d in await _db.Delegations.AsNoTracking().Where(d => (d.FromEmail == email || d.ToEmail == email) && d.EndsOn >= today).ToListAsync(ct))
            usage.StandIns.Add(new(d.Id, d.FromEmail == email ? $"{d.ToEmail} stands in for them until {d.EndsOn:MMM d}" : $"They stand in for {d.FromEmail} until {d.EndsOn:MMM d}"));
        foreach (var r in await _db.Runs.AsNoTracking().Where(r => r.SubmitterEmail == email && !r.IsTest && r.Status != RunStatus.Completed
                     && r.Status != RunStatus.Rejected && r.Status != RunStatus.Cancelled).OrderBy(r => r.Id).Select(WorkflowRun.ListColumns).ToListAsync(ct))
            usage.OwnRequests.Add(new(r.Id, $"{r.Label} · {Ui.Status(r).Item1}", r.Url));
        if (await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Email == email, ct) is { StudentAccess: true } user)
            (usage.StudentAccess, usage.StudentScope) = (true, StudentScopes.Describe(user.StudentScope));
        usage.BuildingsWatched.AddRange(await _db.BuildingViewers.AsNoTracking().Where(v => v.Email == email).OrderBy(v => v.Building).Select(v => v.Building).ToListAsync(ct));
        usage.AlsoAllowed = await _db.StaffExceptions.AsNoTracking().AnyAsync(x => x.Email == email, ct);
        return usage;
    }

    /// <summary>
    /// Queue #156: removes the access that is the person's own: students, buildings, and "also allowed" in sign-in.
    /// Audited. Returns what was removed, in words.
    /// </summary>
    public async Task<List<string>> RemoveAccessAsync(string email, string adminEmail, string adminName, CancellationToken ct)
    {
        email = email.Trim().ToLowerInvariant();
        var removed = new List<string>();
        if (await _db.Users.FirstOrDefaultAsync(u => u.Email == email, ct) is { StudentAccess: true } user)
        {
            user.StudentAccess = false;
            user.StudentScope = StudentScopes.Location;
            removed.Add("student access");
        }
        var buildings = await _db.BuildingViewers.Where(v => v.Email == email).ToListAsync(ct);
        if (buildings.Count > 0)
        {
            _db.BuildingViewers.RemoveRange(buildings);
            removed.Add($"building viewer ({string.Join(", ", buildings.Select(b => b.Building))})");
        }
        var allowed = await _db.StaffExceptions.Where(x => x.Email == email).ToListAsync(ct);
        if (allowed.Count > 0)
        {
            _db.StaffExceptions.RemoveRange(allowed);
            removed.Add("let in although not on the staff list");
        }
        if (removed.Count == 0) return removed;
        _db.AuditEntries.Add(new AuditEntry { At = DateTime.UtcNow, ActorEmail = adminEmail, ActorName = adminName, Action = "person.access-removed",
            Target = email, Detail = $"Removed: {string.Join("; ", removed)}." });
        await _db.SaveChangesAsync(ct);
        return removed;
    }

    /// <summary>
    /// Swaps <paramref name="from"/> for <paramref name="to"/> in a chain's steps, keeping each step's approvers
    /// distinct (if both were in one step, <paramref name="to"/> is listed once). Falls back to plain text replacement.
    /// </summary>
    public static string ReplaceInChain(string stepsJson, Regex exact, string from, string to)
    {
        try
        {
            if (JsonNode.Parse(stepsJson) is JsonArray steps)
            {
                foreach (var step in steps.OfType<JsonObject>())
                    if (step["approvers"] is JsonArray approvers)
                    {
                        var list = approvers.Select(a => a?.GetValueKind() == JsonValueKind.String ? a.GetValue<string>() : null).ToList();
                        if (list.Any(a => a is null)) continue;
                        var swapped = list.Select(a => a!.Trim().Equals(from, StringComparison.OrdinalIgnoreCase) ? to : a!)
                            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                        step["approvers"] = new JsonArray(swapped.Select(a => (JsonNode?)JsonValue.Create(a)).ToArray());
                    }
                stepsJson = steps.ToJsonString();
            }
        }
        catch (JsonException) { }
        return exact.Replace(stepsJson, to);
    }

    public sealed record Outcome(int Handed, int Skipped, int Teams, int Departments, int Chains, int StandIns, List<string> Problems);

    /// <summary>Hands everything over from <paramref name="from"/> to <paramref name="to"/>. The caller checks the admin and the addresses.</summary>
    public async Task<Outcome> ReplaceAsync(string from, string to, string adminEmail, string adminName, IReadOnlyList<string> domains, CancellationToken ct)
    {
        from = from.Trim().ToLowerInvariant();
        to = to.Trim().ToLowerInvariant();
        var usage = await FindAsync(from, ct);
        var problems = new List<string>();
        int handed = 0, skipped = 0;
        var note = $"Handed over from {from} (left or changed role).";
        foreach (var item in usage.Waiting)
        {
            var result = await _runs.ForwardAsync(item.Id, adminEmail, adminName, isAdmin: true, canManage: true, to, note, domains, ct, placeOf: from);
            if (result.Ok) handed++;
            else { skipped++; problems.Add($"{item.Name}: {result.Error}"); }
        }

        // Steps they could act on only as a stand-in or by escalation: they drop off; escalation goes to the new person
        // (never to someone on their own request; test requests are left alone).
        problems.AddRange(await _runs.HandOverSideRolesAsync(from, to, ct));

        var stamp = DateTime.UtcNow;
        var teamIds = usage.Teams.Select(i => i.Id).ToList();
        foreach (var team in await _db.Teams.Where(t => teamIds.Contains(t.Id)).ToListAsync(ct))
        {
            team.Members = ApprovalTask.Pack(team.MemberList.Select(m => m.Equals(from, StringComparison.OrdinalIgnoreCase) ? to : m).Distinct(StringComparer.OrdinalIgnoreCase));
            team.UpdatedAt = stamp;
            team.UpdatedBy = adminEmail;
        }
        var departmentIds = usage.Departments.Select(i => i.Id).ToList();
        foreach (var department in await _db.Departments.Where(d => departmentIds.Contains(d.Id)).ToListAsync(ct))
            department.FinalApprovers = ApprovalTask.Pack(department.FinalApproverList.Select(m => m.Equals(from, StringComparison.OrdinalIgnoreCase) ? to : m).Distinct(StringComparer.OrdinalIgnoreCase));
        var chainIds = usage.Chains.Select(i => i.Id).ToList();
        var exact = Exact(from);
        foreach (var chain in await _db.ApprovalChains.Where(c => chainIds.Contains(c.Id)).ToListAsync(ct))
        {
            chain.StepsJson = ReplaceInChain(chain.StepsJson, exact, from, to);
            chain.UpdatedAt = stamp;
        }
        var today = DateTime.Now.Date;
        var delegations = await _db.Delegations.Where(d => (d.FromEmail == from || d.ToEmail == from) && d.EndsOn >= today).ToListAsync(ct);
        _db.Delegations.RemoveRange(delegations);

        _db.AuditEntries.Add(new AuditEntry
        {
            At = stamp, ActorEmail = adminEmail, ActorName = adminName, Action = "person.replaced", Target = from,
            Detail = $"Handed to {to}: {handed} waiting step(s){(skipped > 0 ? $" ({skipped} could not be)" : "")}, {usage.Teams.Count} team(s), " +
                     $"{usage.Departments.Count} department(s), {usage.Chains.Count} approval chain(s); {delegations.Count} stand-in(s) removed." +
                     (usage.Workflows.Count > 0 ? $" Workflows still naming them (change in the builder): {string.Join(", ", usage.Workflows.Select(w => w.Name))}." : ""),
        });
        await _db.SaveChangesAsync(ct);
        return new Outcome(handed, skipped, usage.Teams.Count, usage.Departments.Count, usage.Chains.Count, delegations.Count, problems);
    }
}
