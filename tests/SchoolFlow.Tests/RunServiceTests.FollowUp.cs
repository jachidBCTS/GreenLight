using Microsoft.EntityFrameworkCore;
using SchoolFlow.Core.Freshservice;
using SchoolFlow.Core.Workflows;
using SchoolFlow.Web.Data;
using SchoolFlow.Web.Services;

namespace SchoolFlow.Tests;

public sealed partial class RunServiceTests
{
    // ---- stand-ins, reminders, escalation ------------------------------------------------

    [Fact]
    public async Task StandIn_DecidesInPlaceOfAnAbsentApprover_AndCountsAsThemWhenAllMustApprove()
    {
        await using (var db = Db())
        {
            db.Delegations.Add(new Delegation { FromEmail = "principal@example.org", ToEmail = "deputy@school.org", StartsOn = DateTime.Today.AddDays(-1), EndsOn = DateTime.Today.AddDays(3) });
            db.Delegations.Add(new Delegation { FromEmail = "admin@example.org", ToEmail = "t@school.org", StartsOn = DateTime.Today, EndsOn = DateTime.Today });   // would make the requester their own approver
            db.Delegations.Add(new Delegation { FromEmail = "admin@example.org", ToEmail = "expired@school.org", StartsOn = DateTime.Today.AddDays(-9), EndsOn = DateTime.Today.AddDays(-2) });
            await db.SaveChangesAsync();
        }
        var runId = await SubmitTripAsync("Mathematics");   // principal AND admin must both approve
        await using (var db = Db())
        {
            var task = await db.ApprovalTasks.SingleAsync();
            Assert.Equal("principal@example.org", task.StandsInFor("deputy@school.org"));
            Assert.True(task.CanBeDecidedBy("deputy@school.org"));
            Assert.False(task.CanBeDecidedBy("t@school.org"));
            Assert.False(task.CanBeDecidedBy("expired@school.org"));
            Assert.Contains(await db.Notifications.ToListAsync(), n => n.UserEmail == "deputy@school.org" && n.Title.StartsWith("Approval needed"));
            Assert.Contains(await db.RunEvents.ToListAsync(), e => e.Message == "principal@example.org is away, so deputy@school.org can decide in their place.");
        }
        await DecideAsync(runId, "deputy@school.org");
        await using (var db = Db())
        {
            var task = await db.ApprovalTasks.SingleAsync();
            Assert.Equal(ApprovalStatus.Pending, task.Status);                           // admin still owes theirs
            Assert.True(task.HasApproved("principal@example.org"));                      // counted as the person they stand in for
            Assert.True(task.IsDoneFor("deputy@school.org"));
            Assert.Contains(await db.RunEvents.ToListAsync(), e => e.Message.Contains("standing in for principal@example.org") && e.Message.Contains("(1 of 2)"));
        }
        await DecideAsync(runId, "principal@example.org", expectOk: false);              // the stand-in already signed for them
        await DecideAsync(runId, "admin@example.org");
        await using var done = Db();
        Assert.Equal(RunStatus.Completed, (await done.Runs.SingleAsync()).Status);
    }

