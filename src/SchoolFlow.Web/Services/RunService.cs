using Microsoft.EntityFrameworkCore;
using SchoolFlow.Core;
using SchoolFlow.Core.Expressions;
using SchoolFlow.Core.Forms;
using SchoolFlow.Core.Freshservice;
using SchoolFlow.Core.Workflows;
using SchoolFlow.Web.Data;

namespace SchoolFlow.Web.Services;

public sealed record ActionResult(bool Ok, string? Error = null, int? RunId = null)
{
    public static ActionResult Fail(string error) => new(false, error);
}

/// <summary>Starts, resumes and persists workflow runs. All state changes to runs go through here.</summary>
public sealed partial class RunService
{
    private readonly AppDbContext _db;
    private readonly IFreshserviceClient _freshservice;
    private readonly SchoolCalendar _calendar;
    private WorkflowEngine? _engine;
    private readonly NotificationService _notifications;
    private readonly ILogger<RunService> _log;

    private readonly AttachmentService _attachments;

    public RunService(AppDbContext db, IFreshserviceClient freshservice, NotificationService notifications, AttachmentService attachments,
        SchoolCalendar calendar, ILogger<RunService> log, DomainPolicy? domains = null, PerDiemService? perDiem = null,
        IStudentRoster? roster = null, StudentScopeService? scope = null, DefinitionStore? definitions = null, StaffLookup? staff = null)
    {
        _staff = staff;
        _defs = definitions ?? new DefinitionStore();
        _scope = scope;
        _roster = roster;
        _perDiem = perDiem;
        _domains = domains?.Domains;
        _calendar = calendar;
        _db = db;
        _freshservice = freshservice;
        _notifications = notifications;
        _attachments = attachments;
        _log = log;
    }

    private readonly PerDiemService? _perDiem;
    private readonly StaffLookup? _staff;
    private readonly IStudentRoster? _roster;

    /// <summary>The staff list entries a form's staff fields name (null when there is no staff lookup, as in some tests).</summary>
    private async Task<StaffDirectory?> StaffForAsync(IEnumerable<FieldDef> fields, IDictionary<string, object?> input, CancellationToken ct, params string?[] also) =>
        _staff is null ? null : await _staff.ForAsync(fields, input, ct, also);
    private readonly StudentScopeService? _scope;
    private readonly DefinitionStore _defs;

    /// <summary>Queue #107: which earlier requests "Earlier request" fields may take.</summary>
    private RequestLinkService Links => _links ??= new RequestLinkService(_db, _defs, new AccessService(_db, _roster));
    private RequestLinkService? _links;

    /// <summary>District email domains approvers chosen on a form must use; null or empty for any.</summary>
    private readonly IReadOnlyList<string>? _domains;

    /// <summary>
    /// The engine, built once per request with the school calendar as it is now. Test requests (queue #28)
    /// get their own engine whose Freshservice is the simulator, so a test never touches the help desk.
    /// </summary>
    private async Task<WorkflowEngine> EngineAsync(WorkflowRun run, CancellationToken ct) => run.IsTest
        ? _testEngine ??= await BuildEngineAsync(new SimulatedFreshserviceClient(), ct)
        : _engine ??= await BuildEngineAsync(_freshservice, ct);

    private WorkflowEngine? _testEngine;

    private async Task<WorkflowEngine> BuildEngineAsync(IFreshserviceClient freshservice, CancellationToken ct)
    {
        var site = await SiteSettings.LoadAsync(_db, ct);
        return new(freshservice, directory: new ApprovalDirectory(_db), files: _attachments,
            closedDays: await _calendar.ClosedDaysAsync(ct))
        {
            Teams = await TeamsAsync(ct), AllowedDomains = _domains,
            RemindDaysWhenBlank = site.RemindDays, EscalateDaysWhenBlank = site.EscalateDays,
        };
    }

    /// <summary>
    /// The form's "When a request is finished, also email" list (queue #50): a link to the request, which they
    /// may then open. A team that cannot be found is noted on the timeline; it never stops the request.
    /// </summary>
    private async Task NotifyWhenDoneAsync(WorkflowRun run, string link, CancellationToken ct)
    {
        var list = Json.ParseDefinition(run.DefinitionJson).Form.NotifyWhenDone;
        if (string.IsNullOrWhiteSpace(list)) return;
        List<string> people;
        try { people = (await EngineAsync(run, ct)).ResolvePeople(list, "When finished, also email"); }
        catch (ExpressionException ex)
        {
            _db.RunEvents.Add(new RunEventRow { RunId = run.Id, At = DateTime.UtcNow.AddTicks(1000), Kind = "warning", Message = ex.Message + " Nobody else was emailed." });
            return;
        }
        people = people.Where(p => !string.Equals(p, run.SubmitterEmail, StringComparison.OrdinalIgnoreCase)).Take(50).ToList();
        if (people.Count == 0) return;
        if (!run.IsTest) run.ShareWith(people);
        _db.RunEvents.Add(new RunEventRow { RunId = run.Id, At = DateTime.UtcNow.AddTicks(1000), Kind = "info", Message = $"Emailed a link to {string.Join(", ", people)} (form setting “When a request is finished”)." });
        await NotifyAsync(run, people, $"Complete: {run.Label}", $"{run.Label} is complete. Open it to see the details, print it or save it as a PDF.", link, ct,
            card: Card(run, "Complete", EmailTones.Green, $"{run.Label} is complete",
                "Every step of this request is done. Open it to see the details, or use **Print** to print it or save it as a PDF.", "View request",
                $"You got this because the form “{run.WorkflowName}” is set to tell you when its requests are finished."));
    }

