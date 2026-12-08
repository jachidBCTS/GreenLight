using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using SchoolFlow.Core;
using SchoolFlow.Web.Data;
using SchoolFlow.Web.Services;

namespace SchoolFlow.Tests;

/// <summary>Queue #105: secretaries and principals see the requests sent from their buildings (read-only).</summary>
public sealed partial class RunServiceTests
{
    private sealed class BuildingStaff : IStaffDirectory
    {
        public bool Down;
        public int Calls;
        public bool IsConfigured => true;
        public Task<IReadOnlyList<StaffMember>> FindByEmailAsync(string email, CancellationToken ct)
        {
            Calls++;
            if (Down) throw new InvalidOperationException("down");
            return Task.FromResult<IReadOnlyList<StaffMember>>(email switch
            {
                "t@school.org" => new[] { new StaffMember("1", "T", "Teacher", "Teacher", "BCTS", "Teterboro", "Science", email), new StaffMember("1", "T", "Teacher", "Teacher", "BCTS", "Paramus", "Science", email) },
                "boss@school.org" => new[] { new StaffMember("2", "A", "Boss", "Principal", "BCTS", "Hackensack", "", email) },
                _ => Array.Empty<StaffMember>(),
            });
        }
        public Task<IReadOnlyList<StaffMember>> SearchAsync(IReadOnlyList<string> words, int max, CancellationToken ct) => Task.FromResult<IReadOnlyList<StaffMember>>(Array.Empty<StaffMember>());
        public Task<string> TestAsync(CancellationToken ct) => Task.FromResult("ok");
    }

