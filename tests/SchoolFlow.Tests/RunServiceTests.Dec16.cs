using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using SchoolFlow.Core.Freshservice;
using SchoolFlow.Web.Data;
using SchoolFlow.Web.Services;

namespace SchoolFlow.Tests;

/// <summary>Queue #123–#126 (Dec 16, 2026).</summary>
public sealed partial class RunServiceTests
{
    private sealed class NoTempData : ITempDataProvider
    {
        public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();
        public void SaveTempData(HttpContext context, IDictionary<string, object> values) { }
    }

    private static T Signed<T>(T page, string email) where T : PageModel
    {
        var http = new DefaultHttpContext { User = Person7(email, Roles.Admin) };
        page.PageContext = new PageContext { HttpContext = http };
        page.TempData = new TempDataDictionary(http, new NoTempData());
        return page;
    }

    [Fact]
    public async Task Clearing_unsent_emails_keeps_the_notifications_and_leaves_other_emails_alone()
    {
        await using (var db = Db())
        {
            db.Notifications.AddRange(
                new Notification { UserEmail = "a@school.org", Title = "Old 1", EmailStatus = EmailStatus.Failed, EmailError = "Mailbox not found" },
                new Notification { UserEmail = "b@school.org", Title = "Old 2", EmailStatus = EmailStatus.Failed },
                new Notification { UserEmail = "c@school.org", Title = "Waiting", EmailStatus = EmailStatus.Pending },
                new Notification { UserEmail = "d@school.org", Title = "Sent", EmailStatus = EmailStatus.Sent });
            await db.SaveChangesAsync();
        }
        await using (var db = Db())
        {
            var email = new EmailSettings(Config);
            var page = Signed(new SchoolFlow.Web.Pages.Admin.SettingsModel(db, new SimulatedFreshserviceClient(), Config, email,
                new GraphEmailSender(new HttpClient(), email), new AuditService(db)), "admin@school.org");
            await page.OnPostClearFailedAsync(default);
        }
        await using var check = Db();
        Assert.Equal(4, await check.Notifications.CountAsync());
        Assert.Equal(0, await check.Notifications.CountAsync(n => n.EmailStatus == EmailStatus.Failed));
        Assert.Equal(2, await check.Notifications.CountAsync(n => n.EmailStatus == EmailStatus.Cleared));
        Assert.Equal(1, await check.Notifications.CountAsync(n => n.EmailStatus == EmailStatus.Pending));
        Assert.Contains(await check.AuditEntries.ToListAsync(), e => e.Action == "emails.cleared");
    }

    [Fact]
    public async Task People_and_roles_is_searched_and_paged()
    {
        await using (var db = Db())
        {
            for (var i = 1; i <= 30; i++)
                db.Users.Add(new AppUser { Email = $"person{i:00}@school.org", Name = $"Person {i:00}", LastSeenAt = DateTime.UtcNow });
            db.Users.Add(new AppUser { Email = "pat.example@school.org", Name = "Pat Example", LastSeenAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }
        SchoolFlow.Web.Pages.Admin.PeopleModel Page(AppDbContext db) => Signed(new SchoolFlow.Web.Pages.Admin.PeopleModel(db, Config,
            new MemoryCache(new MemoryCacheOptions()), new GroupDirectory(db, new MemoryCache(new MemoryCacheOptions())), new AuditService(db), Gate(new FakeStaff())), "admin@school.org");

        await using var read = Db();
        var everyone = await read.Users.CountAsync(); // 31 added here plus any the test database starts with
        var first = Page(read);
        await first.OnGetAsync();
        Assert.Equal(SchoolFlow.Web.Pages.Admin.PeopleModel.PageSize, first.People.Count);
        Assert.Equal(2, first.Paging.Pages);
        Assert.True(first.Paging.HasNext);

        var second = Page(read);
        second.PageNumber = 2;
        await second.OnGetAsync();
        Assert.Equal(everyone - SchoolFlow.Web.Pages.Admin.PeopleModel.PageSize, second.People.Count);
        Assert.False(second.Paging.HasNext);

        var tooFar = Page(read);
        tooFar.PageNumber = 99;
        await tooFar.OnGetAsync();
        Assert.Equal(2, tooFar.PageNumber);

        var search = Page(read);
        search.Q = "pat EXAMPLE";
        await search.OnGetAsync();
        Assert.Equal("pat.example@school.org", Assert.Single(search.People).User.Email);
        Assert.Equal(everyone, search.Everyone);
        Assert.False(search.Paging.Shown);
    }

    [Fact]
    public void Connection_problems_never_repeat_the_server_or_host_name()
    {
        var plain = ConnectionProblem.Plain(new HttpRequestException("No such host is known. (sql-secret.district.local:443)"));
        Assert.DoesNotContain("district.local", plain);
        Assert.DoesNotContain("district.local", ConnectionProblem.Plain(new IOException(@"The network path \\files.district.local\pdfs was not found.")));
        Assert.DoesNotContain("district.local", ConnectionProblem.Plain(new InvalidOperationException("Server=sql.district.local;Database=Roster")));
        // Greenlight's own Freshservice messages are kept: they never name the address any more.
        Assert.Equal("Freshservice was reached, but it refused the API key: x", ConnectionProblem.Plain(new FreshserviceException("Freshservice was reached, but it refused the API key: x")));
    }
}
