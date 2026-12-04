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
    // ---- shared definitions (stored once, not per request) --------------------------------------

    [Fact]
    public async Task Requests_ShareOneStoredDefinition_PerVersion()
    {
        var (first, _) = await SubmitTravelAsync("Bergen County Technical Schools", input => input["registration"] = 100m);
        var (second, _) = await SubmitTravelAsync("Bergen County Special Services", input => input["registration"] = 100m);
        await using var db = Db();
        var runs = await db.Runs.Where(r => r.Id == first || r.Id == second).ToListAsync();
        Assert.All(runs, r => Assert.NotNull(r.DefinitionId));
        Assert.Single(runs.Select(r => r.DefinitionId).Distinct());                 // one stored copy for both
        Assert.All(runs, r => Assert.Null(r.LegacyDefinitionJson));
        Assert.Throws<InvalidOperationException>(() => runs[0].DefinitionJson);     // never read without loading it
        await new DefinitionStore().FillAsync(db, runs);
        Assert.Contains(Json.ParseDefinition(runs[0].DefinitionJson).Form.Fields, f => f.Key == "dest_zip");
    }

    [Fact]
    public async Task OlderRequests_WithTheirOwnCopy_AreMovedToSharedDefinitions()
    {
        var (runId, _) = await SubmitTravelAsync("Bergen County Technical Schools", input => input["registration"] = 100m);
        await using (var db = Db())
        {
            // As a request from before the change looked: its own copy, no shared definition.
            var run = await db.Runs.SingleAsync(r => r.Id == runId);
            await new DefinitionStore().FillAsync(db, run);
            run.LegacyDefinitionJson = run.DefinitionJson;
            run.DefinitionId = null;
            await db.SaveChangesAsync();
            db.RunDefinitions.RemoveRange(db.RunDefinitions);
            await db.SaveChangesAsync();
        }
        await using (var db = Db())
            Assert.Equal(1, DefinitionStore.MoveLegacy(db, NullLogger.Instance));
        await using var check = Db();
        var moved = await check.Runs.SingleAsync(r => r.Id == runId);
        Assert.NotNull(moved.DefinitionId);
        Assert.Null(moved.LegacyDefinitionJson);
        await using (var again = Db()) Assert.Equal(0, DefinitionStore.MoveLegacy(again, NullLogger.Instance));   // once only
        // and the request still works: an approver can act on it.
        await DecideAsync(runId, "principal@example.org");
    }

    private sealed class CountingRoster : IStudentRoster
    {
        public int Finds;
        public bool IsConfigured => true;
        public Task<IReadOnlyList<SchoolFlow.Core.StudentInfo>> SearchAsync(IReadOnlyList<string> words, int max, StudentFilter filter, CancellationToken ct) => Task.FromResult<IReadOnlyList<SchoolFlow.Core.StudentInfo>>(Array.Empty<SchoolFlow.Core.StudentInfo>());
        public Task<string> TestAsync(CancellationToken ct) => Task.FromResult("");
        public async Task<IReadOnlyDictionary<string, SchoolFlow.Core.StudentInfo>> FindAsync(IReadOnlyCollection<string> ids, CancellationToken ct)
        {
            Finds++;
            return await new SampleStudentRoster().FindAsync(ids, ct);
        }
    }

    [Fact]
    public async Task StudentLookups_AreRememberedBriefly_SoTypingDoesNotAskTheServerEachTime()
    {
        var inner = new CountingRoster();
        var roster = new CachedStudentRoster(inner);
        for (var i = 0; i < 5; i++) Assert.Equal("Okafor", (await roster.FindAsync(new[] { "20451" }, default))["20451"].LastName);
        Assert.Equal(1, inner.Finds);
        Assert.Empty(await roster.FindAsync(new[] { "99999" }, default));
        Assert.Empty(await roster.FindAsync(new[] { "99999" }, default));
        Assert.Equal(2, inner.Finds);                                        // "not found" is remembered too
    }

    // ---- review fixes (Nov 19) -----------------------------------------------------------------

    [Fact]
    public void RecheckingAStoredRequest_KeepsItsPerDiemRates()
    {
        var form = new FormDefinition { Fields =
        {
            new FieldDef { Key = "gsa", Label = "GSA", Type = FieldTypes.PerDiem, PerDiem = new PerDiemSettings { Zip = "zip", From = "from" } },
            new FieldDef { Key = "zip", Label = "ZIP", Type = "text" },
            new FieldDef { Key = "from", Label = "From", Type = "date" },
            new FieldDef { Key = "meals", Label = "Meals", Type = "calculated", Formula = "gsa.meals * 2" },
        } };
        var stored = new Dictionary<string, object?>
        {
            ["zip"] = "08540", ["from"] = "2027-03-10",
            ["gsa"] = new Dictionary<string, object?> { ["meals"] = 74m, ["lodging"] = 165m, ["source"] = "gsa" },
        };
        // No rates directory: re-checking a request that is already stored (as when its students are restored).
        var result = FormEvaluator.Evaluate(form, stored);
        Assert.Equal(74m, ((Dictionary<string, object?>)result.Values["gsa"]!)["meals"]);
        Assert.Equal(148m, result.Values["meals"]);
        // A per diem field placed above the fields it reads is still worked out after them.
        Assert.Empty(DefinitionValidator.Validate(new WorkflowDefinition { Form = form }).Where(i => i.IsError && i.Message.Contains("circular")));
        form.Fields[1].Default = "gsa.zip";                                   // zip read from the per diem field: a loop
        Assert.Contains(DefinitionValidator.Validate(new WorkflowDefinition { Form = form }), i => i.IsError && i.Message.Contains("circular"));
    }

    [Fact]
    public void AStudentAnswer_IsUnchangedWhenTheStudentNumberIsTheSame()
    {
        var field = new FieldDef { Key = "student", Type = FieldTypes.Student };
        var numberOnly = new Dictionary<string, object?> { ["id"] = "20451" };
        var full = new Dictionary<string, object?> { ["id"] = "20451", ["name"] = "Okafor, Maya", ["grade"] = "11" };
        Assert.True(ResubmitGuard.SameAnswer(field, numberOnly, full));       // roster details read again, or not reachable
        Assert.False(ResubmitGuard.SameAnswer(field, numberOnly, new Dictionary<string, object?> { ["id"] = "20452" }));
        Assert.False(ResubmitGuard.Same(numberOnly, full));                   // other fields still compare in full
    }

    // ---- uploaded signature pictures (queue #14) ----------------------------------------------

    [Fact]
    public async Task SigningWithYourOwnName_AttachesYourOwnPicture_AndMarksItUsed()
    {
        int picture;
        Workflow workflow;
        await using (var db = Db())
        {
            var image = new SignatureImage { OwnerEmail = "t@school.org", Data = SignatureTests.Png(600, 200), Width = 600, Height = 200, CreatedAt = DateTime.UtcNow };
            db.SignatureImages.Add(image);
            await db.SaveChangesAsync();
            picture = image.Id;
            (await db.Users.SingleAsync(u => u.Email == "t@school.org")).SignatureImageId = picture;
            var def = new WorkflowDefinition
            {
                Form = { Fields = { new FieldDef { Key = "sig", Label = "Signature", Type = FieldTypes.Signature, Required = true } } },
                Flow = { Nodes = { new NodeDef { Id = "start", Type = NodeTypes.Start }, new NodeDef { Id = "end", Type = NodeTypes.End } }, Edges = { new EdgeDef { From = "start", To = "end" } } },
            };
            var json = Json.Serialize(def);
            workflow = new Workflow { Name = "Sign here", DraftJson = json, PublishedJson = json, PublishedVersion = 1, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
            db.Workflows.Add(workflow);
            await db.SaveChangesAsync();
        }

        async Task<Dictionary<string, object?>> Submit(string signed, string email, string name)
        {
            await using var db = Db();
            var (form, runId) = await Service(db).SubmitFormAsync(workflow, new Dictionary<string, object?> { ["sig"] = signed }, email, name, default);
            Assert.True(form.IsValid);
            return Json.ToValues((await db.Runs.SingleAsync(r => r.Id == runId)).ContextJson);
        }

        Assert.Equal(picture, Signatures.PictureFor(await Submit("T Teacher", "t@school.org", "T Teacher"), "sig"));
        Assert.Null(Signatures.PictureFor(await Submit("Someone Else", "t@school.org", "T Teacher"), "sig"));
        // Typing the picture owner's name gets nobody else their picture.
        Assert.Null(Signatures.PictureFor(await Submit("T Teacher", "optout@school.org", "Opt Out"), "sig"));
        await using var check = Db();
        Assert.NotNull((await check.SignatureImages.SingleAsync(i => i.Id == picture)).UsedAt);
    }
}
