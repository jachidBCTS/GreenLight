using System.Text;
using System.Text.Json;
using SchoolFlow.Core;
using SchoolFlow.Core.Expressions;
using SchoolFlow.Core.Workflows;

namespace SchoolFlow.Tests;

/// <summary>
/// Queue #75: the form designer skill (.claude/skills/greenlight-form-designer) must keep up with the app. These fail
/// when a field type, step type or formula function is added without updating the skill, or when an example stops
/// passing the checker. Run with SF_WRITE_SKILL=1 to rewrite reference/functions.md from the code.
/// </summary>
public class FormDesignerSkillTests
{
    internal static string SkillDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, ".claude", "skills", "greenlight-form-designer"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, ".claude", "skills", "greenlight-form-designer");
    }

    private static string FunctionsMarkdown()
    {
        var md = new StringBuilder("# Formula functions\n\nGenerated from the app's function list (`FormDesignerSkillTests`). Names are not case-sensitive.\n");
        foreach (var group in Functions.Catalog.GroupBy(f => f.Category))
        {
            md.Append("\n## ").Append(group.Key).Append("\n\n| Function | What it does |\n|---|---|\n");
            foreach (var f in group) md.Append("| `").Append(f.Signature.Replace("|", "\\|")).Append("` | ").Append(f.Description.Replace("|", "\\|")).Append(" |\n");
        }
        return md.ToString();
    }

    [Fact]
    public void The_function_list_matches_the_app()
    {
        var path = Path.Combine(SkillDir(), "reference", "functions.md");
        var expected = FunctionsMarkdown();
        if (Environment.GetEnvironmentVariable("SF_WRITE_SKILL") == "1") File.WriteAllText(path, expected);
        Assert.Equal(expected, File.ReadAllText(path).ReplaceLineEndings("\n"));
    }

    [Fact]
    public void The_reference_describes_every_field_and_step_type()
    {
        var format = File.ReadAllText(Path.Combine(SkillDir(), "reference", "format.md"));
        foreach (var type in FieldTypes.All) Assert.True(format.Contains($"| `{type}` |"), $"format.md does not describe the field type '{type}'.");
        foreach (var type in NodeTypes.All) Assert.True(format.Contains($"| `{type}` |"), $"format.md does not describe the step type '{type}'.");
        foreach (var name in DefinitionValidator.Reserved) Assert.True(format.Contains(name), $"format.md does not list the reserved name '{name}'.");
    }

    [Fact]
    public void Every_example_imports_without_errors()
    {
        var files = Directory.GetFiles(Path.Combine(SkillDir(), "examples"), "*.json");
        Assert.NotEmpty(files);
        foreach (var file in files)
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            Assert.True(doc.RootElement.TryGetProperty("schoolflow", out _), Path.GetFileName(file));
            var def = Json.ParseDefinition(doc.RootElement.GetProperty("definition").GetRawText());
            var errors = DefinitionValidator.Validate(def).Where(i => i.IsError).Select(i => i.Message).ToList();
            Assert.True(errors.Count == 0, Path.GetFileName(file) + ": " + string.Join(" | ", errors));
        }
    }
}