    /// <summary>
    /// Every notification about a request goes through here. On a test request (queue #28) it goes to the
    /// tester alone, marked [Test], and says who it would really have gone to.
    /// </summary>
    private Task NotifyAsync(WorkflowRun run, IEnumerable<string> emails, string title, string body, string link, CancellationToken ct, bool urgent = false,
        EmailCard? card = null)
    {
        if (!run.IsTest) return _notifications.NotifyAsync(emails, title, body, link, ct, urgent, card);
        var others = emails.Select(e => e.Trim().ToLowerInvariant()).Where(e => e.Contains('@') && e != run.SubmitterEmail.ToLowerInvariant()).Distinct().ToList();
        var note = others.Count == 0 ? "" : $"\n\n(Test request: this would have gone to {string.Join(", ", others)}.)";
        if (card is not null)
            card = card with
            {
                Tag = "Test · " + card.Tag,
                Rows = card.Rows.Append(new EmailRow("Test request", others.Count == 0 ? "Sent to you only" : "Would have gone to " + string.Join(", ", others))).ToList(),
                Why = "You got this because you sent a test request: every email it makes comes to you instead.",
            };
        return _notifications.NotifyAsync(new[] { run.SubmitterEmail }, "[Test] " + title, body + note, link, ct, urgent, card);
    }

    /// <summary>
    /// The usual email for a request (queue #35): tag, headline, the request's details (which request, who sent
    /// it, when) and any extra rows and notes.
    /// </summary>
    public static EmailCard Card(WorkflowRun run, string tag, string tone, string headline, string intro, string button, string why,
        IEnumerable<EmailRow>? rows = null, IEnumerable<EmailNote>? notes = null)
    {
        var from = string.IsNullOrWhiteSpace(run.SubmitterName) ? run.SubmitterEmail : run.SubmitterName;
        if (run.DepartmentName.Length > 0) from += " · " + run.DepartmentName;
        var all = new List<EmailRow> { new("Request", run.Label), new("From", from) };
        if (run.CreatedAt != default) all.Add(new("Sent", Ui.Local(run.CreatedAt).ToString("ddd, MMM d 'at' h:mm tt")));
        if (rows is not null) all.AddRange(rows);
        var preview = System.Text.RegularExpressions.Regex.Replace(intro, @"\*\*", "");
        return new EmailCard
        {
            Tag = tag, Tone = tone, Headline = headline, Intro = intro, Button = button, Why = why, Rows = all,
            Notes = notes?.Where(n => !string.IsNullOrWhiteSpace(n.Text)).ToList() ?? new(),
            Preview = preview.Length > 140 ? preview[..140] + "…" : preview,
        };
    }

    public static string StepText(string title, string position) =>
        title + (position.Length > 0 ? $" ({position.ToLowerInvariant()})" : "");

    private const string Raced = "Someone else acted on this request at the same moment. Refresh to see the latest.";

    private const string WhySubmitter = "You got this because you sent this request.";

    /// <summary>Every team by name, for steps that name a team as [Team name].</summary>
    private async Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> TeamsAsync(CancellationToken ct) =>
        (await _db.Teams.AsNoTracking().ToListAsync(ct))
        .ToDictionary(t => t.Name, t => (IReadOnlyList<string>)t.MemberList.ToList(), StringComparer.OrdinalIgnoreCase);

    public static Dictionary<string, object?> SubmitterRecord(string email, string name)
    {
        var record = Values.NewDict();
        record["email"] = email;
        record["name"] = name;
        return record;
    }

