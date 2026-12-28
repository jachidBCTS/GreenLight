using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using SchoolFlow.Core;
using SchoolFlow.Core.Workflows;
using SchoolFlow.Web.Data;
using SchoolFlow.Web.Services;

namespace SchoolFlow.Tests;

/// <summary>Dec 28, 2026 batch (queue #156–#163).</summary>
public sealed partial class RunServiceTests
{
    // ---- #163 random codes ----------------------------------------------------------------

    [Fact]
    public async Task RequestCodes_AreRandom_AndOldNumbersStopWorkingAtGoLive()
    {
        var (a, b) = (await SubmitPurchaseAsync(900), await SubmitPurchaseAsync(900));
        await using var db = Db();
        var codes = await db.Runs.OrderBy(r => r.Id).Select(r => r.PublicId).ToListAsync();
        Assert.Equal(2, codes.Distinct().Count());
        Assert.All(codes, c => Assert.Matches("^[0-9a-f]{32}$", c));

        Assert.Equal(a, await RunCodes.ResolveAsync(db, codes[0], default));
        Assert.Equal(b, await RunCodes.ResolveAsync(db, " " + codes[1].ToUpperInvariant(), default));
        Assert.Equal(a, await RunCodes.ResolveAsync(db, a.ToString(), default));          // testing: a number still works
        foreach (var bad in new[] { null, "", "x", "-1", "+1", " ", new string('0', 32), codes[0][..31], codes[0] + "0", "99999999999999" })
            Assert.Equal(0, await RunCodes.ResolveAsync(db, bad, default));

        Assert.Equal("/Requests/Detail/" + codes[0], await RunCodes.RefreshAsync(db, $"/Requests/Detail/{a}", default));
        Assert.Equal("/Away", await RunCodes.RefreshAsync(db, "/Away", default));

        db.Settings.Add(new AppSetting { Key = GoLiveService.LiveSinceKey, UpdatedAt = DateTime.UtcNow });
        await db.SaveChangesAsync();
        Assert.Equal(0, await RunCodes.ResolveAsync(db, a.ToString(), default));          // live: numbers read as missing
        Assert.Equal(a, await RunCodes.ResolveAsync(db, codes[0], default));
        Assert.All(await db.Notifications.Where(n => n.Link.StartsWith("/Requests")).ToListAsync(), n => Assert.Contains(n.Link.Split('/')[^1], codes));
    }

    // ---- #157 staff only --------------------------------------------------------------------

    private sealed class FakeStaff : IStaffDirectory
    {
        public bool Down, Configured = true;
        public HashSet<string> People = new() { "t@school.org" };
        public bool IsConfigured => Configured;
        public Task<IReadOnlyList<StaffMember>> FindByEmailAsync(string email, CancellationToken ct) => Down ? throw new InvalidOperationException("down")
            : Task.FromResult<IReadOnlyList<StaffMember>>(People.Contains(email) ? new[] { new StaffMember("1", "Pat", "Person", "Principal", "D", "North", "", email) } : Array.Empty<StaffMember>());
        public Task<IReadOnlyList<StaffMember>> SearchAsync(IReadOnlyList<string> words, int max, CancellationToken ct) => FindByEmailAsync("", ct);
        public Task<string> TestAsync(CancellationToken ct) => Task.FromResult("");
    }

