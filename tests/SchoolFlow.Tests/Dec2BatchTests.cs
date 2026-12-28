using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using SchoolFlow.Core;
using SchoolFlow.Core.Freshservice;
using SchoolFlow.Core.Workflows;
using SchoolFlow.Web.Data;
using SchoolFlow.Web.Services;

namespace SchoolFlow.Tests;

/// <summary>Dec 2, 2026 batch: assigned signature lines (#49), PDFs saved to a network folder (#51), catalog item fields (#52).</summary>
public sealed class Dec2BatchTests
{
    private static WorkflowDefinition SignedBy(params (string Id, string Signs, string Rule)[] steps)
    {
        var def = new WorkflowDefinition
        {
            Form = { Fields =
            {
                new FieldDef { Key = "note", Label = "Note", Type = FieldTypes.Text, Help = "Anything else" },
                new FieldDef { Key = "head_sig", Label = "Head signature", Type = FieldTypes.Signature, Required = true, Default = "x" },
            } },
        };
        def.Flow.Nodes.Add(new NodeDef { Id = "start", Type = NodeTypes.Start });
        foreach (var (id, signs, rule) in steps)
        {
            def.Flow.Nodes.Add(new NodeDef { Id = id, Type = NodeTypes.Approval, Label = "Step " + id, Config = { ["approvers"] = "a@school.org", ["signs"] = signs, ["rule"] = rule } });
            def.Flow.Edges.Add(new EdgeDef { From = id, Port = "approved", To = "end" });
        }
        def.Flow.Nodes.Add(new NodeDef { Id = "end", Type = NodeTypes.End });
        def.Flow.Edges.Add(new EdgeDef { From = "start", To = steps[0].Id });
        return def;
    }

    [Fact]
    public void ApproverLines_AreLockedForTheRequester_AndCheckedByTheChecker()
    {
        var def = ApproverSignatures.LockForRequester(SignedBy(("a", "head_sig", "")));
        var line = def.Form.Fields.Single(f => f.Key == "head_sig");
        Assert.True(line.IsReadOnly);
        Assert.False(line.Required);
        Assert.Null(line.Default);
        Assert.StartsWith("Signed by the approver at “Step a”.", line.Help);
        Assert.False(def.Form.Fields.Single(f => f.Key == "note").IsReadOnly);

        Assert.Contains(DefinitionValidator.Validate(SignedBy(("a", "note", ""))), i => i.IsError && i.Message.Contains("must be a Signature field"));
        Assert.Contains(DefinitionValidator.Validate(SignedBy(("a", "head_sig", ""), ("b", "head_sig", ""))), i => i.IsError && i.Message.Contains("is already signed by the approver at"));
        Assert.Contains(DefinitionValidator.Validate(SignedBy(("a", "head_sig", "all"))), i => !i.IsError && i.Message.Contains("the last person to approve signs it"));
    }

    [Theory]
    [InlineData(@"\\imageserver\ingest\Greenlight", true)]
    [InlineData(@"\\imageserver\ingest", true)]
    [InlineData(@"\\imageserver", false)]
    [InlineData(@"C:\inetpub\wwwroot", false)]
    [InlineData(@"\\server\share\..\other", false)]
    [InlineData(@"//server/share", false)]
    [InlineData("", false)]
    public void PdfFolder_MustBeANetworkShare(string folder, bool ok) => Assert.Equal(ok, PdfFileName.IsNetworkFolder(folder));

    [Fact]
    public void PdfFileName_IsSafe_AndNeverEmpty()
    {
        var values = new Dictionary<string, string> { ["form"] = "Field Trip: Spring/Fall", ["id"] = "12", ["requester"] = "Taylor Teacher", ["date"] = "2026-12-02", ["title"] = "" };
        Assert.Equal("Field Trip Spring Fall - 12 - Taylor Teacher - 2026-12-02.pdf", PdfFileName.Make(null, values, 12));
        Assert.Equal("Field Trip Spring Fall - 2026-12-02.pdf", PdfFileName.Make("{form} - {title} - {date}", values, 12));
        Assert.Equal("Request 12.pdf", PdfFileName.Make("{title}", values, 12));
        Assert.Equal("_CON.pdf", PdfFileName.Make("CON", values, 12));
        Assert.Equal("a (3).pdf", PdfFileName.Numbered("a.pdf", 3));
        Assert.Equal(new[] { "name" }, PdfFileName.UnknownPlaceholders("{form} {name}"));
        var issues = DefinitionValidator.Validate(new WorkflowDefinition { Form = { SavePdfFolder = @"C:\temp", SavePdfName = "{who}", NotifyWhenDone = "office@school.org, [Business Office], nobody" } });
        Assert.Contains(issues, i => i.IsError && i.Message.Contains("is not a network folder"));
        Assert.Contains(issues, i => i.IsError && i.Message.Contains("{who}"));
        Assert.Contains(issues, i => i.IsError && i.Message.Contains("'nobody'"));
    }

