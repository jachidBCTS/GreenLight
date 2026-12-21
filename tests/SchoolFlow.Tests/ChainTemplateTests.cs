using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SchoolFlow.Web.Controllers;
using SchoolFlow.Web.Data;
using SchoolFlow.Web.Services;

namespace SchoolFlow.Tests;

/// <summary>Owner, Nov 30, 2026: a shared approval-chain template a workflow uses can be changed only by an administrator.</summary>
public sealed class ChainTemplateTests : IDisposable
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly DbContextOptions<AppDbContext> _options;
    private readonly int _used, _unused;

    public ChainTemplateTests()
    {
        _connection.Open();
        _options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options;
        using var db = new AppDbContext(_options);
        db.Database.EnsureCreated();
        var used = new ApprovalChainTemplate { Name = "Trips", StepsJson = "[{\"name\":\"Head\",\"approvers\":[\"head@school.org\"],\"rule\":\"any\"}]", UpdatedAt = DateTime.UtcNow };
        var unused = new ApprovalChainTemplate { Name = "Spare", StepsJson = "[{\"name\":\"Head\",\"approvers\":[\"head@school.org\"],\"rule\":\"any\"}]", UpdatedAt = DateTime.UtcNow };
        db.ApprovalChains.AddRange(used, unused);
        db.SaveChanges();
        db.Workflows.Add(new Workflow { Name = "Field Trip", DraftJson = $"{{\"flow\":{{\"nodes\":[{{\"id\":\"c\",\"type\":\"approval_chain\",\"config\":{{\"chainId\":\"{used.Id}\"}}}}]}}}}", CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow });
        db.SaveChanges();
        (_used, _unused) = (used.Id, unused.Id);
    }

    public void Dispose() => _connection.Dispose();

    private static ChainsController Controller(AppDbContext db, string email, string role)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddSingleton<DomainPolicy>();
        services.AddSingleton(new AuditService(db));
        var user = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("preferred_username", email), new Claim("name", "P"), new Claim(ClaimTypes.Role, role) }, "test", "name", ClaimTypes.Role));
        return new ChainsController(db)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = user, RequestServices = services.BuildServiceProvider() } },
        };
    }

    private static SaveChainRequest Request(string name) => new()
    {
        Name = name, Shared = true,
        Steps = JsonDocument.Parse("[{\"name\":\"Head\",\"approvers\":[\"other@school.org\"],\"rule\":\"any\"}]").RootElement,
    };

    [Fact]
    public async Task ABuilder_CannotChangeOrDelete_ATemplateAWorkflowUses_ButAnAdminCan()
    {
        await using var db = new AppDbContext(_options);
        var builder = Controller(db, "builder@school.org", Roles.Builder);
        var refused = Assert.IsType<BadRequestObjectResult>(await builder.Update(_used, Request("Trips"), default));
        Assert.Contains("Only an administrator", JsonSerializer.Serialize(refused.Value));
        Assert.IsType<BadRequestObjectResult>(await builder.Delete(_used, default));
        Assert.IsType<OkObjectResult>(await builder.Update(_unused, Request("Spare"), default));   // not used: builders still can

        var admin = Controller(db, "admin@school.org", Roles.Admin);
        Assert.IsType<OkObjectResult>(await admin.Update(_used, Request("Trips"), default));
        Assert.Contains(await db.AuditEntries.ToListAsync(), a => a.Action == "chain.updated" && a.Target == "Trips");
    }

    [Fact]
    public async Task ABuilder_CannotDelete_ATemplateARequestStillInProgressUses()
    {
        // Scan fix: the workflow's new version dropped the chain, but a request sent on the old one still runs on it.
        await using var db = new AppDbContext(_options);
        var stored = new RunDefinition { Hash = "old", Json = $"{{\"flow\":{{\"nodes\":[{{\"id\":\"c\",\"type\":\"approval_chain\",\"config\":{{\"chainId\":\"{_unused}\"}}}}]}}}}", CreatedAt = DateTime.UtcNow };
        db.RunDefinitions.Add(stored);
        await db.SaveChangesAsync();
        var workflowId = await db.Workflows.Select(w => w.Id).FirstAsync();
        var run = new WorkflowRun { WorkflowId = workflowId, WorkflowName = "Field Trip", DefinitionId = stored.Id, Status = "WaitingApproval", SubmitterEmail = "t@school.org", CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
        db.Runs.Add(run);
        await db.SaveChangesAsync();

        var builder = Controller(db, "builder@school.org", Roles.Builder);
        Assert.IsType<BadRequestObjectResult>(await builder.Delete(_unused, default));
        run.Status = "Completed";
        await db.SaveChangesAsync();
        Assert.IsNotType<BadRequestObjectResult>(await builder.Delete(_unused, default));
    }
}
