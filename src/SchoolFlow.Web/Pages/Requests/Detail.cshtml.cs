using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using SchoolFlow.Core;
using SchoolFlow.Core.Expressions;
using SchoolFlow.Core.Freshservice;
using SchoolFlow.Core.Workflows;
using SchoolFlow.Web.Data;
using SchoolFlow.Web.Services;

namespace SchoolFlow.Web.Pages.Requests;

public class DetailModel : PageModel
{
    private readonly AppDbContext _db;
    private readonly RunService _runs;
    private readonly IFreshserviceClient _freshservice;
    private readonly IConfiguration _config;
    private readonly AccessService _access;
    private readonly AuditService _audit;
    private readonly SchoolCalendar _calendar;
    private readonly IStudentRoster _roster;

    public DetailModel(AppDbContext db, RunService runs, IFreshserviceClient freshservice, IConfiguration config, AccessService access, AuditService audit,
        SchoolCalendar calendar, IStudentRoster roster)
    {
        _calendar = calendar;
        _roster = roster;
        _access = access;
        _audit = audit;
        _db = db;
        _runs = runs;
        _freshservice = freshservice;
        _config = config;
    }

    /// <summary>Every stop on the request's journey, from submission to the end (the train-stop track).</summary>
    public List<JourneyStop> Stops { get; private set; } = new();
    /// <summary>The student roster could not be reached, so students show by number only.</summary>
    public bool RosterProblem { get; private set; }