    [Fact]
    public async Task SavingAPdf_NeverReplacesAFile()
    {
        var folder = Path.Combine(Path.GetTempPath(), "greenlight-pdf-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var first = await PdfExportService.WriteAsync(folder, "Trip.pdf", new byte[] { 1 }, default);
            var second = await PdfExportService.WriteAsync(folder, "Trip.pdf", new byte[] { 2 }, default);
            Assert.Equal(Path.Combine(folder, "Trip.pdf"), first);
            Assert.Equal(Path.Combine(folder, "Trip (2).pdf"), second);
            Assert.Equal(new byte[] { 1 }, await File.ReadAllBytesAsync(first));
            await Assert.ThrowsAsync<IOException>(() => PdfExportService.WriteAsync(Path.Combine(folder, "missing"), "x.pdf", new byte[] { 1 }, default));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public async Task PdfPass_CountsOnlyAPrintoutServedCleanly()
    {
        var passes = new PdfExportPasses();
        async Task<bool> Print(int status, bool rosterProblem = false, string path = "/Requests/Print/c7")
        {
            var pass = passes.Issue(7, "c7");
            var context = new DefaultHttpContext();
            context.Request.Method = "GET";
            context.Request.Path = path;
            context.Request.QueryString = new QueryString($"?{PdfExportPasses.Query}={pass}");
            await passes.InvokeAsync(context, () =>
            {
                context.Response.StatusCode = status;
                if (rosterProblem) context.Items[PdfExportPasses.RosterProblemItem] = true;
                return Task.CompletedTask;
            });
            return passes.PrintedCleanly(pass);
        }
        Assert.True(await Print(200));
        Assert.False(await Print(500));                        // error page
        Assert.False(await Print(302));                        // sent to sign-in
        Assert.False(await Print(404));
        Assert.False(await Print(200, rosterProblem: true));   // students would show as "Restricted"
        Assert.False(await Print(200, path: "/letterheads/3"));   // a picture, not the printout
        Assert.False(passes.PrintedCleanly("nope"));
    }

    [Fact]
    public async Task PdfPass_OpensOneRequestsPrintout_AndNothingElse()
    {
        var passes = new PdfExportPasses();
        var pass = passes.Issue(7, "c7");
        Assert.Equal(7, passes.RunFor(pass));
        Assert.Null(passes.RunFor("nope"));

        async Task<ClaimsPrincipal> Visit(string path, string? query = null, string? cookie = null, string method = "GET")
        {
            var context = new DefaultHttpContext();
            context.Request.Method = method;
            context.Request.Path = path;
            if (query is not null) context.Request.QueryString = new QueryString($"?{PdfExportPasses.Query}={query}");
            if (cookie is not null) context.Request.Headers.Cookie = $"{PdfExportPasses.Cookie}={cookie}";
            await passes.InvokeAsync(context, () => Task.CompletedTask);
            return context.User;
        }

        Assert.Equal(7, PdfExportPasses.RunOf(await Visit("/Requests/Print/c7", query: pass)));
        Assert.Equal(7, PdfExportPasses.RunOf(await Visit("/signatures/run/c7/sig", cookie: pass)));
        Assert.Equal(7, PdfExportPasses.RunOf(await Visit("/letterheads/3", cookie: pass)));
        Assert.Null(PdfExportPasses.RunOf(await Visit("/Requests/Print/c8", query: pass)));       // another request
        Assert.Null(PdfExportPasses.RunOf(await Visit("/Requests/Memo/c8/3", query: pass)));       // another request's memo
        Assert.Null(PdfExportPasses.RunOf(await Visit("/Requests/Detail/c7", query: pass)));      // not the printout
        Assert.Null(PdfExportPasses.RunOf(await Visit("/api/runs", cookie: pass)));
        Assert.Null(PdfExportPasses.RunOf(await Visit("/Requests/Print/c7", query: pass, method: "POST")));
        Assert.True(passes.PrintedCleanly(pass));      // the printout above answered 200
        passes.Revoke(pass);
        Assert.Null(PdfExportPasses.RunOf(await Visit("/Requests/Print/c7", query: pass)));

        // The pass's identity can view that one request and manage nothing.
        var who = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(PdfExportPasses.RunClaim, "7") }, PdfExportPasses.AuthType));
        var access = new AccessService(null!);
        Assert.True(await access.CanViewRunAsync(who, new WorkflowRun { Id = 7 }));
        Assert.False(await access.CanViewRunAsync(who, new WorkflowRun { Id = 8 }));
        Assert.False(await access.CanViewRunAsync(who, new WorkflowRun { Id = 7, IsTest = true }));

