using Microsoft.Extensions.Configuration;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using SchoolFlow.Core;
using SchoolFlow.Core.Expressions;
using SchoolFlow.Core.Forms;
using SchoolFlow.Core.Freshservice;
using SchoolFlow.Core.Workflows;
using SchoolFlow.Web.Data;
using SchoolFlow.Web.Services;

namespace SchoolFlow.Tests;

public sealed partial class RunServiceTests
{
    // ---- approval chains, departments, notifications ---------------------------------

    private static Dictionary<string, object?> TripInput(string department, int departmentId, object? chain) => new()
    {
        ["destination"] = "Science Museum",
        ["department"] = new Dictionary<string, object?> { ["id"] = (decimal)departmentId, ["name"] = department },
        ["trip_date"] = DateTime.Today.AddDays(60).ToString("yyyy-MM-dd"),
        ["students"] = 40m, ["chaperones"] = 4m, ["cost_per_student"] = 12m, ["purpose"] = "Unit on energy",
        ["approvers"] = chain,
    };

    private async Task<int> SubmitTripAsync(string department, object? chain = null, string email = "t@school.org")
    {
        await using var db = Db();
        var workflow = await db.Workflows.SingleAsync(w => w.Name == "Field Trip Request");
        var dept = await db.Departments.SingleAsync(d => d.Name == department);
        var (form, runId) = await Service(db).SubmitFormAsync(workflow, TripInput(department, dept.Id, chain), email, "T Teacher", default);
        Assert.True(form.IsValid, string.Join(" | ", form.Fields.SelectMany(f => f.Value.Errors.Select(e => f.Key + ": " + e))));
        return runId!.Value;
    }

    private async Task DecideAsync(int runId, string email, bool approved = true, bool admin = false, bool expectOk = true, StaffLookup? staff = null)
    {
        await using var db = Db();
        var task = await db.ApprovalTasks.SingleAsync(t => t.RunId == runId && t.Status == ApprovalStatus.Pending);
        var result = await Service(db, staff: staff).DecideAsync(task.Id, email, email, admin, approved, null, default);
        Assert.Equal(expectOk, result.Ok);
    }

    [Fact]
    public async Task Chain_RunsSubmitterSteps_ThenDepartment_AndNotifiesEachStage()
    {
        var chain = new Dictionary<string, object?>
        {
            ["steps"] = new List<object?>
            {
                new Dictionary<string, object?> { ["name"] = "Team leader", ["approvers"] = new List<object?> { "lead@school.org" } },
                new Dictionary<string, object?> { ["name"] = "Nurse", ["approvers"] = new List<object?> { "optout@school.org" } },
            },
        };
        var runId = await SubmitTripAsync("Science", chain);
        await using (var db = Db())
        {
            var run = await db.Runs.SingleAsync(r => r.Id == runId);
            Assert.Equal("Science", run.DepartmentName);
            var task = await db.ApprovalTasks.SingleAsync();
            Assert.Equal("Team leader", task.Title);
            Assert.Equal("Step 1 of 3", task.Position);
            Assert.Contains("Science Museum", task.Instructions);
            var note = await db.Notifications.SingleAsync();
            Assert.Equal("lead@school.org", note.UserEmail);
            Assert.StartsWith("Approval needed: Field Trip Request", note.Title);
            Assert.Equal($"/Requests/Detail/{runId}", note.Link);
            Assert.Equal(EmailStatus.Pending, note.EmailStatus);
            // The email's look (queue #35): tag, the request's details, the step, its instructions, an action button.
            var card = EmailCard.FromJson(note.Email)!;
            Assert.Equal("Approval needed", card.Tag);
            Assert.Equal("Review and decide", card.Button);
            Assert.Contains(card.Rows, r => r.Label == "Request" && r.Value == $"Field Trip Request #{runId}");
            Assert.Contains(card.Rows, r => r.Label == "Your step" && r.Value.StartsWith("Team leader"));
            Assert.Contains(card.Notes, n => n.Text.Contains("Science Museum"));
        }

        await DecideAsync(runId, "principal@example.org", expectOk: false); // not their step yet
        await DecideAsync(runId, "lead@school.org");
        await using (var db = Db())
        {
            Assert.Equal("Nurse", (await db.ApprovalTasks.SingleAsync(t => t.Status == ApprovalStatus.Pending)).Title);
            // This person switched email off: they still get the in-app notification.
            Assert.Equal(EmailStatus.None, (await db.Notifications.SingleAsync(n => n.UserEmail == "optout@school.org")).EmailStatus);
        }
        await DecideAsync(runId, "optout@school.org");
        await using (var db = Db())
        {
            var final = await db.ApprovalTasks.SingleAsync(t => t.Status == ApprovalStatus.Pending);
            Assert.Equal("Final approval — Science", final.Title);
            Assert.True(final.IsAssignedTo("principal@example.org"));
        }
        await DecideAsync(runId, "principal@example.org");

        await using (var check = Db())
        {
            Assert.Equal(RunStatus.Completed, (await check.Runs.SingleAsync(r => r.Id == runId)).Status);
            Assert.Empty(_freshservice.Calls);                                 // field trips no longer go to the help desk
            var mine = await check.Notifications.Where(n => n.UserEmail == "t@school.org").OrderBy(n => n.Id).Select(n => n.Title).ToListAsync();
            Assert.Equal(new[] { "Your trip to Science Museum is approved", $"Completed: Field Trip Request #{runId}" }, mine);
            Assert.Equal(3, await check.ApprovalTasks.CountAsync(t => t.Status == ApprovalStatus.Approved));
        }
    }