    public sealed record FileLink(string Name, string Size, string Url);
    public sealed record Answer(string Label, string Value, List<string>? Columns = null, List<List<string>>? Rows = null, List<FileLink>? Files = null, bool Heading = false,
        string? PreviousValue = null, DateTime? SignedAt = null, string? SignatureUrl = null, bool Waiting = false)
    {
        /// <summary>Printout only (queue #103): "section", "page" (a new printed page, #133), "break", "instructions" or "worksheet" for the form's layout
        /// pieces; empty for an answer.</summary>
        public string Kind { get; init; } = "";
        /// <summary>Printout only: a "half" field, drawn next to its neighbour as on the form.</summary>
        public bool Half { get; init; }
        /// <summary>Printout only: a question left blank, drawn as an empty box.</summary>
        public bool Blank { get; init; }
        /// <summary>Printout only: a worksheet's rows with the answers in their places.</summary>
        public List<WorksheetLine>? Lines { get; init; }
        /// <summary>Queue #107: an "Earlier request" answer the viewer may open links to it.</summary>
        public string? LinkUrl { get; init; }
    }
    /// <summary>One worksheet row on the printout: its description is text pieces and answers (IsValue).</summary>
    public sealed record WorksheetLine(string Number, string Item, List<(string Text, bool IsValue)> Description, string Cost, bool HasCost, bool IsSum);
    /// <summary>A worksheet's rows for the printout; <paramref name="show"/> gives the answer drawn for a cell's field
    /// ("" for an empty line). Also used by the builder's print preview (queue #133).</summary>
    public static List<WorksheetLine> BuildWorksheetLines(FieldDef sheet, IReadOnlyDictionary<string, FieldDef> fieldsByKey, Func<FieldDef, string> show)
    {
        string Show(string key) => fieldsByKey.TryGetValue(key, out var cell) ? show(cell) : "";
        var lines = new List<WorksheetLine>();
        foreach (var row in sheet.Rows ?? new List<WorksheetRow>())
        {
            var text = row.Description ?? "";
            var parts = new List<(string Text, bool IsValue)>();
            var last = 0;
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(text, @"\{([A-Za-z_][A-Za-z0-9_]*)\}"))
            {
                if (m.Index > last && text[last..m.Index].Trim() is { Length: > 0 } before) parts.Add((before, false));
                if (fieldsByKey.ContainsKey(m.Groups[1].Value)) parts.Add((Show(m.Groups[1].Value), true));
                last = m.Index + m.Length;
            }
            if (last < text.Length && text[last..].Trim() is { Length: > 0 } after) parts.Add((after, false));
            var costKey = (row.Cost ?? "").Trim();
            lines.Add(new WorksheetLine(row.Number ?? "", row.Item ?? "", parts, costKey.Length > 0 ? Show(costKey) : "", costKey.Length > 0 && fieldsByKey.ContainsKey(costKey),
                string.IsNullOrEmpty(row.Number) && string.IsNullOrEmpty(row.Item) && !text.Contains('{')));
        }
        return lines;
    }
    /// <summary>Queue #135: the printout's layout rules, shared with the builder's print preview. Fields a worksheet
    /// draws inside its rows are shown there, not again on their own.</summary>
    public static HashSet<string> HeldByWorksheet(IEnumerable<FieldDef> all) =>
        all.Where(x => x.Type == FieldTypes.Worksheet).SelectMany(x => x.Rows ?? new List<WorksheetRow>()).SelectMany(r => r.FieldKeys())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    /// <summary>A "half" field is drawn next to its neighbour on the printout, as on the form (wide types never are).</summary>
    public static bool IsHalf(FieldDef f) =>
        f.Width == "half" && f.Type is not (FieldTypes.Table or FieldTypes.TextArea or FieldTypes.ApprovalChain or FieldTypes.Attachments);
    /// <summary>The printout entry of a layout piece: true for one (<paramref name="entry"/> null when it is left out),
    /// false for a question. <paramref name="cell"/> gives the answer drawn in a worksheet cell.</summary>
    public static bool LayoutEntry(FieldDef f, List<FieldDef> all, Func<FieldDef, string> cell, out Answer? entry)
    {
        entry = null;
        switch (f.Type)
        {
            case FieldTypes.Section or FieldTypes.Page:
                // Queue #133: a page break on the form also starts a new printed page.
                entry = new Answer(f.Label, f.Help ?? "") { Kind = f.Type == FieldTypes.Page ? "page" : "section" };
                return true;
            case FieldTypes.Break:
                entry = new Answer("", "") { Kind = "break" };
                return true;
            case FieldTypes.Instructions:
                // Queue #130: a red warning is advice for whoever fills in the form, not part of the printout.
                if (!FieldTypes.IsWarningBlock(f)) entry = new Answer(f.Label, f.Help ?? "") { Kind = "instructions" };
                return true;
            case FieldTypes.Worksheet:
                var byKey = new Dictionary<string, FieldDef>(StringComparer.OrdinalIgnoreCase);
                foreach (var x in all.Where(x => !string.IsNullOrWhiteSpace(x.Key))) byKey.TryAdd(x.Key, x);
                // A page break just above with the same title already names it (as on the form).
                var title = all.Any(x => x.Type == FieldTypes.Page && x.Label == f.Label) ? "" : f.Label;
                entry = new Answer(title, f.Help ?? "") { Kind = "worksheet", Lines = BuildWorksheetLines(f, byKey, cell) };
                return true;
            default:
                return false;
        }
    }
    /// <summary>Printout (queue #103): lay the answers out like the form — sections, side-by-side fields, worksheets,
    /// empty boxes for questions left blank; fields hidden by a "show only when" rule stay out. The request page keeps
    /// its compact list.</summary>
    protected bool LayoutLikeForm { get; init; }
    /// <summary>Tasks (fill-in steps) waiting for this person on this request.</summary>
    public List<ApprovalTask> MyWork { get; private set; } = new();
    public string TaskFormJson { get; private set; } = "{}";
    /// <summary>The task's answers so far (when it was sent back to be done again), to prefill it.</summary>
    public string TaskValuesJson { get; private set; } = "{}";
    /// <summary>How those answers read, for the "Was: …" note shown when one is changed.</summary>
    public string TaskPreviousJson { get; private set; } = "{}";
    /// <summary>Where "Send back for changes" on the task goes: an earlier task's name, or null for the requester.</summary>
    public string? TaskReturnsTo { get; private set; }
    /// <summary>Approvals already given on this request (an approver sending it back may ask for them all again).</summary>
    public bool HasEarlierApprovals { get; private set; }
    /// <summary>Waiting steps this person may pass to someone else that are not already shown as theirs.</summary>
    public List<ApprovalTask> OthersWaiting { get; private set; } = new();
    /// <summary>Waiting steps this person may pass to someone else.</summary>
    public HashSet<int> CanForward { get; private set; } = new();
    /// <summary>Link to every file on the request as one .zip, when there are two or more.</summary>
    public string? ZipUrl { get; private set; }

    public WorkflowRun Run { get; private set; } = null!;
    /// <summary>The form's letterhead (shown on the printout).</summary>
    public string? LetterheadUrl { get; protected set; }
    public List<RunEventRow> Events { get; private set; } = new();
    public List<ApprovalTask> MyTasks { get; private set; } = new();
    public List<string> PendingAssignees { get; private set; } = new();
    public List<Answer> Fields { get; private set; } = new();
    public List<RunComment> Comments { get; private set; } = new();
    /// <summary>Approval steps that have been decided, oldest first (for the printable record).</summary>
    public List<ApprovalTask> Decisions { get; private set; } = new();
    /// <summary>The requester may take the request back while it is still waiting for approval or for their own changes.</summary>
    public bool CanWithdraw { get; private set; }
    /// <summary>Queue #90: the requester or a manager may cancel an approved request ("the trip is off"), with a reason.</summary>
    public bool CanCancelApproved { get; private set; }
    /// <summary>Queue #94: the other requests in this one's group that this person may open (others are only counted).</summary>
    public List<WorkflowRun> Group { get; private set; } = new();
    public int GroupHidden { get; private set; }
    /// <summary>Requests in the group with a step waiting on this person.</summary>
    public HashSet<int> GroupWaitingOnMe { get; private set; } = new();
    /// <summary>Queue #94: the requester or a manager may link this request with others, or take it out of its group.</summary>
    public bool CanEditGroup { get; private set; }
    /// <summary>Queue #107: requests whose "Earlier request" answer names this one (only the number for those the viewer cannot open).</summary>
    public List<RequestLinkService.Shown> LinkedFrom { get; private set; } = new();
    /// <summary>An approver sent it back and this is the requester: they can edit and resubmit.</summary>
    public bool CanRevise { get; private set; }
    /// <summary>What the approver asked to be changed, when the request has been sent back.</summary>
    public ApprovalTask? ReturnedBy { get; private set; }
    /// <summary>Approval step id → the label of the form's signature line that approving it signs (queue #49).</summary>
    public Dictionary<string, string> SignsOnApprove { get; private set; } = new();
    public bool HasSignaturePicture { get; private set; }
    /// <summary>Retry and cancel are for the workflow's owners and admins.</summary>
    public bool CanManage { get; private set; }
    /// <summary>"Email a link" (queue #50): a finished, real request; its requester or someone who manages it.</summary>
    public bool CanShareLink { get; private set; }
    /// <summary>Saving this request's PDF to its network folder gave up (queue #51); admins can try again.</summary>
    public string? PdfProblem { get; private set; }
    public string? TicketUrl { get; private set; }
    /// <summary>The request's memos (queue #58), newest last; replaced ones are left out.</summary>
    public List<RunMemo> Memos { get; private set; } = new();
    public List<MemoView> MemoViews { get; private set; } = new();
    /// <summary>The person looking is the one who sent the request (no private messages for them).</summary>
    public bool IsRequester { get; private set; }
    /// <summary>The requester or someone working on the request: may write in the discussion (audit fix, Dec 7, 2026).</summary>
    public bool CanComment { get; private set; }
    /// <summary>The draft memo this person's task asks them to check (queue #59), as editable paragraphs.</summary>
    public RunMemo? MemoToReview { get; private set; }
    public string MemoReviewJson { get; private set; } = "[]";
    /// <summary>The answers as loaded, with students' details put back when this person may see them.</summary>
    protected Dictionary<string, object?> LoadedContext { get; private set; } = new();
    /// <summary>Whether this person may see the request's students (always true when it has none).</summary>
    public bool SeesStudents { get; private set; }
    /// <summary>Link to start a new request prefilled from this one, when the form allows it for this person.</summary>
    public string? CopyUrl { get; private set; }
    /// <summary>Queue #97: the waiting step (of this person) that may correct the requester's answers, and those fields.</summary>
    public int? CorrectTaskId { get; private set; }
    public string CorrectFormJson { get; private set; } = "{}";
    public string CorrectValuesJson { get; private set; } = "{}";
    public string CorrectPreviousJson { get; private set; } = "{}";
    public List<string> CorrectLabels { get; private set; } = new();

    /// <summary>Loads the run if the current user may see it: the submitter, anyone asked to approve it, builders and admins.</summary>
    protected async Task<bool> LoadAsync(int id)
    {
        var run = await _db.Runs.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id);
        if (run is null) return false;
        await HttpContext.RequestServices.GetRequiredService<DefinitionStore>().FillAsync(_db, run);
        var email = User.Email();
        if (!await _access.CanViewRunAsync(User, run)) return false;
        var tasks = await _db.ApprovalTasks.AsNoTracking().Where(t => t.RunId == id).ToListAsync();
        CanManage = await _access.CanManageRunAsync(User, run);
        CanShareLink = RunStatus.IsFinished(run.Status) && !run.IsTest && (CanManage || run.SubmitterEmail == email);
        if (User.IsAdmin())
            // Any failed PDF (the request's printout or one of its memos), not just the newest one.
            PdfProblem = await _db.PdfExports.AsNoTracking().Where(x => x.RunId == id && x.Status == PdfExportStatus.Failed)
                .OrderByDescending(x => x.Id).Select(x => x.LastError ?? "").FirstOrDefaultAsync();

        Run = run;
        LetterheadUrl = await Letterhead.UrlAsync(_db, run.WorkflowId);
        var pending = tasks.Where(t => t.Status == ApprovalStatus.Pending).ToList();
        // Someone who has already approved an "all must approve" step has nothing left to do.
        // Audit fix (Dec 7, 2026): no admin override and no passing on approvals on a request you sent yourself.
        var ownRequest = !run.IsTest && run.IsFrom(email);
        // Audit follow-up (Dec 7, 2026): a stand-in that is over counts for nothing here, even before the clean-up has run.
        var ended = await StandIns.EndedOnlyAsync(_db, pending, email, HttpContext.RequestAborted);
        bool Decides(ApprovalTask t) => t.CanBeDecidedBy(email) && !ended.Contains(t.Id);
        var mine = pending.Where(t => (Decides(t) && !t.IsDoneFor(email)) || (User.IsAdmin() && !Decides(t) && !ownRequest)).ToList();
        MyTasks = mine.Where(t => t.Kind != TaskKinds.Task).ToList();
        MyWork = mine.Where(t => t.Kind == TaskKinds.Task).ToList();
        // Anyone asked can pass their place on; owners and admins can pass any waiting step on (the requester only a task asking them).
        foreach (var t in pending.Where(t => ownRequest ? t.Kind == TaskKinds.Task && Decides(t) && !t.IsDoneFor(email)
                     : CanManage || (Decides(t) && !t.IsDoneFor(email)))) CanForward.Add(t.Id);
        OthersWaiting = pending.Where(t => CanForward.Contains(t.Id) && !mine.Contains(t)).ToList();
        if (await _db.Attachments.AsNoTracking().CountAsync(a => a.RunId == id) >= 2) ZipUrl = $"/files/run/{run.PublicId}/zip";
        PendingAssignees = pending.SelectMany(t => t.AssigneeList.Where(a => !t.HasApproved(a)).Concat(t.StandInPairs.Select(p => p.StandIn)).Concat(t.EscalatedList)).Distinct().ToList();
        // Queue #71: the requester never sees private messages. Audit fix (Dec 7, 2026): nor does anyone who can only
        // read the request (shared with them, or told a step is overdue); they cannot write in it either.
        IsRequester = string.Equals(Run.SubmitterEmail, User.Email(), StringComparison.OrdinalIgnoreCase);
        var reviewer = !IsRequester && await _access.IsReviewerAsync(User, run);
        CanComment = (IsRequester && email.Length > 0) || reviewer;
        Comments = await _db.RunComments.AsNoTracking().Where(c => c.RunId == id && (reviewer || !c.Private)).OrderBy(c => c.Id).ToListAsync();
        Decisions = tasks.Where(t => t.Status is ApprovalStatus.Approved or ApprovalStatus.Rejected or ApprovalStatus.Returned).OrderBy(t => t.Id).ToList();
        var isSubmitter = email.Length > 0 && run.SubmitterEmail == email;
        CanWithdraw = isSubmitter && run.Status is RunStatus.WaitingApproval or RunStatus.ChangesRequested;
        CanCancelApproved = (isSubmitter || CanManage) && RunService.CanCancelAfterApproval(run.Status);
        CanRevise = isSubmitter && run.Status == RunStatus.ChangesRequested;
        CanEditGroup = (isSubmitter || CanManage) && !run.IsTest;
        if (run.GroupId is int group)
        {
            var others = await _db.Runs.AsNoTracking().Where(r => r.GroupId == group && r.Id != id && !r.IsTest).OrderBy(r => r.Id)
                .Take(RunService.MaxGroupSize).Select(WorkflowRun.ListColumns).ToListAsync();
            foreach (var other in others)
                if (await _access.CanViewRunAsync(User, other)) Group.Add(other);
                else GroupHidden++;
            var ids = Group.Select(r => r.Id).ToList();
            var needle = ";" + email + ";";
            GroupWaitingOnMe = (await _db.ApprovalTasks.AsNoTracking().Where(t => ids.Contains(t.RunId) && t.Status == ApprovalStatus.Pending
                && email != "" && (t.Assignees.Contains(needle) || t.Extra.Contains(needle))).Select(t => t.RunId).ToListAsync()).ToHashSet();
        }
        if (run.Status == RunStatus.ChangesRequested)
            ReturnedBy = tasks.Where(t => t.Status == ApprovalStatus.Returned).OrderByDescending(t => t.Id).FirstOrDefault();
        Events = await _db.RunEvents.AsNoTracking().Where(e => e.RunId == id).OrderBy(e => e.At).ThenBy(e => e.Id).ToListAsync();

        if (run.TicketId is long ticketId && !run.IsTest && _freshservice.IsLive && !string.IsNullOrWhiteSpace(_config["Freshservice:Domain"]))
            TicketUrl = new Uri(FreshserviceClient.BaseAddressFor(_config["Freshservice:Domain"]!), $"a/tickets/{ticketId}").ToString();

        var workflow = await _db.Workflows.AsNoTracking().FirstOrDefaultAsync(w => w.Id == run.WorkflowId);
        // Queue #142: same rule as the picker on the form (the current published setting decides), so the link never fails.
        if (workflow is { IsLive: true, TriggerType: TriggerTypes.Form } && AccessService.CanSubmit(User, workflow)
            && AccessService.CopyableRuns(Json.ParseDefinition(workflow.PublishedJson!).Form.AllowCopy, email) is { } copyable
            && await _db.Runs.Where(r => r.Id == run.Id).AnyAsync(copyable))
            CopyUrl = $"/Start/{workflow.Id}?copy={run.PublicId}";

        var def = Json.ParseDefinition(run.DefinitionJson);
        var context = Json.ToValues(run.ContextJson);
        HasEarlierApprovals = context.GetValueOrDefault("approvals") is List<object?> { Count: > 0 };
        Memos = await _db.RunMemos.AsNoTracking().Where(m => m.RunId == id && m.Status != RunMemoStatus.Replaced).OrderBy(m => m.Id).ToListAsync();
        if (MyWork.FirstOrDefault() is { } memoWork && def.Flow.Nodes.FirstOrDefault(n => n.Id == memoWork.NodeId) is { Type: NodeTypes.Memo } memoNode)
        {
            // Queue #59: the task is checking the memo's wording.
            MemoToReview = Memos.LastOrDefault(m => m.NodeId == memoNode.Id && m.Status == RunMemoStatus.Draft);
            if (MemoToReview is not null)
            {
                var draft = System.Text.Json.JsonSerializer.Deserialize<FrozenMemo>(MemoToReview.ContentJson, Json.Options) ?? new FrozenMemo();
                MemoReviewJson = Json.Serialize(draft.Paragraphs.Select(SchoolFlow.Core.Workflows.Memos.ToEditText).ToList()).Replace("<", "\\u003c");
            }
        }
        else if (MyWork.FirstOrDefault() is { } work && def.Flow.Nodes.FirstOrDefault(n => n.Id == work.NodeId) is { } workNode)
        {
            TaskFormJson = Json.Serialize(new FormDefinition { Fields = workNode.Fields ?? new List<FieldDef>(), SubmitLabel = "Complete task" }).Replace("<", "\\u003c");
            // Sent back to be done again: start from what was entered last time.
            var again = Values.NewDict();
            var shown = new Dictionary<string, string>();
            foreach (var f in (workNode.Fields ?? new List<FieldDef>()).Where(f => !FieldTypes.IsLayout(f.Type) && f.Type != FieldTypes.Calculated))
            {
                if (!context.TryGetValue(f.Key, out var v) || Values.IsBlank(v)) continue;
                again[f.Key] = v;
                shown[f.Key] = Ui.Display(v, f.Type, f.Format, f.Decimals);
            }
            TaskValuesJson = Json.Serialize(again).Replace("<", "\\u003c");
            TaskPreviousJson = Json.Serialize(shown).Replace("<", "\\u003c");
            TaskReturnsTo = tasks.Where(t => t.Kind == TaskKinds.Task && t.Status == ApprovalStatus.Done && t.NodeId != work.NodeId
                    && def.Flow.Nodes.Any(n => n.Id == t.NodeId && n.Type == NodeTypes.Task))
                .OrderByDescending(t => t.DecidedAt).ThenByDescending(t => t.Id).Select(t => t.Title).FirstOrDefault();
        }

        // Queue #97: "Correct answers" on the step waiting for this person, when the step allows it.
        foreach (var waiting in MyTasks.Concat(MyWork))
        {
            if (run.Status is not (RunStatus.WaitingApproval or RunStatus.WaitingTask) || waiting.NodeId != run.CurrentNodeId) break;
            if (def.Flow.Nodes.FirstOrDefault(n => n.Id == waiting.NodeId) is not { } stepNode) continue;
            var correctable = SchoolFlow.Core.Workflows.AnswerCorrections.Fields(def, stepNode);
            if (correctable.Count == 0) continue;
            CorrectTaskId = waiting.Id;
            CorrectLabels = correctable.Select(f => string.IsNullOrWhiteSpace(f.Label) ? f.Key : f.Label.Trim()).ToList();
            CorrectFormJson = Json.Serialize(new FormDefinition { Fields = correctable, SubmitLabel = "Save corrections" }).Replace("<", "\\u003c");
            var now = Values.NewDict();
            var shownNow = new Dictionary<string, string>();
            foreach (var f in correctable)
            {
                var v = context.GetValueOrDefault(f.Key);
                now[f.Key] = v;
                shownNow[f.Key] = f.Type == FieldTypes.Table ? "the earlier rows" : Values.IsBlank(v) ? "(blank)" : Ui.Display(v, f.Type, f.Format, f.Decimals);
            }
            CorrectValuesJson = Json.Serialize(now).Replace("<", "\\u003c");
            CorrectPreviousJson = Json.Serialize(shownNow).Replace("<", "\\u003c");
            break;
        }

        // Student fields, and anything worked out from them, are hidden from people without student access.
        var studentKeys = SchoolFlow.Core.Forms.StudentData.KeysOf(def);
        // A request keeps only the student number. The details are looked up now, for people who may see
        // this student: anyone asked to act on the request, the requester if they have student access, and
        // otherwise people whose student access covers the student's location or district.
        var seesStudents = studentKeys.Count == 0;
        if (!seesStudents)
        {
            // The PDF saved for the document repository shows the students (owner, Dec 2, 2026, queue #53).
            var standingInFor = await StandIns.ActiveForAsync(_db, email, HttpContext.RequestAborted);
            var actsOnIt = PdfExportPasses.RunOf(User) == run.Id || tasks.Any(t => StudentVisibility.Involves(t, email, standingInFor));
            var filter = await HttpContext.RequestServices.GetRequiredService<StudentScopeService>().FilterForAsync(email, HttpContext.RequestAborted);
            var answers = new StudentAnswers(_roster, _calendar);
            var ids = StudentAnswers.IdsOf(def, context).ToList();
            IReadOnlyDictionary<string, SchoolFlow.Core.StudentInfo> known = new Dictionary<string, SchoolFlow.Core.StudentInfo>();
            try { known = await answers.LookupAsync(ids, HttpContext.RequestAborted); }
            catch (Exception ex) when (ex is Microsoft.Data.SqlClient.SqlException or InvalidOperationException) { RosterProblem = true; HttpContext.Items[PdfExportPasses.RosterProblemItem] = true; }
            seesStudents = StudentVisibility.MaySee(actsOnIt, isSubmitter, filter, ids, known);
            if (seesStudents && !RosterProblem) await answers.RestoreAsync(def, context, known, HttpContext.RequestAborted);
        }
        LoadedContext = context;
        SeesStudents = seesStudents && !RosterProblem;
        // Queue #70: memos are shown on the request page, above the approval, so the approver reads them first.
        MemoViews = Memos.Select(m => MemoView.Build(m, LoadedContext, SeesStudents, RosterProblem)).ToList();
        // Queue #101: each memo with its letterhead, as on the memo page and its PDF (the memo step's own, else the form's).
        foreach (var view in MemoViews) view.LetterheadUrl = await Letterhead.UrlOfAsync(_db, view.Made.LetterheadId) ?? LetterheadUrl;
        // How answers read before the latest change ("Edited · was: …").
        var previous = context.GetValueOrDefault("_previous") as Dictionary<string, object?>;
        // The journey: what has happened, where it is now (and whose desk), and what is still to come.
        var nameOf = await Journey.NamesAsync(_db, tasks.SelectMany(t => t.AssigneeList.Concat(t.StandInPairs.Select(p => p.StandIn)).Concat(t.EscalatedList)
            .Append(t.DecidedBy ?? ""))
            // and the people the request names (chain approvers, the requester) for stops still to come
            .Concat(System.Text.RegularExpressions.Regex.Matches(run.ContextJson, @"[A-Za-z0-9._%+\-']+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}").Select(m => m.Value)));
        Stops = Journey.Build(def, run, context, tasks, DateTime.UtcNow, await _calendar.ClosedDaysAsync(), nameOf,
            seesStudents ? new HashSet<string>() : studentKeys);
        string? Was(string key) => previous is not null && previous.TryGetValue(key, out var was) && !studentKeys.Contains(key) ? Values.ToText(was) : null;
        // Signature lines an approval step signs (queue #49): signed when that step was approved.
        var approverLines = SchoolFlow.Core.Workflows.ApproverSignatures.Lines(def);
        // The step waiting now, and what approving it signs (an approval step, or this position of a chain).
        foreach (var node in def.Flow.Nodes.Where(n => n.Id == run.CurrentNodeId))
            if (SchoolFlow.Core.Workflows.ApproverSignatures.LineAt(def, node, SchoolFlow.Core.Workflows.ApproverSignatures.SlotNow(node, context)) is { } signsNow)
                SignsOnApprove[node.Id] = signsNow.Label;
        if (SignsOnApprove.Count > 0) HasSignaturePicture = await Signatures.CurrentAsync(_db, User.Email(), HttpContext.RequestAborted) is not null;
        // Task answers the form shows in a spot of their own (queue #61): not repeated under the task below.
        var placed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Queue #107: earlier requests this one links to, and the later ones that link to it, as this viewer may see them.
        var linkService = HttpContext.RequestServices.GetRequiredService<RequestLinkService>();
        var linkShown = await linkService.ShowAsync(User, def.Form.Fields.Where(f => f.Type == FieldTypes.Request)
            .Select(f => SchoolFlow.Core.Forms.RequestLinks.IdOf(context.GetValueOrDefault(f.Key))).OfType<int>(), HttpContext.RequestAborted);
        LinkedFrom = await linkService.LinkedFromAsync(User, run, HttpContext.RequestAborted);
        AddAnswers(def.Form.Fields, run.CreatedAt);
        // What was added along the way by completed tasks (the latest time each task was done).
        foreach (var done in tasks.Where(t => t.Kind == TaskKinds.Task && t.Status == ApprovalStatus.Done).GroupBy(t => t.NodeId).Select(g => g.OrderBy(t => t.Id).Last()).OrderBy(t => t.Id))
        {
            if (def.Flow.Nodes.FirstOrDefault(n => n.Id == done.NodeId)?.Fields is not { Count: > 0 } taskFields) continue;
            var heading = Fields.Count;
            AddAnswers(taskFields.Where(f => !placed.Contains(f.Key)), done.DecidedAt ?? run.UpdatedAt);
            // No heading when every answer of the task already has its own spot on the form (nothing left under it).
            if (Fields.Count > heading)
                Fields.Insert(heading, new Answer(done.Title, $"Completed by {done.DecidedBy}{(done.DecidedAt is DateTime at ? " · " + Ui.Local(at).ToString("MMM d, yyyy h:mm tt") : "")}", Heading: true));
        }
        return true;

        void AddAnswers(IEnumerable<FieldDef> answered, DateTime signedAt)
        {
        var all = answered.ToList();
        var held = LayoutLikeForm ? HeldByWorksheet(all) : new HashSet<string>();
        FieldDef listed = null!;
        foreach (var item in all.Where(f => LayoutLikeForm || !FieldTypes.IsLayout(f.Type) || f.Type == FieldTypes.TaskAnswer))
        {
            listed = item;
            if (LayoutLikeForm)
            {
                if (held.Contains(listed.Key) || !Shown(listed)) continue;
                if (LayoutEntry(listed, all, WorksheetCell, out var entry))
                {
                    if (entry is not null) Fields.Add(entry);
                    continue;
                }
            }
            var f = listed;
            var fieldSignedAt = signedAt;
            if (listed.Type == FieldTypes.TaskAnswer)
            {
                // The task's answer, shown under this spot's label (queue #61).
                var key = (listed.Source ?? "").Trim();
                var step = def.Flow.Nodes.FirstOrDefault(n => n.Type == NodeTypes.Task && (n.Fields ?? new List<FieldDef>()).Any(x => !FieldTypes.IsLayout(x.Type) && string.Equals(x.Key, key, StringComparison.OrdinalIgnoreCase)));
                if (step is null) continue;
                var source = step.Fields!.First(x => !FieldTypes.IsLayout(x.Type) && string.Equals(x.Key, key, StringComparison.OrdinalIgnoreCase));
                placed.Add(source.Key);
                var stepDone = tasks.Where(t => t.NodeId == step.Id && t.Kind == TaskKinds.Task && t.Status == ApprovalStatus.Done).OrderBy(t => t.Id).LastOrDefault();
                if (Values.IsBlank(context.GetValueOrDefault(source.Key)))
                {
                    if (!RunStatus.IsFinished(run.Status))
                        Add(new Answer(listed.Label, "Filled in by " + (string.IsNullOrWhiteSpace(step.Label) ? "a later task" : step.Label), Waiting: true));
                    else if (LayoutLikeForm) Add(new Answer(listed.Label, "") { Blank = true });
                    continue;
                }
                f = new FieldDef { Key = source.Key, Label = listed.Label, Type = source.Type, Format = source.Format, Decimals = source.Decimals, Columns = source.Columns };
                fieldSignedAt = stepDone?.DecidedAt ?? signedAt;
            }
            var value = context.GetValueOrDefault(f.Key);
            if (f.Type == FieldTypes.Signature && approverLines.TryGetValue(f.Key, out var signingStep))
            {
                if (Values.IsBlank(value))
                {
                    Add(new Answer(f.Label, RunStatus.IsFinished(run.Status) ? "Not signed"
                        : $"To be signed by {SchoolFlow.Core.Workflows.ApproverSignatures.Who(signingStep)}", Waiting: true));
                    continue;
                }
                fieldSignedAt = SchoolFlow.Core.Workflows.ApproverSignatures.SignedAt(context, f.Key) ?? tasks.Where(t => t.NodeId == signingStep.Node.Id && t.Status == ApprovalStatus.Approved)
                    .OrderBy(t => t.Id).LastOrDefault()?.DecidedAt ?? signedAt;
            }
            if (Values.IsBlank(value))
            {
                // Hidden or unanswered (an unticked box is "No", not blank); the printout keeps an empty box (queue #103).
                if (LayoutLikeForm) Add(new Answer(f.Label, "") { Blank = true });
                continue;
            }
            if (!seesStudents && studentKeys.Contains(f.Key))
            {
                Add(new Answer(f.Label, "Restricted — you do not have access to student information."));
                continue;
            }
            if (f.Type == FieldTypes.Attachments && value is List<object?> uploaded)
            {
                Add(new Answer(f.Label, "", Files: uploaded.OfType<Dictionary<string, object?>>().Select(file => new FileLink(
                    Values.ToText(file.GetValueOrDefault("name")),
                    AttachmentService.DisplaySize(Values.TryToNumber(file.GetValueOrDefault("size"), out var bytes) ? (long)bytes : 0),
                    "/files/" + Uri.EscapeDataString(Values.ToText(file.GetValueOrDefault("id"))))).ToList(), PreviousValue: Was(f.Key)));
            }
            else if (f.Type == FieldTypes.Table && value is List<object?> rows)
            {
                var columns = f.Columns ?? new List<ColumnDef>();
                Add(new Answer(f.Label, "", columns.Select(c => c.Label).ToList(),
                    rows.OfType<Dictionary<string, object?>>()
                        .Select(r => columns.Select(c => Ui.Display(r.GetValueOrDefault(c.Key), c.Type, c.Format, c.Decimals)).ToList()).ToList(),
                    PreviousValue: Was(f.Key)));
            }
            else if (f.Type == FieldTypes.Signature)
            {
                Add(new Answer(f.Label, Values.ToText(value).Trim(), PreviousValue: Was(f.Key), SignedAt: fieldSignedAt,
                    SignatureUrl: Signatures.PictureFor(context, f.Key) is not null ? Signatures.UrlFor(run.PublicId, f.Key) : null));
            }
            else if (f.Type == FieldTypes.Request && SchoolFlow.Core.Forms.RequestLinks.IdOf(value) is int linkedId)
            {
                var link = linkShown.GetValueOrDefault(linkedId);
                Add(new Answer(f.Label, link?.Text ?? $"Request #{linkedId}", PreviousValue: Was(f.Key))
                    { LinkUrl = link is { CanOpen: true } ? link.Url : null });
            }
            else
            {
                Add(new Answer(f.Label, Ui.Display(value, f.Type, f.Format, f.Decimals), PreviousValue: Was(f.Key)));
            }
        }

        void Add(Answer answer) =>
            Fields.Add(LayoutLikeForm && IsHalf(listed) ? answer with { Half = true } : answer);

        // A "show only when" rule decides as on the form; a broken rule shows the field (as FormEvaluator does).
        bool Shown(FieldDef field)
        {
            if (string.IsNullOrWhiteSpace(field.VisibleWhen)) return true;
            try { return Values.ToBool(Formula.Evaluate(field.VisibleWhen, new Scope(context))); }
            catch (Exception) { return true; }
        }

        string WorksheetCell(FieldDef cell) => Shown(cell) && context.GetValueOrDefault(cell.Key) is { } v && !Values.IsBlank(v)
            ? Ui.Display(v, cell.Type, cell.Format, cell.Decimals) : "";
        }
    }

    /// <summary>Print and memo pages: why the server's PDF could not be downloaded, shown instead of an error page.</summary>
    public string? PdfError { get; private set; }

    /// <summary>
    /// The server-made PDF download of the print and memo pages: only for people who may see the students
    /// (<paramref name="allowed"/>), rate limited, and a message (not an error page) when Edge fails.
    /// </summary>
    protected async Task<IActionResult> PdfDownloadAsync(bool allowed, string title, Func<Task<byte[]>> make)
    {
        if (!allowed)
        {
            PdfError = "The PDF shows the student details, which you cannot see. Use “Print” instead.";
            return Page();
        }
        using var lease = MemoModel.PdfLimit.AttemptAcquire(User.Email());
        if (!lease.IsAcquired)
        {
            PdfError = "Too many PDFs in a short time. Wait a minute and try again, or use “Print” instead.";
            return Page();
        }
        try
        {
            var pdf = await make();
            var name = PdfFileName.Make($"{Run.WorkflowName} - {Run.Id} - {title}".Replace("{", "(").Replace("}", ")"), new Dictionary<string, string>(), Run.Id);
            return File(pdf, "application/pdf", name);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or System.ComponentModel.Win32Exception or HttpRequestException or PdfSharp.PdfSharpException)
        {
            PdfError = "The PDF could not be made: " + ex.Message + " Use “Print” and choose “Save as PDF” instead.";
            return Page();
        }
    }

    /// <summary>The live help desk ticket (status and public replies), when the request opened one.</summary>
    public TicketView? Ticket { get; private set; }

    public virtual async Task<IActionResult> OnGetAsync([RunCode] int id, CancellationToken ct)
    {
        if (!await LoadAsync(id)) return NotFound();
        // Queue #163: an old link that used the number moves to the address with the code (only for someone who may open it).
        if (!string.Equals(RouteData.Values["id"] as string, Run.PublicId, StringComparison.OrdinalIgnoreCase))
            return Redirect(Run.Url + Request.QueryString);
        // A test request's ticket is pretend (queue #28), so the real help desk is never asked about it.
        if (Run.TicketId is long ticketId && !Run.IsTest)
            Ticket = await TicketView.LoadAsync(_freshservice, HttpContext.RequestServices.GetRequiredService<Microsoft.Extensions.Caching.Memory.IMemoryCache>(),
                HttpContext.RequestServices.GetRequiredService<TicketStatusNames>(), ticketId, ct);
        return Page();
    }

    public async Task<IActionResult> OnPostCommentAsync([RunCode] int id, string? body, string? visibility, CancellationToken ct)
    {
        var run = await _db.Runs.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct);
        if (run is null || !await _access.CanViewRunAsync(User, run, ct)) return NotFound();
        // Audit fix (Dec 7, 2026): only the requester and people working on it write in the discussion.
        var email = User.Email();
        if (!((email.Length > 0 && string.Equals(run.SubmitterEmail, email, StringComparison.OrdinalIgnoreCase)) || await _access.IsReviewerAsync(User, run, ct))) return NotFound();
        // Queue #71: private unless "public" is chosen; the requester's own messages are always public (RunService).
        Flash(await _runs.CommentAsync(run, User.Email(), User.DisplayName(), body, ct, isPrivate: visibility != "public"), "Message added.");
        return Redirect(run.Url + "#discussion");
    }

    public async Task<IActionResult> OnPostShareLinkAsync([RunCode] int id, string? to, string? note, CancellationToken ct)
    {
        var run = await _db.Runs.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct);
        if (run is null || !await _access.CanViewRunAsync(User, run, ct)) return NotFound();
        if (run.SubmitterEmail != User.Email() && !await _access.CanManageRunAsync(User, run, ct)) return NotFound();
        var domains = HttpContext.RequestServices.GetRequiredService<DomainPolicy>().Domains;
        Flash(await _runs.ShareLinkAsync(id, User.Email(), User.DisplayName(), to, note, domains, ct), "Link sent. They can now open this request.");
        return Back();
    }

    public async Task<IActionResult> OnPostWithdrawAsync([RunCode] int id, CancellationToken ct)
    {
        Flash(await _runs.WithdrawAsync(id, User.Email(), User.DisplayName(), ct), "Request withdrawn.");
        return Back();
    }

    public async Task<IActionResult> OnPostReturnTaskAsync([RunCode] int id, int taskId, string? comment, CancellationToken ct)
    {
        var belongs = await _db.ApprovalTasks.AsNoTracking().AnyAsync(t => t.Id == taskId && t.RunId == id, ct);
        var run = await _db.Runs.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct);
        if (!belongs || run is null || !await _access.CanViewRunAsync(User, run, ct)) return NotFound();
        Flash(await _runs.ReturnTaskAsync(taskId, User.Email(), User.DisplayName(), User.IsAdmin(), comment, ct), "Sent back. They have been told what to change.");
        return Back();
    }

    public async Task<IActionResult> OnPostForwardAsync([RunCode] int id, int taskId, string? to, string? note, CancellationToken ct)
    {
        var belongs = await _db.ApprovalTasks.AsNoTracking().AnyAsync(t => t.Id == taskId && t.RunId == id, ct);
        var run = await _db.Runs.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct);
        if (!belongs || run is null || !await _access.CanViewRunAsync(User, run, ct)) return NotFound();
        var canManage = await _access.CanManageRunAsync(User, run, ct);
        var domains = HttpContext.RequestServices.GetRequiredService<DomainPolicy>().Domains;
        Flash(await _runs.ForwardAsync(taskId, User.Email(), User.DisplayName(), User.IsAdmin(), canManage, to, note, domains, ct),
            $"Passed on. {(to ?? "").Trim()} has been told.");
        return Back();
    }

    public async Task<IActionResult> OnPostDecideAsync([RunCode] int id, int taskId, string? decision, string? comment, bool restart, CancellationToken ct)
    {
        // The task must belong to this request; RunService checks the assignee.
        var belongs = await _db.ApprovalTasks.AsNoTracking().AnyAsync(t => t.Id == taskId && t.RunId == id, ct);
        var run = await _db.Runs.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct);
        if (!belongs || run is null || !await _access.CanViewRunAsync(User, run, ct)) return NotFound();
        var action = decision switch { "approve" => ApprovalAction.Approve, "return" => ApprovalAction.Return, "reject" => ApprovalAction.Reject, _ => (ApprovalAction?)null };
        if (action is null) return BadRequest();
        var result = await _runs.DecideAsync(taskId, User.Email(), User.DisplayName(), User.IsAdmin(), action.Value, comment, ct, restart);
        Flash(result, action switch
        {
            ApprovalAction.Approve => "Approved. The request has moved on.",
            ApprovalAction.Return => "Sent back. The requester has been told what to change.",
            _ => "Rejected. The requester will see your decision.",
        });
        return Back();
    }

    public async Task<IActionResult> OnPostRetryPdfAsync([RunCode] int id, CancellationToken ct)
    {
        var run = await _db.Runs.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct);
        if (run is null || !User.IsAdmin() || !await _access.CanViewRunAsync(User, run, ct)) return NotFound();
        var ok = await HttpContext.RequestServices.GetRequiredService<PdfExportService>().RetryAsync(id, ct);
        if (ok) _audit.Record(User, "request.pdf-retried", $"{run.WorkflowName} #{run.Id}", "");
        await _db.SaveChangesAsync(ct);
        Flash(ok ? new SchoolFlow.Web.Services.ActionResult(true) : SchoolFlow.Web.Services.ActionResult.Fail("There is no failed PDF to save again."), "The PDF will be saved again within a minute. The request's history shows how it went.");
        return Back();
    }

    public async Task<IActionResult> OnPostRetryAsync([RunCode] int id, CancellationToken ct)
    {
        var run = await _db.Runs.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct);
        if (run is null || !await _access.CanManageRunAsync(User, run, ct)) return NotFound();
        _audit.Record(User, "request.retried", $"{run.WorkflowName} #{run.Id}", run.Error ?? "");
        await _db.SaveChangesAsync(ct);
        Flash(await _runs.RetryAsync(id, ct), "Retried.");
        return Back();
    }

    public async Task<IActionResult> OnPostCancelApprovedAsync([RunCode] int id, string? reason, CancellationToken ct)
    {
        var run = await _db.Runs.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct);
        var email = User.Email();
        if (run is null || !((run.SubmitterEmail == email && email.Length > 0) || await _access.CanManageRunAsync(User, run, ct))) return NotFound();
        Flash(await _runs.CancelAfterApprovalAsync(id, email, User.DisplayName(), reason, ct), "Request cancelled. Everyone who worked on it has been told.");
        return Back();
    }

    public async Task<IActionResult> OnPostLinkGroupAsync([RunCode] int id, string? other, CancellationToken ct)
    {
        if (await RunICanChangeAsync(id, ct) is null) return NotFound();
        if (!int.TryParse((other ?? "").Trim().TrimStart('#'), out var otherId) || otherId <= 0)
        {
            Flash(Services.ActionResult.Fail("Enter the other request's number, for example 412."), "");
            return Back();
        }
        // Review fix (PR #22): the other request must be one this person could link from its own page too
        // (theirs, or one they manage). Otherwise it reads as missing, so numbers and groups reveal nothing.
        if (otherId == id || await RunICanChangeAsync(otherId, ct) is null)
        {
            Flash(Services.ActionResult.Fail(otherId == id ? "Enter the number of a different request." : $"There is no request #{otherId} that you can link."), "");
            return Back();
        }
        Flash(await _runs.LinkGroupAsync(id, otherId, User.DisplayName(), ct), $"Linked with #{otherId}.");
        return Back();
    }

    public async Task<IActionResult> OnPostUnlinkGroupAsync([RunCode] int id, CancellationToken ct)
    {
        if (await RunICanChangeAsync(id, ct) is null) return NotFound();
        Flash(await _runs.UnlinkGroupAsync(id, User.DisplayName(), ct), "Taken out of the group.");
        return Back();
    }

    /// <summary>Queue #94: the request, if this person is its requester or manages it (else null → 404).</summary>
    private async Task<WorkflowRun?> RunICanChangeAsync(int id, CancellationToken ct)
    {
        var run = await _db.Runs.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct);
        var email = User.Email();
        if (run is null || run.IsTest) return null;
        return (run.SubmitterEmail == email && email.Length > 0) || await _access.CanManageRunAsync(User, run, ct) ? run : null;
    }

    public async Task<IActionResult> OnPostCancelAsync([RunCode] int id, CancellationToken ct)
    {
        var run = await _db.Runs.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct);
        if (run is null || !await _access.CanManageRunAsync(User, run, ct)) return NotFound();
        var result = await _runs.CancelAsync(id, User.DisplayName(), ct);
        if (result.Ok)
        {
            _audit.Record(User, "request.cancelled", $"{run.WorkflowName} #{run.Id}", $"Submitted by {run.SubmitterName}.");
            await _db.SaveChangesAsync(ct);
        }
        Flash(result, "Request cancelled.");
        return Back();
    }

    /// <summary>Back to this request, by the address it was opened with.</summary>
    private RedirectToPageResult Back() => RedirectToPage(new { id = RouteData.Values["id"] });

    private void Flash(Services.ActionResult result, string success)
    {
        TempData["Flash"] = result.Ok ? success : result.Error;
        TempData["FlashKind"] = result.Ok ? "ok" : "bad";
    }
}