    [Fact]
    public async Task Reminders_AndEscalation_FollowSchoolDays()
    {
        // Monday 2 Nov 2026; Wed 4th is a closed day.
        var created = new DateTime(2026, 11, 2, 14, 0, 0, DateTimeKind.Utc);
        var runId = await SubmitTripAsync("Science");
        await using (var db = Db())
        {
            db.ClosedDays.Add(new ClosedDay { Date = new DateTime(2026, 11, 4), Name = "Election day" });
            var task = await db.ApprovalTasks.SingleAsync();
            task.CreatedAt = created;
            Assert.Equal(WorkflowEngine.DefaultRemindDays, task.RemindDays);             // reminders are on by default
            task.EscalateDays = 4;
            task.EscalateTo = ApprovalTask.Pack(new[] { "super@school.org", "t@school.org" });
            await db.SaveChangesAsync();
        }
        async Task<(int, int)> At(DateTime utc) { await using var db = Db(); return await Service(db).FollowUpApprovalsAsync(utc, default); }
        async Task<int> Count(string email, string prefix) { await using var db = Db(); return await db.Notifications.CountAsync(n => n.UserEmail == email && n.Title.StartsWith(prefix)); }

        Assert.Equal((0, 0), await At(created.AddDays(1)));                              // Tue: 1 school day
        Assert.Equal((0, 0), await At(created.AddDays(2)));                              // Wed is closed: still 1
        Assert.Equal((1, 0), await At(created.AddDays(3)));                              // Thu: 2 school days → reminder
        Assert.Equal((0, 0), await At(created.AddDays(3).AddHours(2)));                  // not twice on the same day
        Assert.Equal(1, await Count("principal@example.org", "Reminder"));
        Assert.Equal((0, 0), await At(created.AddDays(5)));                              // Sat: Fri was only the 3rd school day
        Assert.Equal((1, 1), await At(created.AddDays(7)));                              // next Mon: 4 school days → escalate, and remind again

        await using (var db = Db())
        {
            var task = await db.ApprovalTasks.SingleAsync();
            Assert.True(task.IsEscalatedTo("super@school.org"));
            Assert.False(task.IsEscalatedTo("t@school.org"));                            // never the requester
            Assert.Contains(await db.RunEvents.ToListAsync(), e => e.Message.Contains("escalated to super@school.org"));
        }
        Assert.Equal(1, await Count("super@school.org", "Escalated to you"));
        Assert.Equal(1, await Count("super@school.org", "Reminder"));                    // they are now one of the people who owe a decision
        Assert.Equal((0, 0), await At(created.AddDays(7).AddHours(1)));                  // escalates once

        Assert.True((await ActAsync(runId, "super@school.org", ApprovalAction.Approve)).Ok);
        await using var done = Db();
        Assert.Equal(RunStatus.Completed, (await done.Runs.SingleAsync()).Status);
        Assert.Contains(await done.RunEvents.ToListAsync(), e => e.Message.Contains("after the step was escalated"));
        Assert.Equal((0, 0), await Service(done).FollowUpApprovalsAsync(created.AddDays(30), default));   // nothing pending, nothing sent
    }

    [Fact]
    public async Task Reminders_StopAfterFive_AndCanBeSwitchedOff()
    {
        var created = new DateTime(2026, 11, 2, 14, 0, 0, DateTimeKind.Utc);
        await SubmitTripAsync("Science");
        await using (var db = Db()) { (await db.ApprovalTasks.SingleAsync()).CreatedAt = created; await db.SaveChangesAsync(); }
        var sent = 0;
        for (var week = 1; week <= 9; week++)
        {
            await using var db = Db();
            sent += (await Service(db).FollowUpApprovalsAsync(created.AddDays(7 * week), default)).Reminded;
        }
        Assert.Equal(5, sent);

        await SubmitTripAsync("Athletics");
        await using var off = Db();
        var quiet = await off.ApprovalTasks.OrderBy(t => t.Id).LastAsync();
        quiet.CreatedAt = created;
        quiet.RemindDays = 0;
        await off.SaveChangesAsync();
        Assert.Equal((0, 0), await Service(off).FollowUpApprovalsAsync(created.AddDays(90), default));
    }

    // ---- safety net for missed ticket events ---------------------------------------------

    private sealed class LiveFreshservice : IFreshserviceClient
    {
        private readonly SimulatedFreshserviceClient _inner = new();
        public Dictionary<long, Dictionary<string, object?>?> Tickets { get; } = new();
        public bool Down { get; set; }
        public bool IsLive => true;
        public Task<Dictionary<string, object?>?> GetTicketAsync(long ticketId, CancellationToken ct = default) =>
            Down ? throw new FreshserviceException("rate limited", 429) : Task.FromResult(Tickets.TryGetValue(ticketId, out var t) ? t : new Dictionary<string, object?> { ["status"] = 2m });
        public Task<Dictionary<string, object?>> CreateTicketAsync(TicketCreate ticket, CancellationToken ct = default) => _inner.CreateTicketAsync(ticket, ct);
        public Task<Dictionary<string, object?>> UpdateTicketAsync(long ticketId, TicketUpdate update, CancellationToken ct = default) => _inner.UpdateTicketAsync(ticketId, update, ct);
        public Task AddNoteAsync(long ticketId, string bodyHtml, bool isPrivate, CancellationToken ct = default) => _inner.AddNoteAsync(ticketId, bodyHtml, isPrivate, ct);
        public Task AttachFilesAsync(long ticketId, IReadOnlyList<TicketFile> files, CancellationToken ct = default) => _inner.AttachFilesAsync(ticketId, files, ct);
        public Task<Dictionary<string, object?>?> FindRequesterAsync(string email, CancellationToken ct = default) => _inner.FindRequesterAsync(email, ct);
        public Task<Dictionary<string, object?>> PlaceServiceRequestAsync(long itemDisplayId, string requesterEmail, int quantity, Dictionary<string, object?> customFields, List<string>? notes = null, CancellationToken ct = default) => _inner.PlaceServiceRequestAsync(itemDisplayId, requesterEmail, quantity, customFields, notes, ct);
        public Task<IReadOnlyList<LookupItem>> LookupAsync(string source, string? query, string? userEmail, CancellationToken ct = default) => _inner.LookupAsync(source, query, userEmail, ct);
        public Task<string> TestConnectionAsync(CancellationToken ct = default) => _inner.TestConnectionAsync(ct);
    }