    [Fact]
    public async Task AllMustApprove_WaitsForEveryone_AndBlocksDoubleApproval()
    {
        var runId = await SubmitTripAsync("Mathematics"); // final approvers: principal AND admin
        await DecideAsync(runId, "principal@example.org");
        await using (var db = Db())
        {
            var task = await db.ApprovalTasks.SingleAsync();
            Assert.Equal(ApprovalStatus.Pending, task.Status);
            Assert.True(task.HasApproved("principal@example.org"));
            Assert.Equal(RunStatus.WaitingApproval, (await db.Runs.SingleAsync()).Status);
            Assert.Contains(await db.RunEvents.ToListAsync(), e => e.Message.Contains("(1 of 2). Still waiting for admin@example.org"));
        }
        await DecideAsync(runId, "principal@example.org", expectOk: false); // cannot approve twice
        await DecideAsync(runId, "admin@example.org");
        await using (var check = Db())
            Assert.Equal(RunStatus.Completed, (await check.Runs.SingleAsync()).Status);
    }

    [Fact]
    public async Task AllMustApprove_OneRejectionEndsIt_AndRequesterIsTold()
    {
        var runId = await SubmitTripAsync("Mathematics");
        await DecideAsync(runId, "principal@example.org");
        await DecideAsync(runId, "admin@example.org", approved: false);
        await using var check = Db();
        Assert.Equal(RunStatus.Rejected, (await check.Runs.SingleAsync()).Status);
        Assert.Empty(_freshservice.Calls);
        Assert.Contains(await check.Notifications.Where(n => n.UserEmail == "t@school.org").ToListAsync(), n => n.Title.StartsWith("Not approved"));
    }

    [Fact]
    public async Task UnknownOrInactiveDepartment_IsRefusedAtSubmission()
    {
        await using var db = Db();
        var athletics = await db.Departments.SingleAsync(d => d.Name == "Athletics");
        athletics.IsActive = false;
        await db.SaveChangesAsync();
        var workflow = await db.Workflows.SingleAsync(w => w.Name == "Field Trip Request");
        var (form, runId) = await Service(db).SubmitFormAsync(workflow, TripInput("Athletics", athletics.Id, null), "t@school.org", "T", default);
        Assert.Null(runId);
        Assert.Contains("no longer available", form.Fields["department"].Errors.Single());
    }

    [Fact]
    public async Task DepartmentWithoutFinalApprover_FailsTheRun_AndAlertsAdmins()
    {
        await using (var db = Db())
        {
            (await db.Departments.SingleAsync(d => d.Name == "Science")).FinalApprovers = "";
            await db.SaveChangesAsync();
        }
        var runId = await SubmitTripAsync("Science");
        await using var check = Db();
        var run = await check.Runs.SingleAsync(r => r.Id == runId);
        Assert.Equal(RunStatus.Failed, run.Status);
        Assert.Contains("has no final approver set", run.Error);
        var alert = await check.Notifications.SingleAsync();
        Assert.Equal("admin@school.org", alert.UserEmail); // from Auth:Admins
        Assert.StartsWith("Needs attention", alert.Title);
    }

