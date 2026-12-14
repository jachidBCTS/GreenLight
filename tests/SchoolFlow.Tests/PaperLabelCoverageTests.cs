using System.Text.Json;
using SchoolFlow.Core;

namespace SchoolFlow.Tests;

/// <summary>
/// Queue #120: the browser test checks that, on a paper-look form, every field's label stays level with its box even
/// when a line appears under the box. It uses tests/e2e/fixtures/paper-every-field.json; this fails when a field type
/// is added to the app without being added there, so new field types get the same check.
/// </summary>
public class PaperLabelCoverageTests
{
    [Fact]
    public void Every_field_type_is_on_the_paper_label_test_form()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "tests", "e2e", "fixtures", "paper-every-field.json"))) dir = dir.Parent;
        Assert.NotNull(dir);
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir!.FullName, "tests", "e2e", "fixtures", "paper-every-field.json")));
        var used = doc.RootElement.GetProperty("form").GetProperty("fields").EnumerateArray()
            .Select(f => f.GetProperty("type").GetString()).ToHashSet();
        var missing = FieldTypes.All.Where(t => !used.Contains(t)).ToList();
        Assert.True(missing.Count == 0, "Add these field types to tests/e2e/fixtures/paper-every-field.json: " + string.Join(", ", missing));
    }
}