    [Fact]
    public async Task MissedTicketEvents_AreCaughtByAskingFreshserviceDirectly()
    {
        var live = new LiveFreshservice();
        var now = new DateTime(2026, 11, 16, 12, 0, 0, DateTimeKind.Utc);
        int a, b, c;
        async Task<int> Submit()
        {
            await using var db = Db();
            var workflow = await db.Workflows.SingleAsync(w => w.Name == "Technology Purchase Request");
            return (await Service(db, live).SubmitFormAsync(workflow, PurchaseInput(300), "t@school.org", "T Teacher", default)).RunId!.Value;
        }
        (a, b, c) = (await Submit(), await Submit(), await Submit());   // tickets 90001, 90002, 90003: all waiting to be resolved

        await using (var db = Db())
        {
            Assert.Equal(0, await Service(db).CheckWaitingTicketsAsync(now, default));           // simulation mode: never polls
            Assert.Equal(0, await Service(db, live).CheckWaitingTicketsAsync(now, default));     // all still open in Freshservice
            Assert.All(await db.Runs.AsNoTracking().ToListAsync(), r => Assert.Equal(now, r.LastPolledAt));
        }
        live.Tickets[90001] = new() { ["status"] = 5m };     // closed, but the webhook never arrived
        live.Tickets[90002] = null;                          // deleted in Freshservice
        await using (var db = Db())
        {
            Assert.Equal(0, await Service(db, live).CheckWaitingTicketsAsync(now.AddMinutes(5), default));   // checked too recently
            Assert.Equal(2, await Service(db, live).CheckWaitingTicketsAsync(now.AddMinutes(20), default));
        }
        await using (var db = Db())
        {
            Assert.Equal(RunStatus.Completed, (await db.Runs.SingleAsync(r => r.Id == a)).Status);
            var gone = await db.Runs.SingleAsync(r => r.Id == b);
            Assert.Equal(RunStatus.Failed, gone.Status);
            Assert.Contains("no longer exists", gone.Error);
            Assert.Equal(RunStatus.WaitingTicket, (await db.Runs.SingleAsync(r => r.Id == c)).Status);

            live.Down = true;                                                                            // an outage is not an error on the request
            Assert.Equal(0, await Service(db, live).CheckWaitingTicketsAsync(now.AddHours(2), default));
            Assert.Equal(RunStatus.WaitingTicket, (await db.Runs.AsNoTracking().SingleAsync(r => r.Id == c)).Status);
        }
    }

    [Fact]
    public async Task TicketCheck_ChangedRequests_DoNotHoldUpTheRestOfTheBatch()
    {
        // Queue #136: a save clash on one request (moving on, or just "still waiting") must not lose the others in the pass.
        var live = new LiveFreshservice();
        var now = new DateTime(2026, 11, 16, 12, 0, 0, DateTimeKind.Utc);
        async Task<int> Submit()
        {
            await using var db = Db();
            var workflow = await db.Workflows.SingleAsync(w => w.Name == "Technology Purchase Request");
            return (await Service(db, live).SubmitFormAsync(workflow, PurchaseInput(300), "t@school.org", "T Teacher", default)).RunId!.Value;
        }
        var (closedClash, openClash, closed) = (await Submit(), await Submit(), await Submit());
        live.Tickets[90001] = new() { ["status"] = 5m };
        live.Tickets[90003] = new() { ["status"] = 5m };
        await using (var db = Db())
        {
            db.SavingChanges += (_, _) =>
            {
                foreach (var id in new[] { closedClash, openClash })
                    if (db.ChangeTracker.Entries<WorkflowRun>().Any(e => e.Entity.Id == id && e.State == EntityState.Modified))
                    {
                        using var other = Db();
                        other.Database.ExecuteSqlRaw("UPDATE Runs SET Version = Version + 7 WHERE Id = {0}", id);
                    }
            };
            Assert.Equal(1, await Service(db, live).CheckWaitingTicketsAsync(now, default));
        }
        await using var check = Db();
        Assert.Equal(RunStatus.Completed, (await check.Runs.SingleAsync(r => r.Id == closed)).Status);
        Assert.Equal(RunStatus.WaitingTicket, (await check.Runs.SingleAsync(r => r.Id == closedClash)).Status);
        Assert.Null((await check.Runs.SingleAsync(r => r.Id == openClash)).LastPolledAt);
    }
}