    private sealed class FakeSender : IEmailSender
    {
        public List<(string To, string Subject, string Html)> Sent { get; } = new();
        public Queue<Exception?> Outcomes { get; } = new();
        public Task SendAsync(string to, string subject, string htmlBody, CancellationToken ct)
        {
            if (Outcomes.Count > 0 && Outcomes.Dequeue() is { } failure) throw failure;
            Sent.Add((to, subject, htmlBody));
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task DailySummary_HoldsEmails_AndSendsOneOnSchoolDays()
    {
        await using var db = Db();
        static DateTime At(int day, int hour) => DateTime.SpecifyKind(new DateTime(2026, 11, day, hour, 0, 0), DateTimeKind.Local).ToUniversalTime();
        db.Users.Add(new AppUser { Email = "a@school.org", Name = "A", DigestMinute = 8 * 60 });
        db.Users.Add(new AppUser { Email = "b@school.org", Name = "B" });
        db.Notifications.AddRange(
            new Notification { UserEmail = "a@school.org", Title = "One", Body = "first", Link = "/Requests/Detail/1", EmailStatus = EmailStatus.Held, CreatedAt = At(13, 15) },
            new Notification { UserEmail = "a@school.org", Title = "Two <b>", Body = "second", EmailStatus = EmailStatus.Held, CreatedAt = At(13, 16) });
        await db.SaveChangesAsync();
        var sender = new FakeSender();
        var none = new HashSet<DateTime>();

        // Saturday the 14th: no summary on weekends, even after the chosen time.
        Assert.Equal(0, await EmailOutboxWorker.ProcessDigestsAsync(db, sender, "https://flow.school.org", At(14, 9), none, default));
        // Monday the 16th is a closed day.
        Assert.Equal(0, await EmailOutboxWorker.ProcessDigestsAsync(db, sender, "", At(16, 9), new HashSet<DateTime> { new(2026, 11, 16) }, default));
        // Tuesday before 8 a.m.: not yet. After: one email with both.
        Assert.Equal(0, await EmailOutboxWorker.ProcessDigestsAsync(db, sender, "", At(17, 7), none, default));
        Assert.Equal(1, await EmailOutboxWorker.ProcessDigestsAsync(db, sender, "https://flow.school.org", At(17, 9), none, default));
        var mail = sender.Sent.Single();
        Assert.Equal("a@school.org", mail.To);
        Assert.Contains("Greenlight summary: 2 updates", mail.Subject);
        Assert.Contains("https://flow.school.org/Requests/Detail/1", mail.Html);
        Assert.Contains("Two &lt;b&gt;", mail.Html);
        Assert.All(await db.Notifications.ToListAsync(), n => Assert.Equal(EmailStatus.Sent, n.EmailStatus));
        // Only once a day.
        db.Notifications.Add(new Notification { UserEmail = "a@school.org", Title = "Three", EmailStatus = EmailStatus.Held, CreatedAt = At(17, 10) });
        await db.SaveChangesAsync();
        Assert.Equal(0, await EmailOutboxWorker.ProcessDigestsAsync(db, sender, "", At(17, 11), none, default));
        Assert.Equal(1, await EmailOutboxWorker.ProcessDigestsAsync(db, sender, "", At(18, 8), none, default));
    }

    [Fact]
    public async Task DailySummary_UrgentEmailsAreNotHeld()
    {
        await using var db = Db();
        db.Users.Add(new AppUser { Email = "a@school.org", Name = "A", DigestMinute = 8 * 60 });
        db.Users.Add(new AppUser { Email = "b@school.org", Name = "B" });
        await db.SaveChangesAsync();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Email:Mode"] = "Graph", ["Email:From"] = "flow@school.org", ["Email:BaseUrl"] = "https://flow.school.org",
            ["Email:TenantId"] = "t", ["Email:ClientId"] = "c", ["Email:ClientSecret"] = "s",
        }).Build();
        var service = new NotificationService(db, new EmailSettings(config), config);
        await service.NotifyAsync(new[] { "a@school.org", "b@school.org" }, "Approved", "ok", "/", default);
        await service.NotifyAsync(new[] { "a@school.org" }, "Overdue", "late", "/", default, urgent: true);
        await db.SaveChangesAsync();
        var rows = await db.Notifications.OrderBy(n => n.Id).ToListAsync();
        Assert.Equal(EmailStatus.Held, rows.Single(n => n.UserEmail == "a@school.org" && n.Title == "Approved").EmailStatus);
        Assert.Equal(EmailStatus.Pending, rows.Single(n => n.UserEmail == "b@school.org").EmailStatus);
        Assert.Equal(EmailStatus.Pending, rows.Single(n => n.Title == "Overdue").EmailStatus);
    }

