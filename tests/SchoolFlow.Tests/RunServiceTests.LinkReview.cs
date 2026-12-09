using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using SchoolFlow.Core;
using SchoolFlow.Core.Forms;
using SchoolFlow.Core.Workflows;
using SchoolFlow.Web.Controllers;
using SchoolFlow.Web.Data;
using SchoolFlow.Web.Services;

namespace SchoolFlow.Tests;

/// <summary>PR #29 review fixes for "Earlier request" fields (#107).</summary>
public sealed partial class RunServiceTests
{
    private BuilderController LinkBuilder(AppDbContext db, string email, string role) => new(db, new GroupDirectory(db, new MemoryCache(new MemoryCacheOptions())), new AuditService(db))
    {
        ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = Person7(email, role) } },
    };

    private static FormDefinition FieldsForm(int count) => new()
    {
        Fields = Enumerable.Range(1, count).Select(i => new FieldDef { Key = "f" + i, Label = "F" + i, Type = FieldTypes.Text }).ToList(),
    };

    // 1 ---- link-sources: admins only, and the same size caps as the other form endpoints --------

    [Fact]
    public async Task LinkReview1_LinkSources_IsForAdminsOnly_AndCapsTheFormSize()
    {
        var bus = await AddWorkflowAsync("Bus Request", BusForm());
        await using (var db = Db())
        {
            var row = await db.Workflows.SingleAsync(w => w.Id == bus.Id);
            row.Owners = ";owner@school.org;";
            await db.SaveChangesAsync();
        }
        await using (var db = Db())
        {
            // The workflow's owner (not an admin) cannot list other forms' names and field keys.
            Assert.IsType<NotFoundResult>(await LinkBuilder(db, "owner@school.org", Roles.Builder).LinkSources(bus.Id, BusForm().Form, default));
            Assert.IsType<NotFoundResult>(await LinkBuilder(db, "stranger@school.org", Roles.Staff).LinkSources(bus.Id, BusForm().Form, default));

            var admin = LinkBuilder(db, "admin@school.org", Roles.Admin);
            Assert.IsType<OkObjectResult>(await admin.LinkSources(bus.Id, BusForm().Form, default));
            Assert.IsType<OkObjectResult>(await admin.LinkSources(bus.Id, FieldsForm(DefinitionValidator.MaxFields), default));
            Assert.IsType<BadRequestObjectResult>(await admin.LinkSources(bus.Id, FieldsForm(DefinitionValidator.MaxFields + 1), default));
        }

        // Every link endpoint that takes a form from the browser has a body size limit.
        foreach (var (type, name) in new[] { (typeof(BuilderController), nameof(BuilderController.LinkSources)),
                     (typeof(FormsController), nameof(FormsController.LinkChoices)), (typeof(FormsController), nameof(FormsController.LinkFill)) })
            Assert.NotNull(type.GetMethod(name)!.GetCustomAttribute<RequestSizeLimitAttribute>());
    }

    [Fact]
    public async Task LinkReview1_LinkChoicesAndFill_RefuseAPreviewFormWithTooManyFields()
    {
        await AddWorkflowAsync("Bus Request", BusForm());
        var big = BusForm().Form;
        big.Fields.AddRange(FieldsForm(DefinitionValidator.MaxFields).Fields);
        await using var db = Db();
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection()
            .AddSingleton(Links(db)).BuildServiceProvider();
        var memory = new MemoryCache(new MemoryCacheOptions());
        var controller = new FormsController(db, Service(db), _freshservice, Files(db), new SchoolCalendar(db, memory),
            new DomainPolicy(new ConfigurationBuilder().Build()), memory)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = Person7("admin@school.org", Roles.Admin), RequestServices = services } },
        };
        Assert.IsType<NotFoundResult>(await controller.LinkChoices(new LinkRequest { Definition = big, Field = "trip" }, default));
        Assert.IsType<NotFoundResult>(await controller.LinkFill(new LinkRequest { Definition = big, Field = "trip", Id = 1 }, default));
        // The same form within the cap still works.
        Assert.IsType<OkObjectResult>(await controller.LinkChoices(new LinkRequest { Definition = BusForm().Form, Field = "trip" }, default));
    }

    // 2 ---- the status filter runs before the newest are taken -----------------------------------

    [Fact]
    public async Task LinkReview2_ManyFinishedRequests_DoNotHideAnOpenOne()
    {
        var open = await SubmitTripAsync("Science");   // waits for approval
        await using (var db = Db())
        {
            var trip = await db.Runs.AsNoTracking().SingleAsync(r => r.Id == open);
            for (var i = 0; i < 120; i++)
                db.Runs.Add(new WorkflowRun
                {
                    WorkflowId = trip.WorkflowId, WorkflowName = trip.WorkflowName, WorkflowVersion = trip.WorkflowVersion,
                    Status = i % 2 == 0 ? RunStatus.Completed : RunStatus.Rejected, SubmitterEmail = "t@school.org", SubmitterName = "T Teacher",
                    CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow, ContextJson = "{}",
                });
            await db.SaveChangesAsync();
        }
        await using (var db = Db())
        {
            LinkSettings Wanted(string status) => new() { Workflows = new() { "field trip request" }, Status = status };
            Assert.Equal(new[] { open }, (await Links(db).ChoicesAsync(Wanted(LinkSettings.Open), "t@school.org", false, null, default)).Select(r => r.Id));
            var any = await Links(db).ChoicesAsync(Wanted(""), "t@school.org", false, null, default);
            Assert.Equal(RequestLinkService.MaxChoices, any.Count);
            Assert.DoesNotContain(any, r => r.Status == RunStatus.Rejected);
            var done = await Links(db).ChoicesAsync(Wanted(LinkSettings.Done), "t@school.org", false, null, default);
            Assert.Equal(RequestLinkService.MaxChoices, done.Count);
            Assert.All(done, r => Assert.Equal(RunStatus.Completed, r.Status));
        }
    }

    // 3 ---- View As: the read-only link calls are allowed ---------------------------------------

    [Theory]
    [InlineData("/api/forms/evaluate", true)]
    [InlineData("/api/forms/link-choices", true)]
    [InlineData("/api/forms/link-fill", true)]
    [InlineData("/API/Forms/Link-Fill", true)]
    [InlineData("/api/forms/submit", false)]
    [InlineData("/api/forms/link-choices/extra", false)]
    public void LinkReview3_ViewAs_AllowsTheReadOnlyLinkCalls(string path, bool allowed) =>
        Assert.Equal(allowed, ViewAsService.AlwaysAllowed(new PathString(path)));
}