    private StaffGate Gate(FakeStaff staff, bool? staffOnly = null)
    {
        var services = new ServiceCollection().AddScoped(_ => Db()).BuildServiceProvider();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            { ["Auth:Admins:0"] = "Admin@school.org", ["Auth:StaffOnly"] = staffOnly?.ToString() }).Build();
        return new StaffGate(staff, config, services.GetRequiredService<IServiceScopeFactory>(), NullLogger<StaffGate>.Instance);
    }

    [Fact]
    public async Task StaffGate_LetsInStaffAdminsAndExceptions_AndNobodyElse()
    {
        await using (var db = Db())
        {
            db.StaffExceptions.Add(new StaffException { Email = "newhire@school.org", CreatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }
        var staff = new FakeStaff();
        var gate = Gate(staff);
        Assert.True(await gate.AllowsAsync("t@school.org"));
        Assert.True(await gate.AllowsAsync("admin@school.org"));      // named in the server's settings
        Assert.True(await gate.AllowsAsync("newhire@school.org"));
        Assert.False(await gate.AllowsAsync("student@school.org"));
        Assert.False(await gate.AllowsAsync(""));
        Assert.Equal("student@school.org", Assert.Single(gate.Refused).Email);
        await using (var db = Db()) Assert.False(await db.Users.AnyAsync(u => u.Email == "student@school.org"));   // nothing stored about them

        // The list cannot be read: someone it confirmed before gets in, a stranger does not.
        staff.Down = true;
        var later = Gate(staff);
        Assert.True(await later.AllowsAsync("t@school.org"));
        Assert.False(await later.AllowsAsync("optout@school.org"));

        // Off the list again: refused, and no longer remembered.
        staff.Down = false;
        staff.People.Clear();
        Assert.False(await Gate(staff).AllowsAsync("t@school.org"));
        staff.Down = true;
        Assert.False(await Gate(staff).AllowsAsync("t@school.org"));

        Assert.True(await Gate(staff, staffOnly: false).AllowsAsync("student@school.org"));
        Assert.True(await Gate(new FakeStaff { Configured = false }).AllowsAsync("student@school.org"));
    }

    // ---- #159 submit for someone else ---------------------------------------------------------

    private async Task<Workflow> AllowSubmitForAsync(string list)
    {
        await using var db = Db();
        var workflow = await db.Workflows.SingleAsync(w => w.Name == "Technology Purchase Request");
        var def = Json.ParseDefinition(workflow.PublishedJson!);
        def.Form.SubmitForOthers = list;
        workflow.PublishedJson = Json.Serialize(def);
        await db.SaveChangesAsync();
        return workflow;
    }

    [Fact]
    public async Task SubmittingForSomeoneElse_OnlyForPeopleOnTheList_MakesThemTheRequester()
    {
        var workflow = await AllowSubmitForAsync("secretary@school.org, [Main Office]");
        var form = Json.ParseDefinition(workflow.PublishedJson!).Form;
        var input = PurchaseInput(900);
        input[WorkflowRun.ForKey] = "T@school.org";
        int runId;
        await using (var db = Db())
        {
            // A team that does not exist: nobody may, rather than an error page.
            Assert.False(await Service(db).MaySubmitForOthersAsync(form, "secretary@school.org", default));
            db.Teams.Add(new Team { Name = "Main Office", Members = ";office@school.org;" });
            await db.SaveChangesAsync();
        }
        await using (var db = Db())
        {
            var service = Service(db);
            Assert.True(await service.MaySubmitForOthersAsync(form, "office@school.org", default));
            Assert.NotNull((await service.SubmittingForAsync(form, input, "stranger@school.org", default)).Error);
            Assert.Equal((null, null), await service.SubmittingForAsync(form, PurchaseInput(1), "stranger@school.org", default));

            var (person, error) = await service.SubmittingForAsync(form, input, "secretary@school.org", default);
            Assert.Null(error);
            Assert.Equal(new RunService.Requester("t@school.org", "T Teacher"), person);
            var (result, id) = await service.SubmitFormAsync(workflow, input, "secretary@school.org", "Sam Secretary", default, forPerson: person);
            Assert.True(result.IsValid);
            runId = id!.Value;
        }
        await using (var db = Db())
        {
            var run = await db.Runs.SingleAsync(r => r.Id == runId);
            Assert.Equal(("t@school.org", "secretary@school.org"), (run.SubmitterEmail, run.SubmittedByEmail));
            Assert.Contains(await db.Notifications.ToListAsync(), n => n.UserEmail == "t@school.org" && n.Title.StartsWith("Submitted for you"));
            Assert.Contains(await db.RunEvents.ToListAsync(), e => e.Message == "Submitted by Sam Secretary for T Teacher.");
            Assert.DoesNotContain("_for", run.ContextJson);
            var access = new AccessService(db);
            Assert.True(await access.CanViewRunAsync(Signed("secretary@school.org"), run));
            Assert.False(await access.IsReviewerAsync(Signed("secretary@school.org"), run));     // reads, but no private messages
            // Even as an admin, the sender cannot decide it or choose who does.
            var task = await db.ApprovalTasks.SingleAsync();
            Assert.False((await Service(db).DecideAsync(task.Id, "secretary@school.org", "Sam", true, true, null, default)).Ok);
            Assert.False((await Service(db).ForwardAsync(task.Id, "secretary@school.org", "Sam", true, true, "x@school.org", null, null, default)).Ok);
            run.Status = RunStatus.Completed;
            Assert.False(await access.CanViewRunAsync(Signed("secretary@school.org"), run));     // only while it is open
            Assert.True(await access.CanViewRunAsync(Signed("t@school.org"), run));
        }
    }

    [Fact]
    public async Task SubmittingFor_MustBeOnTheStaffList_AndTheCheckerReadsTheSetting()
    {
        var workflow = await AllowSubmitForAsync("secretary@school.org");
        var form = Json.ParseDefinition(workflow.PublishedJson!).Form;
        await using var db = Db();
        var lookup = new StaffLookup(new FakeStaff(), new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions()), NullLogger<StaffLookup>.Instance);
        var service = Service(db, staff: lookup);
        async Task<(RunService.Requester? For, string? Error)> For(string who) =>
            await service.SubmittingForAsync(form, new Dictionary<string, object?> { [WorkflowRun.ForKey] = who }, "secretary@school.org", default);
        Assert.Equal("Pat Person", (await For("t@school.org")).For!.Name);
        Assert.Contains("staff list", (await For("nobody@school.org")).Error);
        Assert.NotNull((await For("not an email")).Error);

        Assert.Contains(DefinitionValidator.Validate(new WorkflowDefinition { Form = { SubmitForOthers = "someone" } }), i => i.IsError && i.Message.Contains("submit for someone else"));
        Assert.Contains(await TeamCheck.IssuesAsync(db, new WorkflowDefinition { Form = { SubmitForOthers = "[No Team]" } }), i => i.Message.Contains("No Team"));
    }

    // ---- #156 someone leaves -------------------------------------------------------------------

    [Fact]
    public async Task Leaver_OpenRequestsAreGivenOrCancelled_AndAccessRemoved()
    {
        var (give, cancel) = (await SubmitPurchaseAsync(900), await SubmitPurchaseAsync(900));
        await using (var db = Db())
        {
            (await db.Users.SingleAsync(u => u.Email == "t@school.org")).StudentAccess = true;
            db.BuildingViewers.Add(new BuildingViewer { Email = "t@school.org", Building = "North" });
            db.StaffExceptions.Add(new StaffException { Email = "t@school.org" });
            db.Attachments.Add(new Attachment { PublicId = "f1", StoredName = "f1", FileName = "quote.pdf", OwnerEmail = "t@school.org", RunId = give });
            await db.SaveChangesAsync();
        }
        await using (var db = Db())
        {
            var replace = new PersonReplace(db, Service(db));
            var found = await replace.FindAsync("T@school.org", default);
            Assert.Equal(new[] { give, cancel }, found.OwnRequests.Select(r => r.Id));
            Assert.True(found.StudentAccess && found.AlsoAllowed);
            Assert.Equal(new[] { "North" }, found.BuildingsWatched);

            var service = Service(db);
            Assert.Contains("approve", (await service.ChangeRequesterAsync(give, "t@school.org", "boss@school.org", "admin@school.org", "Admin", default)).Error);
            Assert.False((await service.ChangeRequesterAsync(give, "other@school.org", "new@school.org", "admin@school.org", "Admin", default)).Ok);   // not theirs
            var ok = await service.ChangeRequesterAsync(give, "t@school.org", "optout@school.org", "admin@school.org", "Admin", default);
            Assert.True(ok.Ok, ok.Error);
            Assert.True((await service.CancelForLeaverAsync(cancel, "t@school.org", "admin@school.org", "Admin", default)).Ok);
            Assert.Equal(3, (await replace.RemoveAccessAsync("t@school.org", "admin@school.org", "Admin", default)).Count);
        }
        await using (var db = Db())
        {
            var run = await db.Runs.SingleAsync(r => r.Id == give);
            Assert.Equal(("optout@school.org", "Opt Out"), (run.SubmitterEmail, run.SubmitterName));
            Assert.Contains("optout@school.org", run.ContextJson);
            Assert.Equal("optout@school.org", (await db.Attachments.SingleAsync()).OwnerEmail);
            Assert.False(await new AccessService(db).CanViewRunAsync(Signed("t@school.org"), run));
            Assert.Equal(RunStatus.Cancelled, (await db.Runs.SingleAsync(r => r.Id == cancel)).Status);
            Assert.DoesNotContain(await db.Notifications.ToListAsync(), n => n.UserEmail == "t@school.org" && n.Title.StartsWith("Cancelled"));
            var after = await new PersonReplace(db, Service(db)).FindAsync("t@school.org", default);
            Assert.Empty(after.OwnRequests);
            Assert.False(after.HasAccess);
            var audit = await db.AuditEntries.Select(a => a.Action).ToListAsync();
            Assert.Contains("request.requester-changed", audit);
            Assert.Contains("person.access-removed", audit);
        }
    }

    // ---- #158 waiting on someone who is away ------------------------------------------------------

    [Fact]
    public async Task StuckOnAway_ListsStepsNobodyIsAroundFor_AndTellsAdminsOnce()
    {
        var runId = await SubmitPurchaseAsync(900);
        var now = DateTime.UtcNow;
        await using (var db = Db())
        {
            var task = await db.ApprovalTasks.SingleAsync();
            Assert.Empty(await Service(db).StuckOnAwayAsync(now, default));       // only just arrived
            task.CreatedAt = now.AddDays(-7);
            db.Users.Add(new AppUser { Email = "boss@school.org", Name = "Boss", LastSeenAt = now.AddDays(-3) });
            await db.SaveChangesAsync();
            Assert.Empty(await Service(db).StuckOnAwayAsync(now, default));       // signed in lately
            (await db.Users.SingleAsync(u => u.Email == "boss@school.org")).LastSeenAt = now.AddDays(-30);
            await db.SaveChangesAsync();
        }
        await using (var db = Db())
        {
            var stuck = Assert.Single(await Service(db).StuckOnAwayAsync(now, default));
            Assert.Equal(runId, stuck.Run.Id);
            Assert.Equal("boss@school.org", Assert.Single(stuck.People).Email);
            Assert.Equal(1, await Service(db).AlertStuckOnAwayAsync(now, default));
        }
        await using (var db = Db())
        {
            Assert.Equal(0, await Service(db).AlertStuckOnAwayAsync(now, default));   // told once
            Assert.Contains(await db.Notifications.ToListAsync(), n => n.UserEmail == "admin@school.org" && n.Title.Contains("away"));
            // A stand-in who is around clears it.
            var task = await db.ApprovalTasks.SingleAsync();
            task.StandIns = ";t@school.org=boss@school.org;";
            task.RebuildExtra();
            await db.SaveChangesAsync();
            Assert.Empty(await Service(db).StuckOnAwayAsync(now, default));
        }
    }

    // ---- #161 go live: only the chosen requests ------------------------------------------------------

    [Fact]
    public async Task GoLive_DeletesOnlyTheChosenRequests()
    {
        var (gone, kept) = (await SubmitPurchaseAsync(900), await SubmitPurchaseAsync(900));
        await using (var db = Db())
        {
            var workflow = await db.Workflows.FirstAsync();
            foreach (var who in new[] { "t@school.org", "other@school.org" })
                db.FormDrafts.Add(new FormDraft { WorkflowId = workflow.Id, OwnerEmail = who, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
            var goLive = new GoLiveService(db, new RetentionService(db, Files(db), Config), Files(db));
            var people = await goLive.ByPersonAsync("other@school.org");
            Assert.Equal("other@school.org", people[0].Email);
            Assert.Equal(2, people.Single(p => p.Email == "t@school.org").Runs.Count);
            var done = await goLive.GoLiveAsync("admin@school.org", "Admin",
                new GoLiveService.Choices(false, false, false, false, new[] { gone, 9999 }, new[] { "t@school.org" }), "GO LIVE", default);
            Assert.True(done.Ok, done.Message);
        }
        await using (var db = Db())
        {
            var run = await db.Runs.SingleAsync();
            Assert.Equal(kept, run.Id);
            Assert.All(await db.ApprovalTasks.ToListAsync(), t => Assert.Equal(kept, t.RunId));
            Assert.NotEmpty(await db.Notifications.ToListAsync());
            Assert.All(await db.Notifications.ToListAsync(), n => Assert.Equal(run.Url, n.Link));
            Assert.Equal("other@school.org", (await db.FormDrafts.SingleAsync()).OwnerEmail);
            Assert.True(await db.Settings.AnyAsync(s => s.Key == GoLiveService.LiveSinceKey));
        }
    }

    // ---- #162 training videos ------------------------------------------------------------------------

    [Fact]
    public async Task TrainingVideo_TakesOnlyMp4_AndCanBeReplaced()
    {
        var videos = new TrainingVideos(new AttachmentSettings(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Attachments:Path"] = _uploads }).Build(), _uploads));
        static Microsoft.AspNetCore.Http.IFormFile Upload(byte[] bytes) => new Microsoft.AspNetCore.Http.FormFile(new MemoryStream(bytes), 0, bytes.Length, "file", "x.mp4");
        byte[] mp4 = [0, 0, 0, 24, .. "ftypisom"u8, 1, 2, 3];
        Assert.Null(videos.Url("staff"));
        Assert.NotNull(await videos.SaveAsync("staff", Upload("<html>not a video</html>"u8.ToArray()), default));
        Assert.NotNull(await videos.SaveAsync("staff", null, default));
        Assert.Null(videos.Find("staff"));
        Assert.Null(await videos.SaveAsync("staff", Upload(mp4), default));
        Assert.Null(await videos.SaveAsync("staff", Upload([.. mp4, 9]), default));
        Assert.Equal(mp4.Length + 1, videos.Find("staff")!.Length);
        Assert.Null(videos.Find("../staff"));
        Assert.Null(videos.Find("admin"));
        videos.Remove("staff");
        Assert.Null(videos.Find("staff"));
    }
}

public sealed partial class RequestCodeMigrationTests
{
    [Fact]
    public async Task ExistingRequests_EachGetTheirOwnCode()
    {
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");
        connection.Open();
        SqliteAppDbContext Open() => new(new DbContextOptionsBuilder<SqliteAppDbContext>().UseSqlite(connection).Options);
        using (var db = Open())
        {
            db.GetService<IMigrator>().Migrate(db.Database.GetMigrations().Single(m => m.EndsWith("_FasterPages")));
            for (var i = 0; i < 3; i++)
                db.Database.ExecuteSqlRaw("""
                    INSERT INTO Runs (WorkflowId, WorkflowName, WorkflowVersion, Status, ContextJson, SubmitterEmail, SubmitterName, DepartmentName, CreatedAt, UpdatedAt, Version, IsTest, Title, SharedWith, LinksTo)
                    VALUES (1, 'Trip', 1, 'Completed', '{{}}', 'a@school.org', 'A', '', '2026-12-01', '2026-12-01', 1, 0, '', '', '')
                    """);
        }
        using (var db = Open())
        {
            DatabaseSetup.Migrate(db, NullLogger.Instance);
            var codes = await db.Runs.Select(r => r.PublicId).ToListAsync();
            Assert.Equal(3, codes.Distinct().Count());
            Assert.All(codes, c => Assert.Matches("^[0-9a-f]{32}$", c));
        }
    }
}
