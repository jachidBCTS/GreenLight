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
    // ---- GSA per diem rates on the travel form ---------------------------------------------------

    private async Task<SchoolFlow.Core.Forms.FormResult> EvaluateTravelAsync(Action<Dictionary<string, object?>> change, IPerDiemSource? source = null)
    {
        await using var db = Db();
        var workflow = await db.Workflows.SingleAsync(w => w.Name == "Request for Work Related Travel");
        var dept = await db.Departments.SingleAsync(d => d.Name == "Science");
        var input = new Dictionary<string, object?>
        {
            ["request_date"] = "2027-01-15", ["employee_name"] = "T Teacher", ["district"] = "Bergen County Technical Schools",
            ["department"] = new Dictionary<string, object?> { ["id"] = (decimal)dept.Id, ["name"] = "Science" },
            ["event_title"] = "Convention", ["location"] = "Princeton", ["dest_zip"] = "08540-1234",
            ["from_date"] = "2027-02-27", ["to_date"] = "2027-03-02", ["paid_by"] = new List<object?> { "BOE" }, ["reason_a"] = "x",
            ["claiming_meals"] = true,
            ["lodging_nights"] = 3m, ["lodging_rate"] = 215m, ["lodging_rooms"] = 1m,
            ["gsa"] = new Dictionary<string, object?> { ["meals"] = 999m },          // the browser cannot set the rates
        };
        change(input);
        var (form, _) = await Service(db, perDiem: source).SubmitFormAsync(workflow, input, "t@school.org", "T Teacher", default);
        return form;
    }

    [Fact]
    public async Task PerDiem_FillsTheMealRates_AndCapsTheHotelAtTheHighestMonthOfTheStay()
    {
        var form = await EvaluateTravelAsync(_ => { });
        var gsa = (Dictionary<string, object?>)form.Values["gsa"]!;
        Assert.Equal(59m, gsa["meals"]);
        Assert.Equal(44.25m, gsa["first_last_day"]);                     // 75% on the first and last day
        Assert.Equal(220m, gsa["lodging"]);                              // nights in February ($200) and March ($220): the higher
        Assert.Equal("08540", gsa["zip"]);
        Assert.Equal(2027m, gsa["fiscal_year"]);
        Assert.Equal(44.25m, form.Values["meal_first_rate"]);
        Assert.Equal(59m, form.Values["meal_day_rate"]);
        Assert.Equal(44.25m, form.Values["meal_last"]);
        Assert.Empty(form.Fields["lodging_rate"].Errors);                // $215 is under $220

        var over = await EvaluateTravelAsync(i => i["lodging_rate"] = 230m);
        Assert.Contains("more than the per diem hotel limit", over.Fields["lodging_rate"].Errors.Single());
        var conference = await EvaluateTravelAsync(i => { i["lodging_rate"] = 230m; i["conference_hotel"] = true; });
        Assert.Empty(conference.Fields["lodging_rate"].Errors);          // the conference hotel may cost more…
        Assert.Contains("required", conference.Fields["documents"].Errors.Single());   // …with documentation

        var badZip = await EvaluateTravelAsync(i => i["dest_zip"] = "8540");
        Assert.Contains("5-digit", badZip.Fields["dest_zip"].Errors.Single());
        Assert.Null(badZip.Values["gsa"]);
    }

    [Fact]
    public async Task PerDiem_WhenGsaCannotBeReached_UsesTheStandardRate_AndFlagsTheRequest()
    {
        var (runId, values) = await SubmitTravelAsync("Bergen County Technical Schools", input => { input["dest_zip"] = "99999"; input["lodging_rate"] = 100m; });
        var gsa = (Dictionary<string, object?>)values["gsa"]!;
        Assert.Equal("fallback", gsa["source"]);
        Assert.Equal(68m, gsa["meals"]);                                // the standard rate kept under Admin → Rates
        Assert.Equal(110m, gsa["lodging"]);
        await using var db = Db();
        Assert.Contains(await db.RunEvents.Where(e => e.RunId == runId).ToListAsync(),
            e => e.Kind == "warning" && e.Message.Contains("standard rate was used"));
        Assert.StartsWith("Standard rate used", Ui.PerDiemText(gsa));
    }

    [Fact]
    public async Task PerDiem_LooksEachPlaceUpOnce()
    {
        var source = new FixedPerDiem();
        await EvaluateTravelAsync(_ => { }, source);
        Assert.Equal(1, source.Calls);
        // A stay across 30 September needs both fiscal years.
        var split = new FixedPerDiem();
        await EvaluateTravelAsync(i => { i["dest_zip"] = "10001"; i["from_date"] = "2027-09-29"; i["to_date"] = "2027-10-02"; }, split);
        Assert.Equal(2, split.Calls);
    }

    /// <summary>Like GSA: rates only up to a given fiscal year; later years are "not published" (null).</summary>
    private sealed class PublishedThrough : IPerDiemSource
    {
        private readonly int _last;
        public List<int> Asked { get; } = new();
        public PublishedThrough(int last) => _last = last;
        public string Source => "gsa";
        public Task<SchoolFlow.Core.Forms.PerDiemArea?> GetAsync(string zip, int fiscalYear, CancellationToken ct)
        {
            Asked.Add(fiscalYear);
            return Task.FromResult(fiscalYear > _last ? null : new SchoolFlow.Core.Forms.PerDiemArea("Princeton", "Mercer", "NJ", 59m + fiscalYear - 2026,
                Enumerable.Range(1, 12).ToDictionary(m => m, m => 200m), false));
        }
    }

    [Fact]
    public async Task PerDiem_ForAYearGsaHasNotPublished_BlocksTheRequest_OnlyWhenMealsOrAHotelAreClaimed()
    {
        var current = SchoolFlow.Core.Forms.PerDiemDirectory.FiscalYear(DateTime.Today);
        void NextOctober(Dictionary<string, object?> i) { i["from_date"] = $"{current}-10-12"; i["to_date"] = $"{current}-10-14"; }   // fiscal year current + 1

        // Meals and a hotel claimed: GSA's own rates for that year are needed, and it has not published them.
        var source = new PublishedThrough(current);
        var claimed = await EvaluateTravelAsync(NextOctober, source);
        var error = Assert.Single(claimed.Fields["gsa"].Errors);
        Assert.Contains($"fiscal year {current + 1} (travel from October 1, {current})", error);
        Assert.False(claimed.IsValid);
        var shown = (Dictionary<string, object?>)claimed.Values["gsa"]!;
        Assert.Equal((decimal)current, shown["rates_year"]);                 // last year's rates are shown for reference
        Assert.Contains("for reference", (string)shown["note"]!);
        Assert.Equal(new[] { current + 1, current }, source.Asked.ToArray());

        // Persons are fixed at 1 (queue #63): clearing them does not get round GSA's missing year while meals are claimed.
        var cleared = await EvaluateTravelAsync(i =>
        {
            NextOctober(i);
            foreach (var key in new[] { "meal_first_people", "meal_days", "meal_day_people", "meal_last_people", "lodging_nights", "lodging_rate", "lodging_rooms" }) i[key] = null;
        }, new PublishedThrough(current));
        Assert.Single(cleared.Fields["gsa"].Errors);

        // No meals claimed (the tick box cleared) and no hotel: the per diem box is not needed and no meals are counted.
        var none = await EvaluateTravelAsync(i =>
        {
            NextOctober(i);
            i["claiming_meals"] = false;
            foreach (var key in new[] { "lodging_nights", "lodging_rate" }) i[key] = null;
        }, new PublishedThrough(current));
        Assert.Empty(none.Fields["gsa"].Errors);
        Assert.Empty(none.Fields["claiming_meals"].Errors);
        Assert.Equal((0m, 0m, 0m), ((decimal)none.Values["meal_first"]!, (decimal)none.Values["meal_full"]!, (decimal)none.Values["meal_last"]!));

        // Once GSA publishes the year, its own rates are used and the request can be submitted.
        var published = await EvaluateTravelAsync(NextOctober, new PublishedThrough(current + 1));
        Assert.Empty(published.Fields["gsa"].Errors);
        var own = (Dictionary<string, object?>)published.Values["gsa"]!;
        Assert.False(own.ContainsKey("rates_year"));
        Assert.Equal(59m + current + 1 - 2026, own["meals"]);
    }

    [Fact]
    public void GsaReply_IsRead()
    {
        var reply = System.Text.Json.JsonDocument.Parse("""
            { "request": null, "errors": [], "rates": [ { "oconus": false, "state": "NJ", "year": 2027, "isOconus": "false",
              "rate": [ { "city": "Princeton / Trenton", "county": "Mercer", "standardRate": "false", "meals": 74, "zip": "08540",
                "months": { "month": [ { "value": 165, "number": 1, "short": "Jan", "long": "January" }, { "value": 190, "number": 5, "short": "May", "long": "May" } ] } } ] } ] }
            """);
        var area = GsaPerDiemClient.Parse(reply.RootElement)!;
        Assert.Equal(("Princeton / Trenton", "Mercer", "NJ", 74m, false), (area.City, area.County, area.State, area.Meals, area.StandardRate));
        Assert.Equal(190m, area.LodgingByMonth[5]);
        Assert.Null(GsaPerDiemClient.Parse(System.Text.Json.JsonDocument.Parse("""{ "rates": [] }""").RootElement));
        Assert.Equal(2027, SchoolFlow.Core.Forms.PerDiemDirectory.FiscalYear(new DateTime(2026, 10, 1)));
        Assert.Equal(2026, SchoolFlow.Core.Forms.PerDiemDirectory.FiscalYear(new DateTime(2026, 9, 30)));
    }

    [Theory]
    [InlineData("dbo.BergenFormsStudents", true)]
    [InlineData("[Student Info].dbo.[Roster View]", true)]
    [InlineData("Roster", true)]
    [InlineData("dbo.Students; DROP TABLE x", false)]
    [InlineData("dbo.Students--", false)]
    public void RosterViewName_MustBeAPlainName(string view, bool ok)
    {
        var made = Record.Exception(() => new SqlServerStudentRoster("Server=x;Database=y;Integrated Security=True", view));
        Assert.Equal(ok, made is null);
    }

    [Fact]
    public void RosterColumns_CanBeNamedLikeTheDistrictsView()
    {
        var columns = new Dictionary<string, string?> { ["StudentId"] = "StudentNumber", ["School"] = "Location", ["Academy"] = "[Academy or Major]" };
        Assert.Null(Record.Exception(() => new SqlServerStudentRoster("Server=x;Database=y;Integrated Security=True", "dbo.ActiveStudents", columns)));
        columns["Grade"] = "Grade]; DROP TABLE x;--";
        Assert.NotNull(Record.Exception(() => new SqlServerStudentRoster("Server=x;Database=y;Integrated Security=True", "dbo.ActiveStudents", columns)));
    }

    // ---- Dec 1 batch: international per diem (#41), request title (#44) ---------------------------

    private async Task SeedForeignRatesAsync()
    {
        await using var db = Db();
        SeedData.EnsureExampleForeignRates(db);
    }

    [Fact]
    public async Task ForeignPerDiem_UsesTheStateDepartmentRates_ForADestinationOutsideTheUS()
    {
        await SeedForeignRatesAsync();
        // Paris: $300/$150 to March 31, then $380/$160 from April 1.
        var form = await EvaluateTravelAsync(i => { i["dest_where"] = "Outside the US"; i["dest_place"] = " paris,  FRANCE "; i["from_date"] = "2027-03-30"; i["to_date"] = "2027-04-02"; });
        var rates = (Dictionary<string, object?>)form.Values["gsa"]!;
        Assert.Equal("state", rates["source"]);
        Assert.Equal("Paris", rates["city"]);
        Assert.Equal("France", rates["country"]);
        Assert.Equal(380m, rates["lodging"]);                            // the highest night of the stay
        Assert.Equal(160m, rates["meals"]);
        Assert.Equal(120m, rates["first_last_day"]);
        Assert.Null(form.Values["dest_zip"]);                            // hidden, so not kept
        Assert.Empty(form.Fields["gsa"].Errors);
        Assert.Empty(form.Fields["lodging_rate"].Errors);
        Assert.Contains("State Department", Ui.PerDiemText(rates));

        // A city without a rate of its own: the country's "other places" rate.
        var lyon = (Dictionary<string, object?>)(await EvaluateTravelAsync(i => { i["dest_where"] = "Outside the US"; i["dest_place"] = "Lyon, France"; })).Values["gsa"]!;
        Assert.Equal(160m, lyon["lodging"]);
        Assert.Equal("", lyon["city"]);
        Assert.Contains("other places in France", (string)lyon["note"]!);

        // A place that is not on the list cannot be submitted while meals or a hotel are claimed.
        var nowhere = await EvaluateTravelAsync(i => { i["dest_where"] = "Outside the US"; i["dest_place"] = "Atlantis"; });
        Assert.Equal("not_found", ((Dictionary<string, object?>)nowhere.Values["gsa"]!)["source"]);
        Assert.Contains("not in the State Department's list", nowhere.Fields["gsa"].Errors.Single());
        Assert.False(nowhere.IsValid);
    }

    [Fact]
    public async Task ForeignPerDiem_BeforeAnyRatesAreUploaded_AsksForAnAdministrator()
    {
        var form = await EvaluateTravelAsync(i => { i["dest_where"] = "Outside the US"; i["dest_place"] = "Paris, France"; });
        Assert.Contains("have not been loaded", form.Fields["gsa"].Errors.Single());
    }

    [Fact]
    public async Task ForeignPerDiem_Suggestions_FindPlacesByCityOrCountry()
    {
        await SeedForeignRatesAsync();
        await using var db = Db();
        var store = new ForeignPerDiemStore(db, new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions()));
        Assert.Equal("Paris, France", (await store.SearchAsync("par", default)).First());
        Assert.Contains("Japan (other places)", await store.SearchAsync("japan", default));
        Assert.Contains("Toronto, Ontario, Canada", await store.SearchAsync("toronto", default));
        var table = await store.LoadAsync();
        Assert.Equal("Toronto, Ontario", table.Find("Toronto, Ontario, Canada")!.Location);
        Assert.True(table.Find("Kyoto, Japan")!.IsOther);
        Assert.Null(table.Find("Paris, Texas"));
    }

    [Fact]
    public void ForeignPerDiemFile_ReadsTheTable_ByItsHeadings()
    {
        var csv = "Foreign Per Diem Rates\n\nCountry Name,Post Name,Season Begin,Season End,Maximum Lodging Rate,M&IE Rate,Maximum Per Diem Rate,Effective Date\n"
            + "FRANCE,Paris,01/01,03/31,\"$300\",150,450,12/01/2026\nFRANCE,Paris,04/01,12/31,380,160,540,12/01/2026\nFRANCE,[Other],1/1,12/31,160,110,270,12/01/2026\n,,,,,,,\nBAD ROW,,,,x,y,,\n";
        var read = ForeignPerDiemFile.Parse(ForeignPerDiemFile.ReadCsv(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(csv))));
        Assert.Null(read.Error);
        Assert.Equal(3, read.Rows.Count);
        Assert.Equal(1, read.Skipped);
        Assert.Equal((401, 1231, 380m, 160m), (read.Rows[1].SeasonStart, read.Rows[1].SeasonEnd, read.Rows[1].Lodging, read.Rows[1].Meals));
        Assert.Equal(new DateTime(2026, 12, 1), read.Rows[0].EffectiveDate);

        // Meals and incidentals in two columns (as the Defense Department's tables have them) are added up.
        var split = "COUNTRY,LOCATION,SEASON START,SEASON END,LODGING,LOCAL MEALS,LOCAL INCIDENTALS,PROPORTIONAL MEALS\nJAPAN,TOKYO,01/01,12/31,280,120,25,60\n";
        Assert.Equal(145m, ForeignPerDiemFile.Parse(ForeignPerDiemFile.ReadCsv(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(split)))).Rows.Single().Meals);

        var xml = "<rates><record><country_name>CANADA</country_name><post_name>Toronto, Ontario</post_name><season_start_date>01/01</season_start_date>"
            + "<season_end_date>12/31</season_end_date><lodging_rate>250</lodging_rate><mie_rate>120</mie_rate></record>"
            + "<record><country_name>CANADA</country_name><post_name>[Other]</post_name><season_start_date>01/01</season_start_date>"
            + "<season_end_date>12/31</season_end_date><lodging_rate>150</lodging_rate><mie_rate>95</mie_rate></record></rates>";
        var fromXml = ForeignPerDiemFile.Read(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(xml)), "rates.xml");
        Assert.Null(fromXml.Error);
        Assert.Equal(2, fromXml.Rows.Count);
        Assert.Equal("Toronto, Ontario", fromXml.Rows[0].Location);

        Assert.NotNull(ForeignPerDiemFile.Read(new MemoryStream(System.Text.Encoding.UTF8.GetBytes("a,b\n1,2\n")), "x.csv").Error);
        Assert.NotNull(ForeignPerDiemFile.Read(new MemoryStream(new byte[] { 1, 2 }), "x.pdf").Error);
    }

    [Fact]
    public void ForeignSeasons_CanRunOverNewYear()
    {
        var winter = new ForeignSeason(1101, 331, 100m, 50m);
        Assert.True(winter.Covers(new DateTime(2027, 12, 25)));
        Assert.True(winter.Covers(new DateTime(2027, 2, 1)));
        Assert.False(winter.Covers(new DateTime(2027, 7, 4)));
    }

    [Fact]
    public async Task RequestTitle_IsKept_AndNamesTheRequestInEmails()
    {
        var (runId, context) = await SubmitTravelAsync("Bergen County Technical Schools", i => i["_title"] = "  NJ   convention\n– March ");
        Assert.False(context.ContainsKey("_title"));                    // kept on the request, not with the answers
        await using var db = Db();
        var run = await db.Runs.SingleAsync(r => r.Id == runId);
        Assert.Equal("NJ convention – March", run.Title);
        Assert.Equal($"NJ convention – March (Request for Work Related Travel #{runId})", run.Label);
        var approval = await db.Notifications.FirstAsync(n => n.Title.StartsWith("Approval needed"));
        Assert.Contains("NJ convention – March", approval.Title);
        Assert.Equal(new string('x', 120), WorkflowRun.CleanTitle(new string('x', 300)));
        Assert.Equal("", WorkflowRun.CleanTitle(null));
    }

    [Fact]
    public void TravelImportFile_MatchesTheStarterTemplate()
    {
        // The skill example (copied into the update package's templates folder) is the travel form for sites with an older one.
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "CLAUDE.md"))) dir = dir.Parent;
        Assert.NotNull(dir);
        using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(dir!.FullName, ".claude", "skills", "greenlight-form-designer", "examples", "work-related-travel.json")));
        var file = Json.Serialize(Json.ParseDefinition(doc.RootElement.GetProperty("definition").GetRawText()));
        Assert.Equal(Json.Serialize(Json.ParseDefinition(SeedData.Templates.Single(t => t.Name == "Travel").Json)), file);
    }

    [Fact]
    public void HomeInstructionImportFile_PassesTheChecks_AndTakesMemoNamesFromTheStaffList()
    {
        // Queue #65: the Home Instruction form (skill example, copied into the update package's templates folder), TO/FROM from the staff list.
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "CLAUDE.md"))) dir = dir.Parent;
        using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(dir!.FullName, ".claude", "skills", "greenlight-form-designer", "examples", "home-instruction-notification.json")));
        var def = Json.ParseDefinition(doc.RootElement.GetProperty("definition").GetRawText());
        var issues = DefinitionValidator.Validate(def);
        Assert.DoesNotContain(issues, i => i.IsError);
        Assert.DoesNotContain(issues, i => i.Severity == "warning");
        var memo = def.Flow.Nodes.Single(n => n.Type == NodeTypes.Memo).Memo!;
        Assert.Equal(("[Assistant Superintendent]", "[Special Ed Supervisor]"), (memo.ToPeople, memo.FromPeople));
        // Memo TO/FROM teams count as used (checker, Admin → Teams).
        Assert.Contains("Assistant Superintendent", WorkflowEngine.TeamsNamedBy(def));
        Assert.Contains("Special Ed Supervisor", WorkflowEngine.TeamsNamedBy(def));
        Assert.Contains("INITIALS(student_name)", memo.Re);
    }
}