    [Fact]
    public async Task Outbox_DrawsTheCard_WithTheDistrictName()
    {
        await using var db = Db();
        await SiteSettings.SaveAsync(db, new SiteSettings.Values("Northfield <Schools>", null, 2, 0), "Admin");
        var card = new EmailCard
        {
            Tag = "Approval needed", Tone = EmailTones.Blue, Headline = "Trip <script>", Intro = "**Chris** is waiting <b>",
            Rows = new() { new("Request", "Trip #5") }, Notes = new() { new("Instructions", "Bring <forms>") },
            Button = "Review and decide", Why = "You got this because you approve.",
        };
        var now = new DateTime(2026, 11, 16, 12, 0, 0, DateTimeKind.Utc);
        db.Notifications.AddRange(
            new Notification { UserEmail = "a@school.org", Title = "Approval needed", Body = "x", Link = "/Requests/Detail/5", EmailStatus = EmailStatus.Pending, CreatedAt = now, Email = card.ToJson() },
            new Notification { UserEmail = "parent@home.org", Title = "Approval needed", Body = "x", Link = "", EmailStatus = EmailStatus.Pending, CreatedAt = now, Email = (card with { External = true }).ToJson() });
        await db.SaveChangesAsync();
        var sender = new FakeSender();
        Assert.Equal(2, await EmailOutboxWorker.ProcessBatchAsync(db, sender, "https://flow.school.org", now, default));

        var staff = sender.Sent[0].Html;
        Assert.Contains("Northfield &lt;Schools&gt;", staff);
        Assert.Contains("Trip &lt;script&gt;", staff);
        Assert.DoesNotContain("<script>", staff);
        Assert.Contains("<b style=\"color:#0f1d16\">Chris</b> is waiting &lt;b&gt;", staff);
        Assert.Contains("Bring &lt;forms&gt;", staff);
        Assert.Contains("Review and decide", staff);
        Assert.Contains("https://flow.school.org/Requests/Detail/5", staff);
        Assert.Contains("https://flow.school.org/Notifications", staff);
        Assert.Contains("never asks for your password", staff);

        var outside = sender.Sent[1].Html;
        Assert.DoesNotContain("Review and decide", outside);        // no button for someone who cannot sign in
        Assert.DoesNotContain("/Notifications", outside);
    }

    [Fact]
    public async Task SiteSettings_SaveAndLoad_KeepsValuesInRange()
    {
        await using var db = Db();
        var fresh = await SiteSettings.LoadAsync(db);
        Assert.Equal(("", (int?)null, WorkflowEngine.DefaultRemindDays, 0), (fresh.DistrictName, fresh.DefaultDigestMinute, fresh.RemindDays, fresh.EscalateDays));
        await SiteSettings.SaveAsync(db, new SiteSettings.Values("  Northfield  ", 15 * 60, 99, 3, "  Pat Rivera  "), "Admin");
        var saved = await SiteSettings.LoadAsync(db);
        Assert.Equal("Pat Rivera", saved.HelpContact);
        Assert.Equal(("Northfield", (int?)(15 * 60), 60, 3), (saved.DistrictName, saved.DefaultDigestMinute, saved.RemindDays, saved.EscalateDays));
        Assert.Null(SiteSettings.ParseDigest("61"));                    // not one of the offered times
        Assert.Null(SiteSettings.ParseDigest(""));
    }

