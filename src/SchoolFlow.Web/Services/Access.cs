using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using SchoolFlow.Core;
using SchoolFlow.Web.Data;

namespace SchoolFlow.Web.Services;

/// <summary>Works out a person's role from every place one can come from. The highest wins.</summary>
public static class RoleResolver
{
    public sealed record Result(string Role, string Source);

    private static int Rank(string role) => role switch { Roles.Admin => 2, Roles.Builder => 1, _ => 0 };

    /// <param name="manualRole">The role set by hand on the Settings page.</param>
    /// <param name="isConfiguredAdmin">Listed under Auth:Admins in the server's settings.</param>
    /// <param name="entraRole">An app role assigned in Entra ("Admin" or "Builder"), if any.</param>
    /// <param name="userGroups">Entra group IDs the person belongs to.</param>
    /// <param name="groupRoles">Registered groups that grant a role: group ID → (role, group name).</param>
    public static Result Resolve(string? manualRole, bool isConfiguredAdmin, string? entraRole,
        IEnumerable<string> userGroups, IReadOnlyDictionary<string, (string Role, string Name)> groupRoles)
    {
        var best = new Result(Roles.Staff, "default");
        void Offer(string? role, string source)
        {
            if (role is Roles.Admin or Roles.Builder && Rank(role) > Rank(best.Role)) best = new Result(role, source);
        }
        Offer(manualRole, "set by an admin");
        foreach (var group in userGroups)
            if (groupRoles.TryGetValue(group.Trim().ToLowerInvariant(), out var granted)) Offer(granted.Role, $"Entra group “{granted.Name}”");
        Offer(entraRole, "Entra app role");
        if (isConfiguredAdmin) Offer(Roles.Admin, "server settings");
        return best;
    }
}

/// <summary>
/// The one place that answers "may this person do that?" for workflows and requests, so the pages,
/// the APIs and file downloads can never disagree.
///
///  - Submit a form: everyone, unless the form is limited to certain Entra groups.
///  - Edit a workflow / see all of its requests / retry or cancel them: its owners and admins.
///  - See one request: its requester, anyone asked to approve it, the workflow's owners, the final
///    approvers of the department it is filed under, and admins.
/// </summary>
public sealed class AccessService
{
    private readonly AppDbContext _db;
    private readonly IStudentRoster _roster;

    public AccessService(AppDbContext db, IStudentRoster? roster = null)
    {
        _db = db;
        _roster = roster ?? new NoStudentRoster();
    }

    /// <summary>Whether this person has been given access to student information (a flag an admin sets per person).</summary>
    public Task<bool> CanViewStudentsAsync(ClaimsPrincipal user, CancellationToken ct = default) => CanViewStudentsAsync(user.Email(), ct);

    /// <summary>Never while an admin is viewing the site as someone else (queue #29): student details stay "Restricted".</summary>
    public async Task<bool> CanViewStudentsAsync(string email, CancellationToken ct = default) =>
        email.Length > 0 && !ViewAsService.Active && await _db.Users.AsNoTracking().AnyAsync(u => u.Email == email && u.StudentAccess, ct);

