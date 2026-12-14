using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using SchoolFlow.Core;
using SchoolFlow.Core.Expressions;
using SchoolFlow.Core.Workflows;
using SchoolFlow.Web.Data;
using SchoolFlow.Web.Services;

namespace SchoolFlow.Tests;

public sealed partial class RunServiceTests
{
    // ---- Dec 2 batch: board memos (#58, #59) ----

    private static WorkflowDefinition MemoWorkflow(string reviewers = "", string? folder = null) => new()
    {
        Form =
        {
            SavePdfFolder = folder,
            Fields =
            {
                new FieldDef { Key = "student", Label = "Student", Type = FieldTypes.Student, Required = true },
                new FieldDef { Key = "school", Label = "School", Type = FieldTypes.Text, Required = true },
                new FieldDef { Key = "start", Label = "Began", Type = FieldTypes.Date, Required = true },
                new FieldDef { Key = "rate", Label = "Rate", Type = FieldTypes.Currency, Required = true },
            },
        },
        Flow =
        {
            Nodes =
            {
                new NodeDef { Id = "start", Type = NodeTypes.Start },
                new NodeDef { Id = "ok", Type = NodeTypes.Approval, Label = "Assistant Superintendent", Config = { ["approvers"] = "boss@school.org" } },
                new NodeDef
                {
                    Id = "memo", Type = NodeTypes.Memo, Label = "Board memo", Config = { ["reviewers"] = reviewers },
                    Memo = new MemoDef
                    {
                        Re = "Home Instruction Request for {{INITIALS(student)}} – {{school}}", ApprovedBy = "ok",
                        Paragraphs =
                        {
                            new MemoParagraph { Text = "For a {{school}} student, {{INITIALS(student)}}, which began {{TEXT(start, \"MMMM d, yyyy\")}}, at {{TEXT(rate, \"C2\")}}." },
                            new MemoParagraph { Text = "Over the usual rate.", When = "rate > 100" },
                        },
                    },
                },
                new NodeDef { Id = "end", Type = NodeTypes.End },
            },
            Edges = { new EdgeDef { From = "start", To = "ok" }, new EdgeDef { From = "ok", Port = "approved", To = "memo" }, new EdgeDef { From = "memo", To = "end" } },
        },
    };

