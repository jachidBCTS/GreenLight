using Microsoft.Extensions.Configuration;
using Microsoft.EntityFrameworkCore;
using SchoolFlow.Core.Freshservice;
using SchoolFlow.Web.Data;
using SchoolFlow.Web.Services;

namespace SchoolFlow.Tests;

public sealed partial class RunServiceTests
{
    // ---- retention -----------------------------------------------------------------------

    [Fact]
    public async Task Retention_DeletesFinishedRequestsAfterSevenYears_ButNeverOpenOnes_OrTheAuditLog()
    {
        var now = new DateTime(2034, 6, 1, 3, 0, 0, DateTimeKind.Utc);
        var oldDone = await SubmitTripAsync("Science");
        var oldWaiting = await SubmitTripAsync("Science");
        var recentDone = await SubmitTripAsync("Science");
        await DecideAsync(oldDone, "principal@example.org");
        await DecideAsync(recentDone, "principal@example.org");
        Directory.CreateDirectory(_uploads);
        var oldFile = Path.Combine(_uploads, "old.bin");
        var keptFile = Path.Combine(_uploads, "kept.bin");
        await File.WriteAllTextAsync(oldFile, "x");
        await File.WriteAllTextAsync(keptFile, "x");
        await using (var db = Db())
        {
            (await db.Runs.SingleAsync(r => r.Id == oldDone)).UpdatedAt = now.AddYears(-7).AddDays(-1);
            (await db.Runs.SingleAsync(r => r.Id == oldWaiting)).UpdatedAt = now.AddYears(-9);     // still waiting for approval
            (await db.Runs.SingleAsync(r => r.Id == recentDone)).UpdatedAt = now.AddYears(-7).AddDays(1);
            db.Attachments.Add(new Attachment { PublicId = "old", StoredName = "old.bin", FileName = "a.pdf", RunId = oldDone, OwnerEmail = "t@school.org", CreatedAt = now.AddYears(-8) });
            db.Attachments.Add(new Attachment { PublicId = "kept", StoredName = "kept.bin", FileName = "b.pdf", RunId = recentDone, OwnerEmail = "t@school.org", CreatedAt = now.AddYears(-8) });
            db.RunComments.Add(new RunComment { RunId = oldDone, AuthorEmail = "t@school.org", AuthorName = "T", Body = "old", CreatedAt = now.AddYears(-8) });
            foreach (var n in await db.Notifications.ToListAsync()) n.CreatedAt = now.AddYears(-8);
            db.Notifications.Add(new Notification { UserEmail = "t@school.org", Title = "Recent", CreatedAt = now.AddDays(-3) });
            db.FormDrafts.Add(new FormDraft { WorkflowId = 4, OwnerEmail = "t@school.org", CreatedAt = now.AddYears(-8), UpdatedAt = now.AddYears(-8) });
            db.FormDrafts.Add(new FormDraft { WorkflowId = 4, OwnerEmail = "t@school.org", CreatedAt = now.AddYears(-8), UpdatedAt = now.AddDays(-1) });
            db.AuditEntries.Add(new AuditEntry { At = now.AddYears(-30), Action = "role.changed", Target = "Someone" });
            await db.SaveChangesAsync();
        }
        RetentionService Retention(AppDbContext db, string? years = null) => new(db, Files(db),
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Retention:Years"] = years }).Build());

        await using (var db = Db())
        {
            Assert.Equal(7, Retention(db).Years);                                   // the default is the owner's policy
            Assert.False((await Retention(db, "0").PurgeAsync(now, default)).Any);  // 0 = keep everything
            Assert.Equal(3, await db.Runs.CountAsync());

            var result = await Retention(db).PurgeAsync(now, default);
            Assert.Equal((1, 1, 1), (result.Requests, result.Files, result.Drafts));
            Assert.True(result.Notifications > 0);
        }
        await using (var db = Db())
        {
            Assert.Equal(new[] { oldWaiting, recentDone }, await db.Runs.OrderBy(r => r.Id).Select(r => r.Id).ToArrayAsync());
            Assert.Equal(0, await db.RunEvents.CountAsync(e => e.RunId == oldDone));
            Assert.Equal(0, await db.ApprovalTasks.CountAsync(t => t.RunId == oldDone));
            Assert.Equal(0, await db.RunComments.CountAsync());
            Assert.True(await db.RunEvents.AnyAsync(e => e.RunId == recentDone));
            Assert.True(await db.ApprovalTasks.AnyAsync(t => t.RunId == oldWaiting && t.Status == ApprovalStatus.Pending));
            Assert.Equal("kept", (await db.Attachments.SingleAsync()).PublicId);
            Assert.False(File.Exists(oldFile));
            Assert.True(File.Exists(keptFile));
            Assert.Equal("Recent", (await db.Notifications.SingleAsync()).Title);
            Assert.Equal(1, await db.FormDrafts.CountAsync());

            var audit = await db.AuditEntries.OrderBy(a => a.At).ToListAsync();
            Assert.Equal(new[] { "role.changed", "retention.purged" }, audit.Select(a => a.Action).ToArray());   // 30-year-old entry is still there
            Assert.Contains("Deleted 1 request(s) and 1 file(s)", audit[1].Detail);

            Assert.False((await Retention(db).PurgeAsync(now, default)).Any);       // nothing left to do, and no empty audit entry
            Assert.Equal(2, await db.AuditEntries.CountAsync());
        }
    }

    [Fact]
    public async Task ReadNotifications_AreRemovedSevenDaysAfterBeingRead()
    {
        // Queue #74: unread ones and ones whose email has not gone out yet stay.
        var now = new DateTime(2027, 3, 1, 3, 0, 0, DateTimeKind.Utc);
        await using (var db = Db())
        {
            db.Notifications.RemoveRange(db.Notifications);
            db.Notifications.AddRange(
                new Notification { UserEmail = "t@school.org", Title = "Read long ago", CreatedAt = now.AddDays(-30), ReadAt = now.AddDays(-8) },
                new Notification { UserEmail = "t@school.org", Title = "Read lately", CreatedAt = now.AddDays(-30), ReadAt = now.AddDays(-6) },
                new Notification { UserEmail = "t@school.org", Title = "Never read", CreatedAt = now.AddDays(-60) },
                new Notification { UserEmail = "t@school.org", Title = "Held for the summary", CreatedAt = now.AddDays(-30), ReadAt = now.AddDays(-9), EmailStatus = EmailStatus.Held });
            db.WebhookLogs.AddRange(new WebhookLog { At = now.AddDays(-31), Summary = "old" }, new WebhookLog { At = now.AddDays(-29), Summary = "recent" });   // queue #144
            await db.SaveChangesAsync();
        }
        await using (var db = Db())
        {
            var result = await new RetentionService(db, Files(db), Config).PurgeAsync(now, default);
            Assert.Equal(1, result.ReadNotifications);
            Assert.Equal(new[] { "Held for the summary", "Never read", "Read lately" },
                (await db.Notifications.Select(n => n.Title).ToListAsync()).OrderBy(t => t));
            Assert.Equal(new[] { "recent" }, await db.WebhookLogs.Select(l => l.Summary).ToListAsync());
        }
    }

    // ---- export --------------------------------------------------------------------------

    [Fact]
    public async Task Export_HasOneColumnPerAnswer_AndCannotSmuggleSpreadsheetFormulas()
    {
        await using (var db = Db())
        {
            var workflow = await db.Workflows.SingleAsync(w => w.Name == "Technology Purchase Request");
            var input = PurchaseInput(300);
            input["title"] = "=HYPERLINK(\"http://evil\",\"click\")";
            input["justification"] = "He said \"yes\",\nthen left";
            Assert.NotNull((await Service(db).SubmitFormAsync(workflow, input, "t@school.org", "T Teacher", default)).RunId);
        }
        await SubmitTripAsync("Science");
        await using var read = Db();
        var exported = await read.Runs.AsNoTracking().OrderBy(r => r.Id).ToListAsync();
        await new DefinitionStore().FillAsync(read, exported);
        var csv = RequestExport.ToCsv(exported);
        var header = csv.Split('\n')[0];
        Assert.StartsWith("\"Request #\",\"Form\",\"Status\",\"Submitted by\",\"Email\",\"Department\"", header);
        Assert.Contains("\"What do you need?\"", header);              // a purchase question
        Assert.Contains("\"Where are you going?\"", header);           // a trip question, in the same file
        Assert.DoesNotContain("\"Items\",", header);                   // section headings are not answers
        Assert.Contains("\"'=HYPERLINK(\"\"http://evil\"\",\"\"click\"\")\"", csv);   // neutralised and quoted
        Assert.Contains("\"He said \"\"yes\"\",\nthen left\"", csv);
        Assert.Contains("\"Projector | Hardware | 1 | 300 | 300\"", csv);  // table rows flattened, numbers left as numbers
        Assert.Contains("\"Science Museum\"", csv);

        Assert.Equal("\"-5\"", RequestExport.Cell("-5"));               // a real negative number is not text
        Assert.Equal("\"'-5 apples\"", RequestExport.Cell("-5 apples"));
        Assert.Equal("\"'@SUM(A1)\"", RequestExport.Cell("@SUM(A1)"));
        Assert.Equal("\"\"", RequestExport.Cell(null));
    }

    // ---- attachments ----------------------------------------------------------------------

    private static readonly byte[] Pdf = "%PDF-1.7 pretend quote"u8.ToArray();

    private static Microsoft.AspNetCore.Http.IFormFile Upload(string name, byte[] content) =>
        new Microsoft.AspNetCore.Http.FormFile(new MemoryStream(content), 0, content.Length, "file", name);

    [Fact]
    public async Task Upload_StoresTheFileUnderARandomName_InsideTheUploadsFolder()
    {
        await using var db = Db();
        var result = await Files(db).SaveAsync(Upload("..\\..\\web.config\\Quote: \"final\".pdf", Pdf), 1, "t@school.org", default);
        Assert.Null(result.Error);
        var saved = result.Attachment!;
        Assert.Equal("Quote final.pdf", saved.FileName);                    // path parts and awkward characters removed
        Assert.Equal("application/pdf", saved.ContentType);
        Assert.Matches("^[0-9a-f]{32}\\.bin$", saved.StoredName);            // nothing of the uploaded name reaches the disk
        Assert.Equal(new[] { saved.StoredName }, Directory.GetFiles(_uploads).Select(Path.GetFileName).ToArray());
        Assert.Equal(Pdf, await File.ReadAllBytesAsync(Path.Combine(_uploads, saved.StoredName)));
        Assert.Null(saved.RunId);
    }

    [Theory]
    [InlineData("virus.exe", "MZ-program", "cannot be uploaded")]
    [InlineData("page.html", "<script>", "cannot be uploaded")]
    [InlineData("noextension", "%PDF-1.7", "cannot be uploaded")]
    [InlineData("renamed.pdf", "MZ this is really a program", "does not look like a real PDF")]
    [InlineData("renamed.png", "%PDF-1.7", "does not look like a real PNG")]
    [InlineData("notes.txt", "MZ\0\0binary", "does not look like a real TXT")]
    [InlineData("empty.pdf", "", "empty")]
    public async Task Upload_RejectsDangerousOrMislabelledFiles_AndLeavesNothingOnDisk(string name, string content, string expected)
    {
        await using var db = Db();
        var result = await Files(db).SaveAsync(Upload(name, System.Text.Encoding.Latin1.GetBytes(content)), 1, "t@school.org", default);
        Assert.Null(result.Attachment);
        Assert.Contains(expected, result.Error);
        Assert.Equal(0, await db.Attachments.CountAsync());
        Assert.True(!Directory.Exists(_uploads) || Directory.GetFiles(_uploads).Length == 0);
    }

    [Fact]
    public async Task Upload_EnforcesTheSizeLimit()
    {
        await using var db = Db();
        var big = new byte[1024 * 1024 + 1];
        Pdf.CopyTo(big, 0);
        var result = await Files(db).SaveAsync(Upload("big.pdf", big), 1, "t@school.org", default);
        Assert.Contains("larger than the 1 MB limit", result.Error);
    }

    [Fact]
    public async Task SubmittedFiles_BelongToTheRequest_GoToTheTicket_AndCannotBeReusedOrDeleted()
    {
        int repairId;
        string fileId;
        await using (var db = Db())
        {
            repairId = (await db.Workflows.SingleAsync(w => w.Name == "Device Repair Request")).Id;
            fileId = (await Files(db).SaveAsync(Upload("crack.pdf", Pdf), repairId, "t@school.org", default)).Attachment!.PublicId;
        }
        Dictionary<string, object?> Input(string id) => new()
        {
            ["device_other"] = "Laptop 7", ["problem"] = "Cracked screen",
            ["photos"] = new List<object?> { new Dictionary<string, object?> { ["id"] = id, ["name"] = "spoofed-name.exe", ["size"] = 1m } },
        };

        // Someone else cannot attach a file they did not upload, even knowing its ID.
        await using (var db = Db())
        {
            var workflow = await db.Workflows.SingleAsync(w => w.Id == repairId);
            var (form, runId) = await Service(db).SubmitFormAsync(workflow, Input(fileId), "other@school.org", "Other", default);
            Assert.Null(runId);
            Assert.Contains("could not be found", form.Fields["photos"].Errors.Single());
        }

        int run;
        await using (var db = Db())
        {
            var workflow = await db.Workflows.SingleAsync(w => w.Id == repairId);
            var (form, runId) = await Service(db).SubmitFormAsync(workflow, Input(fileId), "t@school.org", "T Teacher", default);
            Assert.True(form.IsValid, string.Join(" | ", form.Fields.SelectMany(f => f.Value.Errors)));
            run = runId!.Value;
        }
        await using (var db = Db())
        {
            Assert.Equal(run, (await db.Attachments.SingleAsync()).RunId);
            var (ticketId, files) = ((long, IReadOnlyList<TicketFile>))_freshservice.Calls.Single(c => c.Action == "attach_files").Payload;
            Assert.Equal(90001, ticketId);
            Assert.Equal("crack.pdf", files.Single().Name);                  // the server's name, not the browser's
            Assert.Equal(Pdf, files.Single().Content);
            Assert.Contains(await db.RunEvents.ToListAsync(), e => e.Message.Contains("Attached 1 file to ticket #90001: crack.pdf"));
            Assert.Contains("\"attachments\":[{", (await db.Runs.SingleAsync()).ContextJson);

            // Part of the request's record now: the uploader can no longer delete it, and it cannot ride on a second request.
            Assert.False(await Files(db).DeletePendingAsync(fileId, "t@school.org", default));
            var workflow = await db.Workflows.SingleAsync(w => w.Id == repairId);
            var (again, second) = await Service(db).SubmitFormAsync(workflow, Input(fileId), "t@school.org", "T Teacher", default);
            Assert.Null(second);
            Assert.Contains("could not be found", again.Fields["photos"].Errors.Single());
        }
    }

    [Fact]
    public async Task AbandonedUploads_AreCleanedUp_ButNotOnesInADraftOrARequest()
    {
        await using var db = Db();
        var files = Files(db);
        var old = DateTime.UtcNow.AddDays(-40);
        async Task<Attachment> Add(string name, DateTime created, int? runId = null)
        {
            var a = (await files.SaveAsync(Upload(name, Pdf), 1, "t@school.org", default)).Attachment!;
            a.CreatedAt = created;
            a.RunId = runId;
            return a;
        }
        var abandoned = await Add("abandoned.pdf", old);
        var inDraft = await Add("in-draft.pdf", old);
        var submitted = await Add("submitted.pdf", old, runId: 7);
        var recent = await Add("recent.pdf", DateTime.UtcNow.AddDays(-2));
        db.FormDrafts.Add(new FormDraft { WorkflowId = 1, OwnerEmail = "t@school.org", ValuesJson = $"{{\"photos\":[{{\"id\":\"{inDraft.PublicId}\"}}]}}", CreatedAt = old, UpdatedAt = old });
        await db.SaveChangesAsync();

        Assert.Equal(1, await files.RemoveAbandonedAsync(AttachmentService.KeepUnsubmittedFor, DateTime.UtcNow, default));
        var left = await db.Attachments.AsNoTracking().Select(a => a.FileName).OrderBy(n => n).ToListAsync();
        Assert.Equal(new[] { "in-draft.pdf", "recent.pdf", "submitted.pdf" }, left.ToArray());
        Assert.False(File.Exists(Path.Combine(_uploads, abandoned.StoredName)));
        Assert.True(File.Exists(Path.Combine(_uploads, submitted.StoredName)));
        Assert.Equal(3, Directory.GetFiles(_uploads).Length);
    }

    [Fact]
    public async Task AbandonedUploads_BehindManyKeptByDrafts_AreStillCleanedUp()
    {
        // Queue #106: 500 uploads kept by a draft used to fill every pass, so later ones were never looked at.
        await using var db = Db();
        var files = Files(db);
        var old = DateTime.UtcNow.AddDays(-40);
        var kept = Enumerable.Range(0, 500).Select(i => new Attachment
        {
            PublicId = $"kept{i:D4}", StoredName = $"kept{i:D4}", FileName = "kept.pdf", ContentType = "application/pdf",
            OwnerEmail = "other@school.org", WorkflowId = 1, CreatedAt = old,
        }).ToList();
        db.Attachments.AddRange(kept);
        db.FormDrafts.Add(new FormDraft { WorkflowId = 1, OwnerEmail = "other@school.org", ValuesJson = string.Join(",", kept.Select(k => k.PublicId)), CreatedAt = old, UpdatedAt = old });
        await db.SaveChangesAsync();
        var abandoned = (await files.SaveAsync(Upload("abandoned.pdf", Pdf), 1, "t@school.org", default)).Attachment!;
        abandoned.CreatedAt = old;
        await db.SaveChangesAsync();

        Assert.Equal(1, await files.RemoveAbandonedAsync(AttachmentService.KeepUnsubmittedFor, DateTime.UtcNow, default));
        Assert.False(await db.Attachments.AnyAsync(a => a.Id == abandoned.Id));
        Assert.False(File.Exists(Path.Combine(_uploads, abandoned.StoredName)));
        Assert.Equal(500, await db.Attachments.CountAsync());
    }

    [Fact]
    public async Task MissingFileOnDisk_IsReported_NotThrown()
    {
        await using var db = Db();
        var files = Files(db);
        var saved = (await files.SaveAsync(Upload("gone.pdf", Pdf), 1, "t@school.org", default)).Attachment!;
        File.Delete(Path.Combine(_uploads, saved.StoredName)); // e.g. quarantined by antivirus
        Assert.Null(await files.OpenAsync(saved.PublicId, default));
        Assert.Null(await files.ReadAsync(saved.PublicId));
        Assert.Null(await files.OpenAsync("no-such-id", default));
    }

    [Theory]
    [InlineData("INC-123", 123L)]
    [InlineData("SR-45", 45L)]
    [InlineData("77", 77L)]
    [InlineData("", null)]
    [InlineData("abc", null)]
    public void ParseTicketId_HandlesDisplayIds(string input, long? expected) =>
        Assert.Equal(expected, RunService.ParseTicketId(input));
}