    /// <summary>
    /// The roster entries a form's answers refer to, for the evaluator — or null when the form has no
    /// student field. Someone without access gets an empty directory, so their answer is refused.
    /// </summary>
    public async Task<SchoolFlow.Core.StudentDirectory?> StudentsForAsync(SchoolFlow.Core.FormDefinition form, IDictionary<string, object?> input, string email, CancellationToken ct = default,
        StudentScopeService? scope = null)
    {
        var fields = form.Fields.Where(f => f.Type == SchoolFlow.Core.FieldTypes.Student).ToList();
        if (fields.Count == 0) return null;
        var known = new Dictionary<string, SchoolFlow.Core.StudentInfo>(StringComparer.OrdinalIgnoreCase);
        if (!await CanViewStudentsAsync(email, ct)) return new SchoolFlow.Core.StudentDirectory(false, known);
        var lookup = input.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);
        var ids = fields.Select(f => SchoolFlow.Core.Forms.FormEvaluator.StudentIdOf(lookup.GetValueOrDefault(f.Key))).Where(id => id.Length > 0).Distinct().ToList();
        // Looked up live in the district's roster; nothing about students is stored here except what a request keeps.
        // Only students this person may see count as found (their location, district, or all districts).
        var filter = scope is null ? StudentFilter.Everyone : await scope.FilterForAsync(email, ct) ?? StudentFilter.Nobody;
        if (ids.Count > 0)
            foreach (var (id, student) in await _roster.FindAsync(ids, ct))
                if (filter.Allows(student)) known[id] = student;
        return new SchoolFlow.Core.StudentDirectory(true, known);
    }

    /// <summary>
    /// Admins, and the people an admin named as the workflow's owners. Owners can change the flow
    /// (steps, approvers, tasks, notifications) and publish it; the form itself is admin-only
    /// (see <see cref="CanEditForm"/>).
    /// </summary>
    public static bool CanManage(ClaimsPrincipal user, Workflow workflow) =>
        user.IsAdmin() || workflow.IsOwnedBy(user.Email());

    /// <summary>Creating forms and changing their questions, name, owners or audience: administrators only.</summary>
    public static bool CanEditForm(ClaimsPrincipal user) => user.IsAdmin();

    /// <summary>Whether this person looks after at least one workflow (for the Build menu).</summary>
    public async Task<bool> OwnsAnyWorkflowAsync(ClaimsPrincipal user, CancellationToken ct = default)
    {
        var email = user.Email();
        if (email.Length == 0) return false;
        var needle = ";" + email + ";";
        return await _db.Workflows.AsNoTracking().AnyAsync(w => w.Owners.Contains(needle), ct);
    }

    /// <summary>
    /// Queue #142: which earlier requests of a form someone may start a new one from, under its "start from a previous
    /// request" setting (null when that is off). The form's picker and the request page's link both use it.
    /// "own" (and anyone without an email) only ever copies their own requests; other people's only once completed
    /// (approved and done), never while in progress, sent back, rejected or failed.
    /// </summary>
    public static System.Linq.Expressions.Expression<Func<WorkflowRun, bool>>? CopyableRuns(string? mode, string email)
    {
        if (!CopyModes.IsOn(mode)) return null;
        var others = mode == CopyModes.Everyone && email.Length > 0;
        return r => r.SubmitterEmail != "" && r.Status != SchoolFlow.Core.Workflows.RunStatus.Cancelled && !r.IsTest
            && (r.SubmitterEmail == email || (others && r.Status == SchoolFlow.Core.Workflows.RunStatus.Completed));
    }

    public static bool CanSubmit(ClaimsPrincipal user, Workflow workflow)
    {
        if (workflow.AudienceGroups.Length == 0) return true;
        // Owners and admins can always open a form they look after, to test it.
        if (CanManage(user, workflow)) return true;
        var mine = user.Groups();
        return workflow.AudienceList.Any(mine.Contains);
    }

    /// <summary>
    /// Queue #148: the form this person is filling in, with the definition as the requester sees it (approvers' signature
    /// lines read-only, queue #49). Live: a published, switched-on form they may submit. Test (queue #28): a form workflow
    /// they manage, whether or not it is published or open; its draft is used. Anything else looks like a missing form.
    /// </summary>
    public async Task<(Workflow Workflow, WorkflowDefinition Definition)?> FormToFillAsync(ClaimsPrincipal user, int workflowId, bool test, CancellationToken ct = default)
    {
        var workflow = await _db.Workflows.AsNoTracking().FirstOrDefaultAsync(w => w.Id == workflowId, ct);
        if (workflow is null) return null;
        var def = SchoolFlow.Core.Workflows.ApproverSignatures.LockForRequester(Json.ParseDefinition((test ? workflow.DraftJson : workflow.PublishedJson) ?? "{}"));
        var allowed = test ? def.Trigger.Type == TriggerTypes.Form && CanManage(user, workflow)
            : workflow.IsLive && workflow.TriggerType == TriggerTypes.Form && CanSubmit(user, workflow);
        return allowed ? (workflow, def) : null;
    }

    /// <summary>IDs of departments where this person is a final approver.</summary>
    public async Task<List<long>> DepartmentsApprovedByAsync(ClaimsPrincipal user, CancellationToken ct = default)
    {
        var email = user.Email();
        if (email.Length == 0) return new List<long>();
        var needle = ";" + email + ";";
        return (await _db.Departments.AsNoTracking().Where(d => d.FinalApprovers.Contains(needle)).Select(d => d.Id).ToListAsync(ct))
            .Select(id => (long)id).ToList();
    }

    /// <summary>Queue #155: the wider request views of the Requests list and Reports, from one place.</summary>
    public sealed record RunScopes(List<int>? Managed, List<long> Departments)
    {
        public bool CanSeeManaged => Managed is null || Managed.Count > 0;
        public bool CanSeeDepartment => Departments.Count > 0;

        /// <summary>The requests of the workflows they manage ("managed"; all for an admin) or of the departments they
        /// give final approval for ("department"). Any other scope leaves the query as it is.</summary>
        public IQueryable<WorkflowRun> Filter(IQueryable<WorkflowRun> query, string? scope)
        {
            var (managed, departments) = (Managed, Departments);
            return scope switch
            {
                "managed" => managed is null ? query : query.Where(r => managed.Contains(r.WorkflowId)),
                "department" => query.Where(r => r.DepartmentId != null && departments.Contains(r.DepartmentId.Value)),
                _ => query,
            };
        }
    }

    public async Task<RunScopes> RunScopesAsync(ClaimsPrincipal user, CancellationToken ct = default) =>
        new(await ManagedWorkflowIdsAsync(user, ct), await DepartmentsApprovedByAsync(user, ct));

    /// <summary>IDs of workflows this person may manage; null means "all of them" (an admin).</summary>
    public async Task<List<int>?> ManagedWorkflowIdsAsync(ClaimsPrincipal user, CancellationToken ct = default)
    {
        if (user.IsAdmin()) return null;
        var email = user.Email();
        if (email.Length == 0) return new List<int>();
        var needle = ";" + email + ";";
        return await _db.Workflows.AsNoTracking().Where(w => w.Owners.Contains(needle)).Select(w => w.Id).ToListAsync(ct);
    }

    public async Task<bool> CanManageRunAsync(ClaimsPrincipal user, WorkflowRun run, CancellationToken ct = default)
    {
        // A test request (queue #28) belongs to the person testing only — not to other admins or co-owners.
        if (run.IsTest) return IsTester(user, run);
        if (user.IsAdmin()) return true;
        var workflow = await _db.Workflows.AsNoTracking().FirstOrDefaultAsync(w => w.Id == run.WorkflowId, ct);
        return workflow is not null && workflow.IsOwnedBy(user.Email());
    }

    private static bool IsTester(ClaimsPrincipal user, WorkflowRun run)
    {
        var email = user.Email();
        return email.Length > 0 && run.SubmitterEmail == email;
    }

    /// <summary>
    /// Asked on one of the request's steps. Standing in on a step still waiting counts only while the stand-in
    /// lasts (audit fix, Dec 7, 2026): an ended stand-in gives no access, even before the clean-up has run.
    /// </summary>
    private async Task<bool> AskedOnAsync(WorkflowRun run, string email, CancellationToken ct)
    {
        var needle = ";" + email + ";";
        var tasks = await _db.ApprovalTasks.AsNoTracking().Where(t => t.RunId == run.Id && (t.Assignees.Contains(needle) || t.Extra.Contains(needle))).ToListAsync(ct);
        if (tasks.Any(t => !StandIns.OnlyStandingIn(t, email) || t.Status != ApprovalStatus.Pending)) return true;
        if (tasks.Count == 0) return false;
        var activeFor = await StandIns.ActiveForAsync(_db, email, ct);
        return tasks.Any(t => t.StandsInFor(email) is { } original && activeFor.Contains(original.ToLowerInvariant()));
    }

    /// <summary>
    /// Audit fix (Dec 7, 2026): someone working on the request — its owners and admins, anyone asked on a step (directly,
    /// as a stand-in or after escalation) and the final approvers of its department. Not people it was only shared
    /// with, nor people only told a step is overdue: those can read the request but not private messages, and cannot write.
    /// </summary>
    public async Task<bool> IsReviewerAsync(ClaimsPrincipal user, WorkflowRun run, CancellationToken ct = default)
    {
        if (PdfExportPasses.RunOf(user) is not null) return false;
        if (await CanManageRunAsync(user, run, ct)) return true;
        var email = user.Email();
        if (email.Length == 0 || run.IsTest) return false;
        var needle = ";" + email + ";";
        if (await AskedOnAsync(run, email, ct)) return true;
        return run.DepartmentId is long departmentId
               && await _db.Departments.AsNoTracking().AnyAsync(d => d.Id == departmentId && d.FinalApprovers.Contains(needle), ct);
    }

    /// <summary>
    /// Queue #107 (owner, Dec 8, 2026): a request this person may pick on an "Earlier request" field — one they sent, are
    /// asked on (as for <see cref="CanViewRunAsync"/>), or were sent a link to. Not requests they can open only as a
    /// building viewer, department final approver or workflow owner: the list stays personal. A test request only for
    /// its tester.
    /// </summary>
    public async Task<bool> IsOnRunAsync(string email, WorkflowRun run, CancellationToken ct = default)
    {
        if (email.Length == 0) return false;
        if (string.Equals(run.SubmitterEmail, email, StringComparison.OrdinalIgnoreCase)) return true;
        if (run.IsTest) return false;
        if (run.SharedWith.Contains(";" + email + ";", StringComparison.OrdinalIgnoreCase)) return true;
        return await AskedOnAsync(run, email, ct);
    }

    public async Task<bool> CanViewRunAsync(ClaimsPrincipal user, WorkflowRun run, CancellationToken ct = default)
    {
        // The server's browser making this request's PDF (queue #51): this request only, read-only.
        if (PdfExportPasses.RunOf(user) is int exportRun) return exportRun == run.Id && (!run.IsTest || PdfExportPasses.MayOpenTest(user));
        if (run.IsTest) return IsTester(user, run);
        var email = user.Email();
        if (email.Length > 0 && run.SubmitterEmail == email) return true;
        // Queue #159: whoever submitted it for the requester may read it while it is open.
        if (email.Length > 0 && run.SubmittedByEmail == email && !SchoolFlow.Core.Workflows.RunStatus.IsFinished(run.Status)) return true;
        if (await CanManageRunAsync(user, run, ct)) return true;
        if (email.Length == 0) return false;
        var needle = ";" + email + ";";
        // Emailed a link to it (queue #50): read-only, like anyone else who can only view it.
        if (run.SharedWith.Contains(needle, StringComparison.OrdinalIgnoreCase)) return true;
        // Asked to approve it — directly, as a stand-in (while the stand-in lasts), or after escalation.
        if (await AskedOnAsync(run, email, ct)) return true;
        // Told that a step is overdue: the notice links to the request, so they can see what is late.
        if (await _db.ApprovalTasks.AsNoTracking().AnyAsync(t => t.RunId == run.Id && t.OverdueSentAt != null && t.DueNotify.Contains(needle), ct)) return true;
        if (run.DepartmentId is long departmentId
            && await _db.Departments.AsNoTracking().AnyAsync(d => d.Id == departmentId && d.FinalApprovers.Contains(needle), ct)) return true;
        // Queue #105: a viewer of the building it was sent from (read-only).
        return await Buildings.CanViewAsync(_db, run, email, ct);
    }
}