        // "Download PDF" on a test request's memo: that pass alone may open the test request.
        var testPass = passes.Issue(7, "c7", allowTest: true);
        var tester = await Visit("/Requests/Memo/c7/3", query: testPass);
        Assert.True(PdfExportPasses.MayOpenTest(tester));
        Assert.True(await access.CanViewRunAsync(tester, new WorkflowRun { Id = 7, IsTest = true }));
        Assert.False(await access.CanViewRunAsync(tester, new WorkflowRun { Id = 8, IsTest = true }));
        Assert.False(PdfExportPasses.MayOpenTest(await Visit("/Requests/Print/c7", query: passes.Issue(7, "c7"))));
    }

    [Fact]
    public void CatalogItemFields_AreReadAndMatchedLikeTicketFields()
    {
        using var doc = JsonDocument.Parse("""
            { "service_item": { "display_id": 42, "custom_fields": [
                { "name": "room_number", "label": "Room Number", "field_type": "custom_text" },
                { "name": "device", "label": "Device type", "field_type": "custom_dropdown", "choices": [["Laptop", "Laptop"], ["Tablet", "Tablet"]] } ] } }
            """);
        var fields = FreshserviceClient.ParseItemFields(doc.RootElement);
        Assert.Equal(new[] { "room_number", "device" }, fields.Select(f => f.Name));
        var notes = new List<string>();
        var matched = FreshserviceClient.MatchCustomFields(fields,
            new Dictionary<string, object?> { ["Room Number"] = "204", ["device type"] = "laptop", ["Color"] = "red" }, notes, null, "catalog item 42");
        Assert.Equal("204", matched["room_number"]);
        Assert.Equal("Laptop", matched["device"]);
        Assert.False(matched.ContainsKey("Color"));
        Assert.Contains(notes, n => n.Contains("“Color” is not a field on catalog item 42"));
    }

    [Fact]
    public void ChainPositions_MapToTheirSignatureLines()
    {
        var chain = new NodeDef { Id = "c", Type = NodeTypes.ApprovalChain, Label = "Approvals",
            Config = { ["departmentSource"] = "field", ["signs.1"] = "head_sig", ["signs.final"] = "note" } };
        var def = new WorkflowDefinition
        {
            Form = { Fields = { new FieldDef { Key = "head_sig", Label = "Head", Type = FieldTypes.Signature }, new FieldDef { Key = "note", Label = "Note", Type = FieldTypes.Text } } },
            Flow = { Nodes = { new NodeDef { Id = "start", Type = NodeTypes.Start }, chain } },
        };
        Dictionary<string, object?> At(int index) => new()
        {
            ["chain"] = new Dictionary<string, object?> { ["index"] = (decimal)index, ["steps"] = new List<object?> { new Dictionary<string, object?>(), new Dictionary<string, object?>(), new Dictionary<string, object?>() } },
        };
        Assert.Equal("1", ApproverSignatures.SlotNow(chain, At(0)));
        Assert.Equal("2", ApproverSignatures.SlotNow(chain, At(1)));
        Assert.Equal("final", ApproverSignatures.SlotNow(chain, At(2)));
        Assert.Equal("head_sig", ApproverSignatures.LineAt(def, chain, "1")!.Key);
        Assert.Null(ApproverSignatures.LineAt(def, chain, "2"));
        Assert.Equal("Signed by the approver at step 1 of “Approvals”.", ApproverSignatures.LockForRequester(def).Form.Fields[0].Help);
        // "note" is not a signature field: the checker says so.
        Assert.Contains(DefinitionValidator.Validate(def), i => i.IsError && i.Message.Contains("the line the final approver signs must be a Signature field"));
    }
}