    private static StaffLookup Lookup(IStaffDirectory staff) =>
        new(staff, new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions()), NullLogger<StaffLookup>.Instance);

    private async Task<int> SubmitFromBuildingAsync(IStaffDirectory staff, bool test = false)
    {
        await using var db = Db();
        var workflow = await db.Workflows.SingleAsync(w => w.Name == "Technology Purchase Request");
        var (form, runId) = await Service(db, staff: Lookup(staff)).SubmitFormAsync(workflow, PurchaseInput(600), "t@school.org", "T Teacher", default, test: test);
        Assert.True(form.IsValid);
        return runId!.Value;
    }

    private async Task WatchAsync(string email, params string[] buildings)
    {
        await using var db = Db();
        foreach (var b in buildings) db.BuildingViewers.Add(new BuildingViewer { Email = email, Building = b, CreatedAt = DateTime.UtcNow });
        await db.SaveChangesAsync();
    }

    [Fact]
    public void Buildings_PackAndUnpack()
    {
        Assert.Equal(";Teterboro;Paramus;", Buildings.Pack(new[] { " Teterboro ", "Paramus", "teterboro", "", null }));
        Assert.Equal("", Buildings.Pack(Array.Empty<string>()));
        Assert.Equal(new[] { "A B", "C" }, Buildings.Unpack(Buildings.Pack(new[] { "A;B", "C" })));
        Assert.True(Buildings.Pack(Enumerable.Range(0, 100).Select(i => new string('x', 50) + i)).Length <= Buildings.MaxLength);
    }

    [Fact]
    public async Task BuildingViewer_SeesRequestsFromTheirBuilding_ReadOnly()
    {
        var runId = await SubmitFromBuildingAsync(new BuildingStaff());
        await WatchAsync("secretary@school.org", "Paramus");
        await WatchAsync("elsewhere@school.org", "Hackensack");
        await using var db = Db();
        var run = await db.Runs.SingleAsync(r => r.Id == runId);
        Assert.Equal(";Teterboro;Paramus;", run.Buildings);
        var access = new AccessService(db);
        Assert.True(await access.CanViewRunAsync(Person7("secretary@school.org"), run));
        Assert.False(await access.CanViewRunAsync(Person7("elsewhere@school.org"), run));
        // Read-only: not someone working on it (no private messages, no writing in the discussion), and nothing to manage.
        Assert.False(await access.IsReviewerAsync(Person7("secretary@school.org"), run));
        Assert.False(await access.CanManageRunAsync(Person7("secretary@school.org"), run));

        // The list: "My buildings" shows it; the spreadsheet export is not offered.
        var page = new SchoolFlow.Web.Pages.Requests.IndexModel(db, access, new SchoolCalendar(db, new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions())))
        {
            Scope = "buildings",
            PageContext = new PageContext { HttpContext = new DefaultHttpContext { User = Person7("secretary@school.org") } },
        };
        await page.OnGetAsync();
        Assert.Equal("buildings", page.Scope);
        Assert.Contains(page.Runs, r => r.Id == runId);
        Assert.False(page.CanExport);
        Assert.IsType<Microsoft.AspNetCore.Mvc.NotFoundResult>(await page.OnGetExportAsync(new AuditService(db), new SampleStudentRoster(), null!));
        // Someone who watches no building falls back to their own requests.
        var other = new SchoolFlow.Web.Pages.Requests.IndexModel(db, access, new SchoolCalendar(db, new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions())))
        {
            Scope = "buildings",
            PageContext = new PageContext { HttpContext = new DefaultHttpContext { User = Person7("nosy@school.org") } },
        };
        await other.OnGetAsync();
        Assert.Equal("mine", other.Scope);
        Assert.Empty(other.Runs);
    }

    [Fact]
    public async Task BuildingViewer_NeverSeesTestRequests_OrFormsHiddenFromThem()
    {
        var test = await SubmitFromBuildingAsync(new BuildingStaff(), test: true);
        var real = await SubmitFromBuildingAsync(new BuildingStaff());
        await WatchAsync("secretary@school.org", "Teterboro");
        await using (var db = Db())
        {
            var access = new AccessService(db);
            Assert.False(await access.CanViewRunAsync(Person7("secretary@school.org"), await db.Runs.SingleAsync(r => r.Id == test)));
            Assert.True(await access.CanViewRunAsync(Person7("secretary@school.org"), await db.Runs.SingleAsync(r => r.Id == real)));
            // The form is switched to "Hide from building viewers": its requests disappear, earlier ones too.
            var workflow = await db.Workflows.SingleAsync(w => w.Name == "Technology Purchase Request");
            var def = Json.ParseDefinition(workflow.PublishedJson!);
            def.Form.HideFromBuildingViewers = true;
            workflow.PublishedJson = Json.Serialize(def);
            await db.SaveChangesAsync();
        }
        await using var check = Db();
        Assert.False(await new AccessService(check).CanViewRunAsync(Person7("secretary@school.org"), await check.Runs.SingleAsync(r => r.Id == real)));
        Assert.Contains((await check.Workflows.SingleAsync(w => w.Name == "Technology Purchase Request")).Id, await Buildings.HiddenWorkflowIdsAsync(check));
    }

    [Fact]
    public async Task BuildingViewer_NeverSeesRequestsOfADeletedForm()
    {
        // PR #27 review: deleting a form that was hidden from building viewers must not open its old requests to them.
        var runId = await SubmitFromBuildingAsync(new BuildingStaff());
        await WatchAsync("secretary@school.org", "Teterboro");
        await using (var db = Db())
        {
            var workflow = await db.Workflows.SingleAsync(w => w.Name == "Technology Purchase Request");
            var def = Json.ParseDefinition(workflow.PublishedJson!);
            def.Form.HideFromBuildingViewers = true;
            workflow.PublishedJson = Json.Serialize(def);
            await db.SaveChangesAsync();
            db.Workflows.Remove(workflow);
            await db.SaveChangesAsync();
        }
        await using var check = Db();
        var run = await check.Runs.SingleAsync(r => r.Id == runId);
        Assert.False(await new AccessService(check).CanViewRunAsync(Person7("secretary@school.org"), run));
        var page = new SchoolFlow.Web.Pages.Requests.IndexModel(check, new AccessService(check), new SchoolCalendar(check, new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions())))
        {
            Scope = "buildings",
            PageContext = new PageContext { HttpContext = new DefaultHttpContext { User = Person7("secretary@school.org") } },
        };
        await page.OnGetAsync();
        Assert.Equal("buildings", page.Scope);
        Assert.DoesNotContain(page.Runs, r => r.Id == runId);
    }

    [Fact]
    public void Buildings_CleanMatchesPack() => Assert.Equal(";A B;", Buildings.Pack(new[] { Buildings.Clean(" A;B ") }));

    [Fact]
    public async Task Buildings_AreFilledInLater_WhenTheStaffListWasDown()
    {
        var staff = new BuildingStaff { Down = true };
        var runId = await SubmitFromBuildingAsync(staff);
        await using (var db = Db())
        {
            Assert.Null((await db.Runs.SingleAsync(r => r.Id == runId)).Buildings);
            Assert.Equal(0, await Service(db, staff: Lookup(staff)).FillBuildingsAsync(default));   // still down: tried again next pass
            staff.Down = false;
            Assert.True(await Service(db, staff: Lookup(staff)).FillBuildingsAsync(default) >= 1);
            Assert.Equal(0, await Service(db, staff: Lookup(staff)).FillBuildingsAsync(default));
        }
        await using var check = Db();
        var run = await check.Runs.SingleAsync(r => r.Id == runId);
        Assert.Equal(";Teterboro;Paramus;", run.Buildings);
    }

    [Fact]
    public async Task Buildings_FillPass_StopsAtTheFirstStaffListFailure()
    {
        // Queue #106: with the staff list down, one failed lookup ends the pass (not one timeout per person).
        var staff = new BuildingStaff { Down = true };
        await SubmitFromBuildingAsync(staff);
        var second = await SubmitFromBuildingAsync(staff);
        await using var check = Db();
        await check.Runs.Where(r => r.Id == second).ExecuteUpdateAsync(s => s.SetProperty(r => r.SubmitterEmail, "boss@school.org"));
        Assert.Equal(2, await check.Runs.Where(r => r.Buildings == null).Select(r => r.SubmitterEmail).Distinct().CountAsync());
        staff.Calls = 0;
        Assert.Equal(0, await Service(check, staff: Lookup(staff)).FillBuildingsAsync(default));
        Assert.Equal(1, staff.Calls);
    }
}