/// <summary>Writes the audit trail. Entries are added to the current database context and saved with the change they describe.</summary>
public sealed class AuditService
{
    private readonly AppDbContext _db;
    public AuditService(AppDbContext db) => _db = db;

    public void Record(ClaimsPrincipal actor, string action, string target, string detail = "") =>
        Record(actor.Email(), actor.DisplayName(), action, target, detail);

    public void Record(string actorEmail, string actorName, string action, string target, string detail = "")
    {
        static string Clip(string s, int max) => s.Length > max ? s[..max] : s;
        _db.AuditEntries.Add(new AuditEntry
        {
            At = DateTime.UtcNow,
            ActorEmail = Clip(actorEmail, 320),
            ActorName = Clip(actorName, 300),
            Action = Clip(action, 60),
            Target = Clip(target, 300),
            Detail = Clip(detail, 2000),
        });
    }
}

/// <summary>The registered Entra groups, cached briefly because every request needs them to work out roles.</summary>
public sealed class GroupDirectory
{
    private const string CacheKey = "directory-groups";
    private readonly AppDbContext _db;
    private readonly IMemoryCache _cache;

    public GroupDirectory(AppDbContext db, IMemoryCache cache)
    {
        _db = db;
        _cache = cache;
    }

    public async Task<List<DirectoryGroup>> AllAsync() =>
        (await _cache.GetOrCreateAsync(CacheKey, async entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(30);
            return await _db.DirectoryGroups.AsNoTracking().OrderBy(g => g.Name).ToListAsync();
        }))!;

    public async Task<Dictionary<string, (string Role, string Name)>> RoleGrantsAsync() =>
        (await AllAsync()).Where(g => g.Role is Roles.Admin or Roles.Builder).ToDictionary(g => g.ObjectId, g => (g.Role, g.Name));

    public void Invalidate() => _cache.Remove(CacheKey);
}