    /// <summary>
    /// Queue #148: checks a form's answers with everything the check looks up, the one copy of this set-up (sending,
    /// resubmitting, correcting, and the live check while filling in). <paramref name="email"/> is who is filling it in.
    /// <paramref name="linkTest"/> null: student and "Earlier request" answers are taken as given, not checked against
    /// <paramref name="email"/>'s own access (the builder's preview; an approver correcting the requester's answers).
    /// </summary>
    public async Task<FormResult> EvaluateFormAsync(FormDefinition form, IDictionary<string, object?> input, string email,
        string submitterEmail, string submitterName, IReadOnlyDictionary<string, AttachmentInfo>? attachments, bool? linkTest, CancellationToken ct,
        IDictionary<string, object?>? locked = null, int? exceptRunId = null, bool applyDefaults = false)
    {
        var ambient = Values.NewDict();
        ambient["submitter"] = SubmitterRecord(submitterEmail, submitterName);
        ambient["rates"] = await _calendar.RatesAsync(ct);
        return FormEvaluator.Evaluate(form, input, ambient, applyDefaults: applyDefaults,
            departments: await _calendar.ActiveDepartmentsAsync(ct), locations: await _calendar.ActiveLocationsAsync(ct),
            attachments: attachments, closedDays: await _calendar.ClosedDaysAsync(ct),
            students: linkTest is null ? null : await new AccessService(_db, _roster).StudentsForAsync(form, input, email, ct, _scope),
            allowedDomains: _domains,
            perDiem: _perDiem is null ? null : await _perDiem.DirectoryForAsync(form, input, ct),
            staff: await StaffForAsync(form.Fields, input, ct, email, submitterEmail), places: await _calendar.PlacesAsync(ct), locked: locked,
            // Queue #107: a request being edited keeps the earlier request it had picked (its locked answers).
            links: linkTest is bool test ? await Links.DirectoryAsync(form, input, email, test, ct, kept: locked, exceptRunId: exceptRunId) : null);
    }

    // ---- starting --------------------------------------------------------------------

    /// <summary>Validates the submitted form against the published definition and, if valid, starts a run.</summary>
    /// <param name="test">A test request (queue #28): runs the workflow's draft; see <see cref="WorkflowRun.IsTest"/>.</param>
    public async Task<(FormResult Form, int? RunId)> SubmitFormAsync(Workflow workflow, Dictionary<string, object?> input,
        string email, string name, CancellationToken ct, bool test = false, Requester? forPerson = null)
    {
        // Queue #159: the requester is the person it is submitted for; files, signatures and student access are the sender's.
        var requester = forPerson ?? new Requester(email, name);
        // The approvers' signature lines are read-only for the requester (queue #49).
        var def = ApproverSignatures.LockForRequester(Json.ParseDefinition((test ? workflow.DraftJson : workflow.PublishedJson) ?? "{}"));
        var form = await EvaluateFormAsync(def.Form, input, email, requester.Email, requester.Name, await _attachments.PendingForAsync(email, workflow.Id, ct), test, ct);
        DistrictAddresses.Check(def, form, _domains);
        if (!form.IsValid) return (form, null);

        var context = Values.NewDict();
        foreach (var kv in form.Values) context[kv.Key] = kv.Value;
        context["submitter"] = SubmitterRecord(requester.Email, requester.Name);
        // "Sign" with an uploaded signature picture: the server attaches the signer's own picture.
        await Signatures.MarkUsedAsync(_db, Signatures.Stamp(context, def.Form.Fields, form.Values, null, name,
            await Signatures.CurrentAsync(_db, email, ct)), ct);

        var run = NewRun(workflow, requester.Email, requester.Name, test);
        if (forPerson is not null) (run.SubmittedByEmail, run.SubmittedByName) = (email, name);
        // Queue #122: a form with an automatic title ignores any typed title.
        run.Title = WorkflowRun.CleanTitle(RequestTitle.From(def.Form, context) ?? input.GetValueOrDefault(WorkflowRun.TitleKey));
        run.LinksTo = RequestLinkService.LinksIn(def.Form, form.Values);   // queue #107
        // The first Department field on the form categorises the request.
        var departmentField = def.Form.Fields.FirstOrDefault(f => f.Type == FieldTypes.Department && form.Values.GetValueOrDefault(f.Key) is Dictionary<string, object?>);
        if (departmentField is not null && form.Values[departmentField.Key] is Dictionary<string, object?> department
            && Values.TryToNumber(department.GetValueOrDefault("id"), out var departmentId))
        {
            // A test request is filed under no department, so department approvers never see it in their lists.
            if (!test) run.DepartmentId = (long)departmentId;
            run.DepartmentName = Values.ToText(department.GetValueOrDefault("name"));
        }
        // Queue #105: the requester's building(s), for building viewers; the worker fills it in if the staff list is down.
        if (!test && _staff is not null) run.Buildings = await _staff.BuildingsOfAsync(requester.Email, ct);
        // Every uploaded file on the form, as one list flow steps can use (e.g. to attach them to a ticket).
        var files = CollectFiles(def.Form, form.Values);
        context["attachments"] = files;

        // The files now belong to this request: claim them before any step runs, so they can never be
        // deleted or attached to a second request while this one is in progress.
        var fileIds = files.OfType<Dictionary<string, object?>>().Select(f => Values.ToText(f.GetValueOrDefault("id"))).ToList();
        var warning = PerDiemService.WarningFor(def.Form, form.Values);
        var id = await StartAsync(run, def, context, ct, warning: warning, beforeFirstStep: async runId =>
        {
            if (forPerson is not null)
                await NotifyAsync(run, new[] { requester.Email }, $"Submitted for you: {run.Label}",
                    $"{name} submitted this request in your name. You are the requester: you will get its updates and make any changes that are asked for.", run.Url, ct,
                    card: Card(run, "Submitted for you", EmailTones.Brand, $"{name} submitted a request for you",
                        $"**{name}** submitted this request in your name. You are the requester: you will get its updates and make any changes that are asked for. If you did not expect it, open it and withdraw it.",
                        "View request", $"You got this because {name} named you as the requester."));
            if (fileIds.Count == 0) return;
            var claimed = await _db.Attachments.Where(a => fileIds.Contains(a.PublicId) && a.OwnerEmail == email && a.RunId == null).ToListAsync(ct);
            foreach (var attachment in claimed) (attachment.RunId, attachment.OwnerEmail) = (runId, requester.Email);
            await _db.SaveChangesAsync(ct);
        });
        return (form, id);
    }

