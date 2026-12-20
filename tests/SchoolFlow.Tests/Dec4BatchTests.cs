using SchoolFlow.Core;
using SchoolFlow.Core.Forms;
using SchoolFlow.Core.Workflows;

namespace SchoolFlow.Tests;

/// <summary>Queue #72 (letterhead library) and #73 (departments and schools by district).</summary>
public class Dec4BatchTests
{
    private static Dictionary<string, object?> Pick(long id) => new() { ["id"] = (decimal)id, ["name"] = "x" };

    private static readonly Dictionary<long, string> Departments = new() { [1] = "Academy", [2] = "Business Office", [3] = "Brownstone" };

    private static readonly PlaceDistricts Places = new(new Dictionary<long, string> { [10] = "BCSS" },
        new Dictionary<string, string> { ["BCTS"] = "BCTS", ["Bergen County Technical Schools"] = "BCTS", ["BCSS"] = "BCSS", ["Bergen County Special Services"] = "BCSS" },
        new Dictionary<long, string> { [1] = "BCTS", [3] = "BCSS" });   // Business Office: blank = both

    private static FormResult Eval(FormDefinition form, Dictionary<string, object?> input) =>
        FormEvaluator.Evaluate(form, input, departments: Departments, locations: new Dictionary<long, string> { [10] = "Bleshman" }, places: Places);

    [Fact]
    public void A_department_follows_the_district_chosen_on_the_form()
    {
        var form = new FormDefinition { Fields =
        {
            new FieldDef { Key = "dept", Label = "Department or school", Type = FieldTypes.Department, DistrictField = "district" },
            new FieldDef { Key = "district", Label = "District", Type = FieldTypes.Radio, Options = new() { "Bergen County Technical Schools", "Bergen County Special Services" } },
        } };
        Assert.True(Eval(form, new() { ["district"] = "Bergen County Technical Schools", ["dept"] = Pick(1) }).IsValid);
        var wrong = Eval(form, new() { ["district"] = "Bergen County Special Services", ["dept"] = Pick(1) });   // Academy is BCTS
        Assert.False(wrong.IsValid);
        Assert.Null(wrong.Values["dept"]);
        Assert.Contains("not in the chosen district", string.Join(" ", wrong.Fields["dept"].Errors));
        // Marked for both districts: offered whichever is chosen.
        Assert.True(Eval(form, new() { ["district"] = "Bergen County Special Services", ["dept"] = Pick(2) }).IsValid);
        // No district chosen yet: anything goes.
        Assert.True(Eval(form, new() { ["dept"] = Pick(3) }).IsValid);
    }

    [Fact]
    public void A_department_can_be_fixed_to_one_district_or_follow_a_location()
    {
        var fixedForm = new FormDefinition { Fields = { new FieldDef { Key = "dept", Label = "Dept", Type = FieldTypes.Department, District = "BCSS" } } };
        Assert.True(Eval(fixedForm, new() { ["dept"] = Pick(3) }).IsValid);
        Assert.False(Eval(fixedForm, new() { ["dept"] = Pick(1) }).IsValid);

        var fromLocation = new FormDefinition { Fields =
        {
            new FieldDef { Key = "where", Label = "Where", Type = FieldTypes.Location },
            new FieldDef { Key = "dept", Label = "Dept", Type = FieldTypes.Department, DistrictField = "where" },
        } };
        Assert.False(Eval(fromLocation, new() { ["where"] = Pick(10), ["dept"] = Pick(1) }).IsValid);   // Bleshman is BCSS
        Assert.True(Eval(fromLocation, new() { ["where"] = Pick(10), ["dept"] = Pick(3) }).IsValid);

        // A department answer's district is looked up among departments, not locations (same id 1 would be wrong).
        var fromDepartment = new FormDefinition { Fields =
        {
            new FieldDef { Key = "school", Label = "School", Type = FieldTypes.Department },
            new FieldDef { Key = "where", Label = "Where", Type = FieldTypes.Location, DistrictField = "school" },
        } };
        Assert.False(Eval(fromDepartment, new() { ["school"] = Pick(1), ["where"] = Pick(10) }).IsValid);  // Academy (BCTS) vs Bleshman (BCSS)
        Assert.True(Eval(fromDepartment, new() { ["school"] = Pick(3), ["where"] = Pick(10) }).IsValid);
    }

    [Fact]
    public void A_staff_answer_in_two_districts_matches_either()   // queue #137
    {
        var form = new FormDefinition { Fields =
        {
            new FieldDef { Key = "who", Label = "Who", Type = FieldTypes.Staff },
            new FieldDef { Key = "dept", Label = "Dept", Type = FieldTypes.Department, DistrictField = "who" },
        } };
        Dictionary<string, object?> Staff(string district) => new() { ["email"] = "pat.example@example.org", ["name"] = "Pat Example", ["district"] = district };
        Assert.True(Eval(form, new() { ["who"] = Staff("BCTS, Bergen County Special Services"), ["dept"] = Pick(1) }).IsValid);
        Assert.True(Eval(form, new() { ["who"] = Staff("BCTS, Bergen County Special Services"), ["dept"] = Pick(3) }).IsValid);
        Assert.False(Eval(form, new() { ["who"] = Staff("BCTS"), ["dept"] = Pick(3) }).IsValid);
    }