public enum ApprovalAction
{
    Approve,
    Reject,
    /// <summary>Send the request back to the requester for changes.</summary>
    Return,
}

/// <summary>
/// Audit fix (Dec 7, 2026): a stand-in (Away page) lets someone act for another person only between its first and
/// last day. Stand-ins copied onto waiting steps are dropped when they end (FollowUpWorker) and checked again
/// whenever someone acts, so an ended stand-in never decides, passes on or sees students.
/// </summary>
public static class StandIns
{
    /// <summary>Can act on the step only as someone's stand-in (not asked, not escalated to, did not decide it).</summary>
    public static bool OnlyStandingIn(ApprovalTask task, string email) =>
        task.StandsInFor(email) is not null && !task.IsAssignedTo(email) && !task.IsEscalatedTo(email)
        && !string.Equals(task.DecidedBy, email, StringComparison.OrdinalIgnoreCase);

    /// <summary>The people <paramref name="email"/> stands in for today.</summary>
    public static async Task<HashSet<string>> ActiveForAsync(AppDbContext db, string email, CancellationToken ct = default)
    {
        var today = DateTime.Now.Date;
        email = email.Trim().ToLowerInvariant();
        if (email.Length == 0) return new HashSet<string>();
        return (await db.Delegations.AsNoTracking().Where(d => d.ToEmail == email && d.StartsOn <= today && d.EndsOn >= today)
            .Select(d => d.FromEmail).ToListAsync(ct)).Select(e => e.ToLowerInvariant()).ToHashSet();
    }