    /// <summary>Who a request is from.</summary>
    public sealed record Requester(string Email, string Name);

    /// <summary>Queue #159: whether this person may submit the form for someone else (they are on the form's list).</summary>
    public async Task<bool> MaySubmitForOthersAsync(FormDefinition form, string email, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(form.SubmitForOthers) || email.Length == 0) return false;
        _engine ??= await BuildEngineAsync(_freshservice, ct);
        try { return _engine.ResolvePeople(form.SubmitForOthers, "Who may submit for someone else").Contains(email, StringComparer.OrdinalIgnoreCase); }
        catch (ExpressionException) { return false; }   // a team that no longer exists: nobody
    }

    /// <summary>
    /// Queue #159: the staff member these answers are submitted for (<see cref="WorkflowRun.ForKey"/>), checked on the server.
    /// Both null: the person submits for themselves.
    /// </summary>
    public async Task<(Requester? For, string? Error)> SubmittingForAsync(FormDefinition form, IDictionary<string, object?> input, string email, CancellationToken ct)
    {
        var person = (input.TryGetValue(WorkflowRun.ForKey, out var raw) ? raw as string ?? "" : "").Trim().ToLowerInvariant();
        if (person.Length == 0 || person == email) return (null, null);
        if (!await MaySubmitForOthersAsync(form, email, ct)) return (null, "You cannot submit this form for someone else.");
        if (!EmailShape.IsMatch(person) || person.Length > 254 || !Emails.DomainAllowed(person, _domains))
            return (null, "Submitting for: enter the district email address of the person this is for.");
        var known = await _db.Users.AsNoTracking().Where(u => u.Email == person).Select(u => u.Name).FirstOrDefaultAsync(ct);
        if (_staff is { IsConfigured: true })
        {
            if (await _staff.FindAsync(person, ct) is { } member)
                return (new Requester(person, member.Name.Length > 0 ? PersonName.Tidy(member.Name) : string.IsNullOrWhiteSpace(known) ? person : known), null);
            if (!await _db.StaffExceptions.AsNoTracking().AnyAsync(x => x.Email == person, ct))
                return (null, $"Submitting for: {person} could not be found on the staff list. Check the address.");
        }
        return (new Requester(person, string.IsNullOrWhiteSpace(known) ? person : known), null);
    }

    private static WorkflowRun NewRun(Workflow workflow, string email, string name, bool test = false) => new()
    {
        WorkflowId = workflow.Id,
        WorkflowName = workflow.Name,
        WorkflowVersion = workflow.PublishedVersion,
        DefinitionJson = (test ? workflow.DraftJson : workflow.PublishedJson) ?? "{}",
        IsTest = test,
        SubmitterEmail = email,
        SubmitterName = name,
        Status = RunStatus.Running,
        CreatedAt = DateTime.UtcNow,
        UpdatedAt = DateTime.UtcNow,
    };

    private async Task<int> StartAsync(WorkflowRun run, WorkflowDefinition def, Dictionary<string, object?> context, CancellationToken ct,
        Func<int, Task>? beforeFirstStep = null, string? warning = null)
    {
        // Save first so the run has an ID that formulas (run.id) and the timeline can use. The definition is
        // stored once and shared by every run on this version.
        run.DefinitionId ??= await _defs.IdForAsync(_db, run.DefinitionJson, ct);
        run.ContextJson = Stored(run, context);
        _db.Runs.Add(run);
        await _db.SaveChangesAsync(ct);

        var runInfo = Values.NewDict();
        runInfo["id"] = (decimal)run.Id;
        runInfo["workflow"] = run.WorkflowName;
        runInfo["title"] = run.Title;
        context["run"] = runInfo;

        if (beforeFirstStep is not null) await beforeFirstStep(run.Id);

        var state = new RunState { Context = context, PrivateKeys = StudentData.KeysOf(def) };
        state.NewEvents.Add(new RunEvent(null, "info",
            string.IsNullOrEmpty(run.SubmitterEmail) ? "Started by a Freshservice ticket event."
                : run.SubmittedByEmail.Length > 0 ? $"Submitted by {run.SubmittedByName} for {run.SubmitterName}." : $"Submitted by {run.SubmitterName}."));
        if (run.IsTest)
            state.NewEvents.Add(new RunEvent(null, "info",
                "Test request, using the workflow's draft. Every approval, task and notification comes to you instead; help desk steps are pretend. It is deleted automatically after 7 days."));
        if (warning is not null) state.NewEvents.Add(new RunEvent(null, "warning", warning));
        await (await EngineAsync(run, ct)).StartAsync(def.Flow, state, ct);
        await SaveAsync(run, state, ct);
        return run.Id;
    }

    // ---- persistence -----------------------------------------------------------------

    /// <summary>Loads a request's state, with its students' details put back from the roster for the steps to use.</summary>
    private async Task<RunState> LoadAsync(WorkflowRun run, CancellationToken ct)
    {
        var state = Load(run);
        await Students.RestoreAsync(Json.ParseDefinition(run.DefinitionJson), state.Context, ct);
        return state;
    }

    private StudentAnswers Students => _students ??= new StudentAnswers(_roster ?? new NoStudentRoster(), _calendar);
    private StudentAnswers? _students;

    /// <summary>What is written to the database: student fields keep only the student number.</summary>
    private static string Stored(WorkflowRun run, Dictionary<string, object?> context)
    {
        var copy = new Dictionary<string, object?>(context, StringComparer.OrdinalIgnoreCase);
        StudentData.Minimize(Json.ParseDefinition(run.DefinitionJson), copy);
        return Json.Serialize(copy);
    }

    private static RunState Load(WorkflowRun run) => new()
    {
        PrivateKeys = StudentData.KeysOf(Json.ParseDefinition(run.DefinitionJson)),
        Status = run.Status,
        CurrentNodeId = run.CurrentNodeId,
        Context = Json.ToValues(run.ContextJson),
        WaitingTicketId = run.WaitingTicketId,
        Error = run.Error,
    };

    /// <summary>The approved line's name and title, from the staff list (else the person's Greenlight name).</summary>
    private async Task FillApproverAsync(FrozenMemo memo, CancellationToken ct)
    {
        if (memo.Approved is not { Email.Length: > 0 } line) return;
        if (_staff is not null && await _staff.FindAsync(line.Email, ct) is { } person)
        {
            if (person.Name.Length > 0) line.Name = PersonName.Tidy(person.Name);
            line.Title = person.Title;
            return;
        }
        var known = await _db.Users.AsNoTracking().Where(u => u.Email == line.Email).Select(u => u.Name).FirstOrDefaultAsync(ct);
        if (!string.IsNullOrWhiteSpace(known)) line.Name = PersonName.Tidy(known);
        else if (line.Name.Length == 0) line.Name = line.Email;
    }

    /// <summary>
    /// Queue #66: a memo whose approved line names a later step (memo → checked → approved) gets the approver's name,
    /// title and date once they approve, and only then goes to the form's PDF folder. If the request completes without
    /// that approval, the memo is saved with the line blank; a rejected request saves none.
    /// </summary>
    private async Task<DateTime> FillLateApprovalsAsync(WorkflowRun run, RunState state, DateTime at, CancellationToken ct)
    {
        var open = await _db.RunMemos.Where(m => m.RunId == run.Id && m.Status != RunMemoStatus.Replaced).ToListAsync(ct);
        if (open.Count == 0) return at;
        var flow = Json.ParseDefinition(run.DefinitionJson).Flow;
        foreach (var row in open)
        {
            var memo = System.Text.Json.JsonSerializer.Deserialize<FrozenMemo>(row.ContentJson, Json.Options) ?? new FrozenMemo();
            if (!Memos.WaitsForApproval(memo)) continue;
            if (Memos.FindApproval(memo.Approved!.Ref, flow, state.Context) is { } found)
            {
                found.Label = memo.Approved.Label;
                found.Ref = memo.Approved.Ref;
                memo.Approved = found;
                await FillApproverAsync(memo, ct);
                row.ContentJson = Json.Serialize(memo);
                _db.RunEvents.Add(new RunEventRow { RunId = run.Id, At = at = at.AddTicks(1), Kind = "info",
                    Message = $"{row.Title}: the “{memo.Approved.Label.TrimEnd(':')}” line was filled in ({memo.Approved.Name})." });
                if (row.Status == RunMemoStatus.Final) EnqueueMemoPdf(run, row, at = at.AddTicks(1));
            }
            else if (state.Status == RunStatus.Completed && row.Status == RunMemoStatus.Final
                     && !await _db.PdfExports.AnyAsync(x => x.MemoId == row.Id, ct))
                EnqueueMemoPdf(run, row, at = at.AddTicks(1));
        }
        return at;
    }

    /// <summary>Queue #65: TO/FROM lines from the staff list — "Name, Title" for each person (else their Greenlight name, else the address).</summary>
    private async Task FillPeopleLinesAsync(FrozenMemo memo, CancellationToken ct)
    {
        foreach (var line in memo.Header.Where(l => l.Emails is { Count: > 0 }))
        {
            var shown = new List<string>();
            foreach (var email in line.Emails!)
            {
                var address = email.Trim().ToLowerInvariant();
                if (_staff is not null && await _staff.FindAsync(address, ct) is { } person && (person.Name.Length > 0 || person.Title.Length > 0))
                {
                    shown.Add(Memos.PersonLine(PersonName.Tidy(person.Name), person.Title));
                    continue;
                }
                var known = await _db.Users.AsNoTracking().Where(u => u.Email == address).Select(u => u.Name).FirstOrDefaultAsync(ct);
                shown.Add(string.IsNullOrWhiteSpace(known) ? address : PersonName.Tidy(known));
            }
            line.Parts = new List<MemoPart> { new() { T = string.Join("; ", shown) } };
        }
    }

    /// <summary>A final memo goes to the form's network folder too, when it has one (queue #58).</summary>
    private void EnqueueMemoPdf(WorkflowRun run, RunMemo memo, DateTime at)
    {
        var events = new List<RunEventRow>();
        PdfExportService.EnqueueMemo(_db, run, Json.ParseDefinition(run.DefinitionJson).Form, memo, events);
        foreach (var e in events) { e.At = at; _db.RunEvents.Add(e); }
    }

    private async Task<bool> TrySaveAsync(WorkflowRun run, RunState state, CancellationToken ct)
    {
        try
        {
            await SaveAsync(run, state, ct);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            _log.LogWarning("Run {RunId} was changed concurrently; discarding this update", run.Id);
            DetachChanges();
            return false;
        }
    }

    /// <summary>Drops only the unsaved changes after a save clash, so the rest of a batch loop stays tracked (queue #136).</summary>
    private void DetachChanges()
    {
        foreach (var entry in _db.ChangeTracker.Entries().Where(e => e.State != EntityState.Unchanged).ToList())
            entry.State = EntityState.Detached;
    }

    /// <summary>Stand-ins named by approvers who are away today. Never the requester, and never someone already asked.</summary>
    private async Task<List<(string StandIn, string For)>> StandInsForAsync(IReadOnlyCollection<string> approvers, string submitterEmail, CancellationToken ct)
    {
        var today = DateTime.Now.Date;
        var active = await _db.Delegations.AsNoTracking()
            .Where(d => approvers.Contains(d.FromEmail) && d.StartsOn <= today && d.EndsOn >= today).ToListAsync(ct);
        return active.Where(d => d.ToEmail != submitterEmail && !approvers.Contains(d.ToEmail))
            .GroupBy(d => d.FromEmail).Select(g => (g.First().ToEmail, g.Key)).ToList();
    }

    private async Task SaveAsync(WorkflowRun run, RunState state, CancellationToken ct)
    {
        var statusBefore = run.Status;
        var link = run.Url;
        var label = run.Label;
        run.Status = state.Status;
        run.CurrentNodeId = state.CurrentNodeId;
        run.ContextJson = Stored(run, state.Context);
        // Kept after the wait ends (every lookup also checks Status == WaitingTicket): a finished request
        // that once waited on its ticket reads "Completed"; one that only opened a ticket reads "Submitted".
        run.WaitingTicketId = state.Status == RunStatus.WaitingTicket ? state.WaitingTicketId : run.WaitingTicketId;
        run.Error = state.Status == RunStatus.Failed ? state.Error : null;
        run.UpdatedAt = DateTime.UtcNow;
        run.Version++;
        if (state.Context.GetValueOrDefault("ticket") is Dictionary<string, object?> ticket && ParseTicketId(ticket.GetValueOrDefault("id")) is long ticketId)
            run.TicketId = ticketId;

        var at = DateTime.UtcNow;
        foreach (var e in state.NewEvents)
        {
            // Keep insertion order stable even when several events share a timestamp.
            at = at.AddTicks(1);
            _db.RunEvents.Add(new RunEventRow { RunId = run.Id, At = at, NodeId = e.NodeId, Kind = e.Kind, Message = e.Message });
        }
        state.NewEvents.Clear();

        // The database filter can return a tracked task that was just decided in memory, so filter again.
        var pending = (await _db.ApprovalTasks.Where(t => t.RunId == run.Id && t.Status == ApprovalStatus.Pending).ToListAsync(ct))
            .Where(t => t.Status == ApprovalStatus.Pending).ToList();
        if (RunStatus.IsWaitingOnPeople(state.Status) && state.PendingApproval is { } approval)
        {
            var isTask = approval.Kind == TaskKinds.Task;
            if (!pending.Any(t => t.NodeId == approval.NodeId))
            {
                if (run.IsTest)
                {
                    // Queue #28: the tester is asked instead; the timeline records who really would have been.
                    var would = approval.Assignees.Count == 0 ? "nobody (check the step's approvers)" : string.Join(", ", approval.Assignees);
                    _db.RunEvents.Add(new RunEventRow { RunId = run.Id, At = at = at.AddTicks(1), NodeId = approval.NodeId, Kind = "info",
                        Message = $"Test: “{approval.Title}” would ask {would}" +
                                  (approval.EscalateTo.Count > 0 ? $", escalating to {string.Join(", ", approval.EscalateTo)}" : "") + ". It is asked of you instead." });
                    approval.Assignees = new List<string> { run.SubmitterEmail };
                    approval.EscalateTo = new List<string>();
                    approval.DueNotify = new List<string>();
                }
                var created = new ApprovalTask
                {
                    RunId = run.Id,
                    NodeId = approval.NodeId,
                    Kind = isTask ? TaskKinds.Task : TaskKinds.Approval,
                    Title = approval.Title.Length > 300 ? approval.Title[..300] : approval.Title,
                    Instructions = approval.Instructions,
                    Assignees = ApprovalTask.Pack(approval.Assignees),
                    Rule = ApprovalRules.Normalize(approval.Rule),
                    Position = approval.Position,
                    RemindDays = approval.RemindDays,
                    EscalateDays = approval.EscalateDays,
                    EscalateTo = approval.EscalateTo.Count == 0 ? "" : ApprovalTask.Pack(approval.EscalateTo),
                    DueOn = approval.DueOn,
                    DueNotify = approval.DueNotify.Count == 0 ? "" : ApprovalTask.Pack(approval.DueNotify),
                    CreatedAt = DateTime.UtcNow,
                };
                // Approvers who are away today have named someone to decide for them.
                var standIns = run.IsTest ? new() : await StandInsForAsync(approval.Assignees, run.SubmitterEmail, ct);
                if (standIns.Count > 0)
                {
                    created.StandIns = ";" + string.Join(";", standIns.Select(p => $"{p.StandIn}={p.For}")) + ";";
                    created.RebuildExtra();
                    foreach (var (standIn, original) in standIns)
                        _db.RunEvents.Add(new RunEventRow { RunId = run.Id, At = at = at.AddTicks(1), NodeId = approval.NodeId, Kind = "info", Message = $"{original} is away, so {standIn} can decide in their place." });
                }
                _db.ApprovalTasks.Add(created);
                var standInEmails = standIns.Select(p => p.StandIn).ToList();
                var from = string.IsNullOrEmpty(run.SubmitterName) ? "A request" : run.SubmitterName + "’s request";
                await NotifyAsync(run, approval.Assignees.Concat(standInEmails), isTask ? $"Task for you: {label}" : $"Approval needed: {label}",
                    $"{from} is waiting for {(isTask ? "you to complete" : "your decision")}: {StepText(approval.Title, approval.Position)}." +
                    (approval.Instructions.Length > 0 ? "\n\n" + approval.Instructions : ""), link, ct,
                    card: Card(run, isTask ? "Task for you" : "Approval needed", EmailTones.Blue,
                        isTask ? $"{label} has a task for you" : $"{label} needs your decision",
                        isTask ? $"**{from}** is waiting for you to complete a step."
                               : $"**{from}** is waiting for your decision. Nothing happens until you approve, send it back, or reject it.",
                        isTask ? "Open task" : "Review and decide",
                        "You got this because this step asks you (or someone you are standing in for).",
                        new[] { new EmailRow("Your step", StepText(approval.Title, approval.Position)) },
                        new[] { new EmailNote("Instructions for this step", approval.Instructions) }));
            }
        }
        else if (!RunStatus.IsWaitingOnPeople(state.Status))
        {
            // The run moved on (cancelled, failed elsewhere…): nothing should stay in anyone's inbox.
            foreach (var t in pending) t.Status = ApprovalStatus.Cancelled;
        }

        // Queue #66: memos made before the step their approved line names was approved are filled in now.
        at = await FillLateApprovalsAsync(run, state, at, ct);

        // Memos from "Make memo" steps (queue #58): a newer memo from the same step replaces the earlier one.
        foreach (var memo in state.NewMemos)
        {
            await FillApproverAsync(memo, ct);
            await FillPeopleLinesAsync(memo, ct);
            foreach (var old in await _db.RunMemos.Where(m => m.RunId == run.Id && m.NodeId == memo.NodeId && m.Status != RunMemoStatus.Replaced).ToListAsync(ct))
                old.Status = RunMemoStatus.Replaced;
            var row = new RunMemo
            {
                RunId = run.Id, NodeId = memo.NodeId, Title = memo.Title.Length > 300 ? memo.Title[..300] : memo.Title,
                ContentJson = Json.Serialize(memo), Status = memo.Draft ? RunMemoStatus.Draft : RunMemoStatus.Final, CreatedAt = DateTime.UtcNow,
            };
            _db.RunMemos.Add(row);
            // Queue #66: a memo waiting for its approved line is saved as a PDF once it is filled in.
            if (!memo.Draft && (!Memos.WaitsForApproval(memo) || state.Status == RunStatus.Completed)) EnqueueMemoPdf(run, row, at = at.AddTicks(1));
        }
        state.NewMemos.Clear();

        // Messages from "Send notification" steps.
        foreach (var group in state.NewNotifications.GroupBy(n => (n.Title, n.Body)))
        {
            // The email links to the request, so the people told can open it (queue #50).
            if (!run.IsTest) run.ShareWith(group.Select(n => n.Email));
            await NotifyAsync(run, group.Select(n => n.Email), group.Key.Title, group.Key.Body, link, ct);
        }
        state.NewNotifications.Clear();

        // Tell the people who are waiting on the outcome.
        if (state.Status != statusBefore)
        {
            var submitter = new[] { run.SubmitterEmail };
            var decision = state.Context.GetValueOrDefault("approval") as Dictionary<string, object?>;
            var comment = Values.ToText(decision?.GetValueOrDefault("comment"));
            switch (state.Status)
            {
                case RunStatus.Completed:
                    await NotifyAsync(run, submitter, $"Completed: {label}", "Your request has been completed.", link, ct,
                        card: Card(run, "Completed", EmailTones.Green, "Your request is complete", "Good news: every step is done.", "View request", WhySubmitter,
                            run.TicketId is long ticketNo ? new[] { new EmailRow("Help desk ticket", "#" + ticketNo) } : null));
                    await NotifyWhenDoneAsync(run, link, ct);
                    // Queue #51: a PDF for the document repository, saved in the background.
                    var pdfEvents = new List<RunEventRow>();
                    PdfExportService.Enqueue(_db, run, Json.ParseDefinition(run.DefinitionJson).Form, pdfEvents);
                    foreach (var e in pdfEvents) { e.At = DateTime.UtcNow.AddTicks(2000); _db.RunEvents.Add(e); }
                    break;
                case RunStatus.Rejected:
                    await NotifyAsync(run, submitter, $"Not approved: {label}",
                        $"Your request was not approved{(decision is null ? "" : " by " + Values.ToText(decision.GetValueOrDefault("by")))}." +
                        (comment.Length > 0 ? $"\n\nComment: {comment}" : ""), link, ct,
                        card: Card(run, "Not approved", EmailTones.Red, "Your request was not approved",
                            decision is null ? "Your request was not approved. You can start a new one any time."
                                             : $"**{Values.ToText(decision.GetValueOrDefault("by"))}** decided not to approve this request. You can start a new one any time.",
                            "View request", WhySubmitter, notes: new[] { new EmailNote("Reason", comment, EmailTones.Red) }));
                    break;
                case RunStatus.Cancelled when _submitterAlreadyTold:
                    break;
                case RunStatus.Cancelled:
                    await NotifyAsync(run, submitter, $"Cancelled: {label}", "Your request was cancelled.", link, ct,
                        card: Card(run, "Cancelled", EmailTones.Grey, "Your request was cancelled", "This request was cancelled, so no one needs to act on it.", "View request", WhySubmitter));
                    break;
                case RunStatus.Failed:
                    await NotifyAsync(run, await _notifications.AdminEmailsAsync(ct), $"Needs attention: {label}",
                        $"This request stopped because of a problem and needs someone to look at it.\n\n{state.Error}", link, ct,
                        card: Card(run, "Needs attention", EmailTones.Red, $"{label} stopped because of a problem",
                            "This request stopped and needs someone to look at it. The request page shows what happened and lets an admin retry it.",
                            "Open request", "You got this because you are a Greenlight admin.",
                            notes: new[] { new EmailNote("Problem", state.Error ?? "", EmailTones.Red) }));
                    break;
            }
        }

        await _db.SaveChangesAsync(ct);
    }
}