    private async Task<int> SubmitMemoRequestAsync(Workflow workflow, StaffLookup? staff = null)
    {
        await using var db = Db();
        if (!await db.Users.AnyAsync(u => u.Email == "nurse@school.org"))
        {
            db.Users.Add(new AppUser { Email = "nurse@school.org", Name = "N Nurse", StudentAccess = true, LastSeenAt = DateTime.UtcNow });
            db.Users.Add(new AppUser { Email = "boss@school.org", Name = "Andrea Boss", LastSeenAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }
        var (form, runId) = await Service(db, staff: staff).SubmitFormAsync(workflow, new Dictionary<string, object?>
        {
            ["student"] = new Dictionary<string, object?> { ["id"] = "20451" }, ["school"] = "BCA", ["start"] = "2026-11-23", ["rate"] = 97,
        }, "nurse@school.org", "N Nurse", default);
        Assert.True(form.IsValid, string.Join(" | ", form.Fields.SelectMany(f => f.Value.Errors)));
        await DecideAsync(runId!.Value, "boss@school.org", staff: staff);
        return runId.Value;
    }

    private sealed class OneStaffList : IStaffDirectory
    {
        public bool IsConfigured => true;
        public Task<IReadOnlyList<StaffMember>> FindByEmailAsync(string email, CancellationToken ct) => Task.FromResult<IReadOnlyList<StaffMember>>(
            email == "boss@school.org" ? new[] { new StaffMember("1", "Pat", "Lee", "Assistant Superintendent", "", "", "", email) } : Array.Empty<StaffMember>());
        public Task<IReadOnlyList<StaffMember>> SearchAsync(IReadOnlyList<string> words, int max, CancellationToken ct) => Task.FromResult<IReadOnlyList<StaffMember>>(Array.Empty<StaffMember>());
        public Task<string> TestAsync(CancellationToken ct) => Task.FromResult("ok");
    }

    [Fact]
    public async Task MakeMemo_ToAndFromLines_ComeFromTheStaffList()
    {
        // Queue #65: TO from the staff list (name and title); FROM is not on the list, so the Greenlight name is used.
        var def = MemoWorkflow();
        var memoDef = def.Flow.Nodes.Single(n => n.Id == "memo").Memo!;
        memoDef.ToPeople = "boss@school.org";
        memoDef.FromPeople = "{{submitter.email}}";
        memoDef.From = "Typed, not used";
        Assert.DoesNotContain(DefinitionValidator.Validate(def), i => i.IsError);
        Assert.Contains(DefinitionValidator.Validate(def), i => i.Severity == "warning" && i.Message.Contains("FROM line has both"));
        var staff = new StaffLookup(new OneStaffList(), new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions()), NullLogger<StaffLookup>.Instance);
        var runId = await SubmitMemoRequestAsync(await AddWorkflowAsync(def, "Home Instruction staff lines"), staff);
        await using var db = Db();
        var memo = System.Text.Json.JsonSerializer.Deserialize<FrozenMemo>((await db.RunMemos.SingleAsync(m => m.RunId == runId)).ContentJson, Json.Options)!;
        Assert.Equal("Pat Lee, Assistant Superintendent", Memos.Show(memo.Header.Single(l => l.Label == "TO:").Parts, _ => ""));
        Assert.Equal("N Nurse", Memos.Show(memo.Header.Single(l => l.Label == "FROM:").Parts, _ => ""));
        Assert.Equal(new[] { "TO:", "FROM:", "DATE:", "RE:" }, memo.Header.Select(l => l.Label));
    }

    private static WorkflowDefinition MemoBeforeApproval()
    {
        // Queue #66: start → memo → approval (the memo's approved line names it) → end.
        var def = MemoWorkflow(folder: @"\\server\board");
        def.Flow.Edges.Clear();
        def.Flow.Edges.AddRange(new[] { new EdgeDef { From = "start", To = "memo" }, new EdgeDef { From = "memo", To = "ok" }, new EdgeDef { From = "ok", Port = "approved", To = "end" } });
        return def;
    }

    private async Task<int> SubmitMemoFirstAsync(Workflow workflow)
    {
        await using var db = Db();
        if (!await db.Users.AnyAsync(u => u.Email == "nurse@school.org"))
        {
            db.Users.Add(new AppUser { Email = "nurse@school.org", Name = "N Nurse", StudentAccess = true, LastSeenAt = DateTime.UtcNow });
            db.Users.Add(new AppUser { Email = "boss@school.org", Name = "Andrea Boss", LastSeenAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }
        var (form, runId) = await Service(db).SubmitFormAsync(workflow, new Dictionary<string, object?>
        {
            ["student"] = new Dictionary<string, object?> { ["id"] = "20451" }, ["school"] = "BCA", ["start"] = "2026-11-23", ["rate"] = 97,
        }, "nurse@school.org", "N Nurse", default);
        Assert.True(form.IsValid);
        return runId!.Value;
    }

    [Fact]
    public async Task MakeMemo_BeforeItsApproval_FillsTheLineInWhenApproved_AndSavesThePdfThen()
    {
        var def = MemoBeforeApproval();
        Assert.DoesNotContain(DefinitionValidator.Validate(def), i => i.IsError);
        var runId = await SubmitMemoFirstAsync(await AddWorkflowAsync(def, "Memo first"));
        await using (var db = Db())
        {
            var memo = System.Text.Json.JsonSerializer.Deserialize<FrozenMemo>((await db.RunMemos.SingleAsync(m => m.RunId == runId)).ContentJson, Json.Options)!;
            Assert.True(Memos.WaitsForApproval(memo));
            Assert.False(await db.PdfExports.AnyAsync(x => x.RunId == runId && x.MemoId != null));   // not saved before the approval
        }
        await DecideAsync(runId, "boss@school.org");
        await using (var db = Db())
        {
            Assert.Equal(RunStatus.Completed, (await db.Runs.SingleAsync(r => r.Id == runId)).Status);
            var memo = System.Text.Json.JsonSerializer.Deserialize<FrozenMemo>((await db.RunMemos.SingleAsync(m => m.RunId == runId)).ContentJson, Json.Options)!;
            Assert.Equal(("boss@school.org", "Andrea Boss"), (memo.Approved!.Email, memo.Approved.Name));
            Assert.Equal(1, await db.PdfExports.CountAsync(x => x.RunId == runId && x.MemoId != null));
            Assert.Contains(await db.RunEvents.Where(e => e.RunId == runId).Select(e => e.Message).ToListAsync(), m => m.Contains("line was filled in (Andrea Boss)"));
        }
    }

    [Fact]
    public async Task MakeMemo_BeforeItsApproval_Rejected_SavesNoMemoPdf()
    {
        var runId = await SubmitMemoFirstAsync(await AddWorkflowAsync(MemoBeforeApproval(), "Memo first, rejected"));
        await DecideAsync(runId, "boss@school.org", approved: false);
        await using var db = Db();
        Assert.Equal(RunStatus.Rejected, (await db.Runs.SingleAsync(r => r.Id == runId)).Status);
        Assert.False(await db.PdfExports.AnyAsync(x => x.RunId == runId && x.MemoId != null));
        Assert.True(Memos.WaitsForApproval(System.Text.Json.JsonSerializer.Deserialize<FrozenMemo>((await db.RunMemos.SingleAsync(m => m.RunId == runId)).ContentJson, Json.Options)!));
    }

    [Fact]
    public async Task PrivateMessage_IsNotEmailedToTheRequester_AndTheRequesterCannotPostOne()
    {
        // Queue #71.
        var runId = await SubmitMemoFirstAsync(await AddWorkflowAsync(MemoBeforeApproval(), "Private messages"));
        await using var db = Db();
        var run = await db.Runs.SingleAsync(r => r.Id == runId);
        var before = await db.Notifications.CountAsync(n => n.UserEmail == "nurse@school.org");
        Assert.True((await Service(db).CommentAsync(run, "boss@school.org", "Andrea Boss", "Only for approvers", default, isPrivate: true)).Ok);
        Assert.Equal(before, await db.Notifications.CountAsync(n => n.UserEmail == "nurse@school.org"));
        Assert.True((await Service(db).CommentAsync(run, "boss@school.org", "Andrea Boss", "For everyone", default, isPrivate: false)).Ok);
        Assert.Equal(before + 1, await db.Notifications.CountAsync(n => n.UserEmail == "nurse@school.org"));
        Assert.True((await Service(db).CommentAsync(run, "nurse@school.org", "N Nurse", "Thanks", default, isPrivate: true)).Ok);
        Assert.Equal(new[] { true, false, false }, await db.RunComments.Where(c => c.RunId == runId).OrderBy(c => c.Id).Select(c => c.Private).ToListAsync());

        // #118: someone who only wrote earlier (no longer asked on the request) is not emailed private messages,
        // because they cannot read them on the page; public ones still reach them.
        db.RunComments.Add(new RunComment { RunId = runId, AuthorEmail = "former@school.org", AuthorName = "Former Helper", Body = "Earlier", CreatedAt = DateTime.UtcNow });
        await db.SaveChangesAsync();
        Assert.True((await Service(db).CommentAsync(run, "boss@school.org", "Andrea Boss", "Approvers only again", default, isPrivate: true)).Ok);
        Assert.Equal(0, await db.Notifications.CountAsync(n => n.UserEmail == "former@school.org"));
        Assert.True((await Service(db).CommentAsync(run, "boss@school.org", "Andrea Boss", "Everyone again", default, isPrivate: false)).Ok);
        Assert.Equal(1, await db.Notifications.CountAsync(n => n.UserEmail == "former@school.org"));
    }

    [Fact]
    public async Task MakeMemo_FillsInTheMemo_KeepsNoStudentDetails_AndSavesItsPdf()
    {
        var def = MemoWorkflow(folder: @"\\server\board");
        Assert.DoesNotContain(DefinitionValidator.Validate(def), i => i.IsError);
        var runId = await SubmitMemoRequestAsync(await AddWorkflowAsync(def, "Home Instruction"));
        await using var db = Db();
        Assert.Equal(RunStatus.Completed, (await db.Runs.SingleAsync(r => r.Id == runId)).Status);
        var row = await db.RunMemos.SingleAsync(m => m.RunId == runId);
        Assert.Equal((RunMemoStatus.Final, "Board memo"), (row.Status, row.Title));
        foreach (var detail in new[] { "Okafor", "Maya", "M.O." }) Assert.DoesNotContain(detail, row.ContentJson);
        var memo = System.Text.Json.JsonSerializer.Deserialize<FrozenMemo>(row.ContentJson, Json.Options)!;
        var initials = Values.ToText(Formula.Evaluate("INITIALS(student)", new Scope(new Dictionary<string, object?> { ["student"] = new Dictionary<string, object?> { ["first"] = "Maya", ["last"] = "Okafor" } })));
        Assert.Equal("For a BCA student, M.O., which began November 23, 2026, at $97.00.", Memos.Show(memo.Paragraphs.Single(), _ => initials));
        Assert.Equal(("boss@school.org", "Andrea Boss"), (memo.Approved!.Email, memo.Approved.Name));
        Assert.Equal(DateTime.Today, memo.Approved.At!.Value.Date);
        // The request's printout and the memo both go to the folder.
        var exports = await db.PdfExports.Where(x => x.RunId == runId).OrderBy(x => x.Id).ToListAsync();
        Assert.Equal(2, exports.Count);
        Assert.Equal(row.Id, exports.Single(x => x.MemoId is not null).MemoId);
        Assert.EndsWith(" - Board memo.pdf", exports.Single(x => x.MemoId is not null).FileName);
    }

    [Fact]
    public async Task MemoReview_LetsTheReviewerFixTheWording_ThenMakesItFinal()
    {
        var runId = await SubmitMemoRequestAsync(await AddWorkflowAsync(MemoWorkflow(reviewers: "rev@school.org"), "Home Instruction reviewed"));
        await using (var db = Db())
        {
            Assert.Equal(RunStatus.WaitingTask, (await db.Runs.SingleAsync(r => r.Id == runId)).Status);
            Assert.Equal(RunMemoStatus.Draft, (await db.RunMemos.SingleAsync(m => m.RunId == runId)).Status);
        }
        // A placeholder the memo did not have is refused; the reviewer's wording is kept.
        var (_, refused) = await DoTaskAsync(runId, "rev@school.org", new Dictionary<string, object?> { ["_memo"] = new List<object?> { "For {{student.name}}." } });
        Assert.False(refused.Ok);
        Assert.Contains("was not in the memo", refused.Error);
        var (_, done) = await DoTaskAsync(runId, "rev@school.org", new Dictionary<string, object?>
        {
            ["_memo"] = new List<object?> { "Home instruction for {{INITIALS(student)}} at BCA.", "Thank you," },
        });
        Assert.True(done.Ok, done.Error);
        await using var check = Db();
        Assert.Equal(RunStatus.Completed, (await check.Runs.SingleAsync(r => r.Id == runId)).Status);
        var row = await check.RunMemos.SingleAsync(m => m.RunId == runId);
        Assert.Equal((RunMemoStatus.Final, "rev@school.org"), (row.Status, row.ReviewedBy));
        var memo = System.Text.Json.JsonSerializer.Deserialize<FrozenMemo>(row.ContentJson, Json.Options)!;
        Assert.False(memo.Draft);
        Assert.Equal(new[] { "Home instruction for M.O. at BCA.", "Thank you," }, memo.Paragraphs.Select(p => Memos.Show(p, _ => "M.O.")));
        Assert.Contains(await check.RunEvents.Where(e => e.RunId == runId).Select(e => e.Message).ToListAsync(), m => m.Contains("memo made final by"));
    }
}