    /// <summary>
    /// Waiting steps <paramref name="email"/> could act on only through a stand-in that is over: hidden from their
    /// lists and the request page even before the clean-up (FollowUpWorker) has taken them off.
    /// </summary>
    public static async Task<HashSet<int>> EndedOnlyAsync(AppDbContext db, IEnumerable<ApprovalTask> tasks, string email, CancellationToken ct = default)
    {
        var check = tasks.Where(t => t.Status == ApprovalStatus.Pending && OnlyStandingIn(t, email)).ToList();
        if (check.Count == 0) return new HashSet<int>();
        var active = await ActiveForAsync(db, email, ct);
        var me = email.Trim().ToLowerInvariant();
        return check.Where(t => !t.StandInPairs.Any(p => p.StandIn.ToLowerInvariant() == me && active.Contains(p.For.ToLowerInvariant())))
            .Select(t => t.Id).ToHashSet();
    }

    /// <summary>
    /// Queue #141: the waiting steps that need <paramref name="email"/>, by the request page's rules — not ones they (or the
    /// person they stand in for) already approved, nor ones open to them only through a stand-in that is over. Used by
    /// the home page, Approvals and the menu badge, oldest first.
    /// </summary>
    public static async Task<List<ApprovalTask>> WaitingOnAsync(AppDbContext db, string email, CancellationToken ct = default)
    {
        if (email.Length == 0) return new List<ApprovalTask>();
        var needle = ";" + email + ";";
        var tasks = (await db.ApprovalTasks.AsNoTracking()
            .Where(t => t.Status == ApprovalStatus.Pending && (t.Assignees.Contains(needle) || t.Extra.Contains(needle)) && !t.ApprovedBy.Contains(needle))
            .OrderBy(t => t.CreatedAt).ToListAsync(ct)).Where(t => !t.IsDoneFor(email)).ToList();
        return await WithoutEndedAsync(db, tasks, email, ct);
    }

    /// <summary>The tasks without those <see cref="EndedOnlyAsync"/> finds.</summary>
    public static async Task<List<ApprovalTask>> WithoutEndedAsync(AppDbContext db, List<ApprovalTask> tasks, string email, CancellationToken ct = default)
    {
        var ended = await EndedOnlyAsync(db, tasks, email, ct);
        return ended.Count == 0 ? tasks : tasks.Where(t => !ended.Contains(t.Id)).ToList();
    }

    /// <summary>Removes the step's stand-ins whose time is over (or whose stand-in was removed). True when any were.</summary>
    public static async Task<bool> PruneAsync(AppDbContext db, ApprovalTask task, CancellationToken ct = default)
    {
        var pairs = task.StandInPairs.ToList();
        if (pairs.Count == 0) return false;
        var today = DateTime.Now.Date;
        var people = pairs.Select(p => p.StandIn.ToLowerInvariant()).Distinct().ToList();
        var active = (await db.Delegations.AsNoTracking().Where(d => people.Contains(d.ToEmail) && d.StartsOn <= today && d.EndsOn >= today)
            .Select(d => new { d.FromEmail, d.ToEmail }).ToListAsync(ct))
            .Select(d => (d.ToEmail.ToLowerInvariant(), d.FromEmail.ToLowerInvariant())).ToHashSet();
        var kept = pairs.Where(p => active.Contains((p.StandIn.ToLowerInvariant(), p.For.ToLowerInvariant()))).ToList();
        if (kept.Count == pairs.Count) return false;
        task.StandIns = kept.Count == 0 ? "" : ";" + string.Join(";", kept.Select(p => $"{p.StandIn}={p.For}")) + ";";
        task.RebuildExtra();
        return true;
    }
}