    [Fact]
    public void The_checker_knows_a_departments_district_field()
    {
        var def = new WorkflowDefinition();
        def.Form.Fields.Add(new FieldDef { Key = "dept", Label = "Dept", Type = FieldTypes.Department, DistrictField = "missing" });
        Assert.Contains(DefinitionValidator.Validate(def), i => i.Message.Contains("not a field on this form"));
    }

    [Fact]
    public void A_memo_keeps_the_letterhead_its_step_chose()
    {
        var node = new NodeDef { Id = "m", Type = "memo", Memo = new MemoDef { Letterhead = 7 } };
        var flow = new FlowDefinition { Nodes = { node } };
        var memo = Memos.Freeze(node, flow, new Dictionary<string, object?>(), new SchoolFlow.Core.Expressions.Scope(new Dictionary<string, object?>()), new HashSet<string>());
        Assert.Equal(7, memo.LetterheadId);
        var plain = new NodeDef { Id = "p", Type = "memo", Memo = new MemoDef() };
        Assert.Null(Memos.Freeze(plain, new FlowDefinition { Nodes = { plain } }, new Dictionary<string, object?>(), new SchoolFlow.Core.Expressions.Scope(new Dictionary<string, object?>()), new HashSet<string>()).LetterheadId);
    }

    [Fact]
    public void A_student_must_be_in_the_district_chosen_on_the_form()
    {
        // Queue #76. The roster holds full district names; the form's question may use either name.
        var students = new StudentDirectory(true, new Dictionary<string, StudentInfo>
        {
            ["1"] = new("1", "Maya", "Okafor", "Teterboro", "10", "Aerospace") { District = "Bergen County Technical Schools" },
            ["2"] = new("2", "Ana", "Ruiz", "Hackensack", "9", "") { District = "Bergen County Special Services" },
        });
        var form = new FormDefinition { Fields =
        {
            new FieldDef { Key = "district", Label = "District", Type = FieldTypes.Radio, Options = new() { "Bergen County Technical Schools", "Bergen County Special Services" } },
            new FieldDef { Key = "student", Label = "Student", Type = FieldTypes.Student, DistrictField = "district" },
        } };
        FormResult Pick(string district, string id) => FormEvaluator.Evaluate(form,
            new Dictionary<string, object?> { ["district"] = district, ["student"] = new Dictionary<string, object?> { ["id"] = id } }, students: students, places: Places);
        Assert.True(Pick("Bergen County Technical Schools", "1").IsValid);
        var wrong = Pick("Bergen County Special Services", "1");
        Assert.Contains("not in the chosen district", string.Join(" ", wrong.Fields["student"].Errors));
        Assert.Null(wrong.Values["student"]);
        Assert.True(Pick("Bergen County Special Services", "2").IsValid);
        var fixedForm = new FormDefinition { Fields = { new FieldDef { Key = "student", Label = "Student", Type = FieldTypes.Student, District = "BCSS" } } };
        Assert.False(FormEvaluator.Evaluate(fixedForm, new Dictionary<string, object?> { ["student"] = new Dictionary<string, object?> { ["id"] = "1" } }, students: students, places: Places).IsValid);
    }
}

public class SchoolNameTests
{
    [Fact]
    public async Task School_codes_show_as_names_but_access_still_uses_the_roster_value()
    {
        // Queue #77: the roster writes some schools as codes; people see the name from Students:SchoolNames.
        var roster = new SchoolFlow.Web.Services.NamedSchoolRoster(new SchoolFlow.Web.Services.SampleStudentRoster(),
            new Dictionary<string, string> { ["Teterboro"] = "TETO", ["  "] = "ignored" });
        var found = await roster.FindAsync(new[] { "20451", "20453" }, default);
        Assert.Equal("TETO", found["20451"].School);
        Assert.Equal("Teterboro", found["20451"].RosterSchool);
        Assert.Equal("Hackensack", found["20453"].School);           // no name set: shown as the roster writes it
        // "Own location" access matches the roster's value, not the name shown.
        var teterboroStaff = new SchoolFlow.Web.Services.StudentFilter(false, new[] { "Teterboro" }, Array.Empty<string>());
        Assert.True(teterboroStaff.Allows(found["20451"]));
        Assert.False(teterboroStaff.Allows(found["20453"]));
        var hits = await roster.SearchAsync(new[] { "Oka" }, 15, teterboroStaff, default);
        Assert.Equal("TETO", Assert.Single(hits).School);
    }
}