    [Fact]
    public async Task Outbox_Sends_Retries_AndGivesUp()
    {
        await using var db = Db();
        var now = new DateTime(2026, 11, 16, 12, 0, 0, DateTimeKind.Utc);
        db.Notifications.AddRange(
            new Notification { UserEmail = "a@school.org", Title = "Hello <b>", Body = "Line 1\nLine 2\n\nSecond <para>", Link = "/Requests/Detail/5", EmailStatus = EmailStatus.Pending, CreatedAt = now },
            new Notification { UserEmail = "b@school.org", Title = "Throttled", EmailStatus = EmailStatus.Pending, CreatedAt = now },
            new Notification { UserEmail = "c@school.org", Title = "Bad config", EmailStatus = EmailStatus.Pending, CreatedAt = now },
            new Notification { UserEmail = "d@school.org", Title = "In-app only", EmailStatus = EmailStatus.None, CreatedAt = now });
        await db.SaveChangesAsync();

        var sender = new FakeSender();
        sender.Outcomes.Enqueue(null);
        sender.Outcomes.Enqueue(new EmailException("slow down", transient: true));
        sender.Outcomes.Enqueue(new EmailException("Mail.Send missing", transient: false));
        Assert.Equal(1, await EmailOutboxWorker.ProcessBatchAsync(db, sender, "https://flow.school.org", now, default));

        var first = sender.Sent.Single();
        Assert.Equal("a@school.org", first.To);
        Assert.Contains("https://flow.school.org/Requests/Detail/5", first.Html);
        Assert.Contains("Hello &lt;b&gt;", first.Html);                 // HTML-encoded
        Assert.Contains("Line 1<br>Line 2", first.Html);
        Assert.Contains("Second &lt;para&gt;", first.Html);

        var rows = await db.Notifications.OrderBy(n => n.Id).ToListAsync();
        Assert.Equal(EmailStatus.Sent, rows[0].EmailStatus);
        Assert.Equal(EmailStatus.Pending, rows[1].EmailStatus);          // transient: will retry
        Assert.Equal(now.AddMinutes(2), rows[1].EmailNextAttemptAt);
        Assert.Equal(EmailStatus.Failed, rows[2].EmailStatus);           // configuration problem: no point retrying
        Assert.Equal("Mail.Send missing", rows[2].EmailError);
        Assert.Equal(EmailStatus.None, rows[3].EmailStatus);

        // Not due yet, so nothing is attempted.
        Assert.Equal(0, await EmailOutboxWorker.ProcessBatchAsync(db, sender, "", now.AddMinutes(1), default));
        Assert.Single(sender.Sent);
        // Keeps failing: gives up after the maximum number of attempts.
        var later = now;
        for (var i = 0; i < EmailOutboxWorker.MaxAttempts; i++)
        {
            sender.Outcomes.Enqueue(new HttpRequestException("network down"));
            later = later.AddHours(1);
            await EmailOutboxWorker.ProcessBatchAsync(db, sender, "", later, default);
        }
        var throttled = await db.Notifications.AsNoTracking().SingleAsync(n => n.Title == "Throttled");
        Assert.Equal(EmailStatus.Failed, throttled.EmailStatus);
        Assert.Equal(EmailOutboxWorker.MaxAttempts, throttled.EmailAttempts);
    }

    [Fact]
    public async Task OutsideAddresses_GetEmailWithoutALink_StaffKeepTheLink()
    {
        await using var db = Db();
        var service = new NotificationService(db, new EmailSettings(Config), Config);
        await service.NotifyAsync(new[] { "Parent@Gmail.com", "newteacher@school.org", "t@school.org", "not-an-email", "parent@gmail.com" }, "Trip approved", "Details", "/Requests/Detail/1", default);
        await db.SaveChangesAsync();
        var rows = await db.Notifications.OrderBy(n => n.UserEmail).ToListAsync();
        Assert.Equal(new[] { "newteacher@school.org", "parent@gmail.com", "t@school.org" }, rows.Select(r => r.UserEmail).ToArray());
        Assert.Equal("", rows[1].Link);                         // outside the school: cannot sign in, so no link
        Assert.Equal("/Requests/Detail/1", rows[0].Link);       // same domain as the sender mailbox: treated as staff
        Assert.All(rows, r => Assert.Equal(EmailStatus.Pending, r.EmailStatus));
    }

    [Fact]
    public async Task AdminDecidingOnSomeonesBehalf_IsAllowed_Labelled_AndAudited()
    {
        var runId = await SubmitTripAsync("Science"); // waits on principal@example.org
        await DecideAsync(runId, "nosy@school.org", admin: false, expectOk: false);   // an ordinary person cannot
        await DecideAsync(runId, "admin@school.org", admin: true);                    // an admin can
        await using var db = Db();
        Assert.Equal(RunStatus.Completed, (await db.Runs.SingleAsync(r => r.Id == runId)).Status);
        Assert.Contains(await db.RunEvents.Where(e => e.RunId == runId).ToListAsync(),
            e => e.Message.Contains("an admin acting on behalf of principal@example.org"));
        var entry = await db.AuditEntries.SingleAsync();
        Assert.Equal("approval.override-approved", entry.Action);
        Assert.Equal("admin@school.org", entry.ActorEmail);
        Assert.Contains("on behalf of principal@example.org", entry.Detail);
    }

    [Fact]
    public async Task OrdinaryApprovals_AreNotInTheAuditLog()
    {
        var runId = await SubmitTripAsync("Science");
        await DecideAsync(runId, "principal@example.org");
        await using var db = Db();
        Assert.Equal(0, await db.AuditEntries.CountAsync());
        Assert.DoesNotContain(await db.RunEvents.ToListAsync(), e => e.Message.Contains("on behalf"));
    }
}
