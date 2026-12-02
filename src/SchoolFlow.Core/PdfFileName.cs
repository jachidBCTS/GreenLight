using System.Text;
using System.Text.RegularExpressions;

namespace SchoolFlow.Core;

/// <summary>
/// Names and places for PDFs saved to a network folder (queue #51): the folder must be a network share
/// (\\server\share\...), and the file name comes from a pattern with a few placeholders, made safe for Windows.
/// </summary>
public static class PdfFileName
{
    public const string DefaultPattern = "{form} - {id} - {requester} - {date}";
    public static readonly string[] Placeholders = { "form", "id", "title", "requester", "department", "date" };
    private static readonly Regex Placeholder = new(@"\{([^{}]*)\}");
    private static readonly Regex Unc = new(@"^\\\\[^\\/:*?""<>|\s][^\\/:*?""<>|]*\\[^\\/:*?""<>|]+(\\[^\\/:*?""<>|]+)*\\?$");

    /// <summary>A network share path such as \\imageserver\ingest\Greenlight (no drive letters, no "..").</summary>
    public static bool IsNetworkFolder(string? folder) =>
        folder is { Length: > 0 and <= 240 } && Unc.IsMatch(folder.Trim()) && !folder.Split('\\').Any(p => p is "." or "..");

    /// <summary>Placeholders in a pattern that are not known, e.g. "{name}".</summary>
    public static List<string> UnknownPlaceholders(string? pattern) =>
        Placeholder.Matches(pattern ?? "").Select(m => m.Groups[1].Value.Trim().ToLowerInvariant())
            .Where(p => !Placeholders.Contains(p)).Distinct().ToList();

    /// <summary>The file name (with .pdf) for a request; never empty, never a path, at most 150 characters before ".pdf".</summary>
    public static string Make(string? pattern, IReadOnlyDictionary<string, string> values, int id)
    {
        if (string.IsNullOrWhiteSpace(pattern)) pattern = DefaultPattern;
        var text = Placeholder.Replace(pattern, m => values.TryGetValue(m.Groups[1].Value.Trim().ToLowerInvariant(), out var v) ? v : "");
        var clean = new StringBuilder();
        foreach (var c in text)
            clean.Append(char.IsControl(c) || "<>:\"/\\|?*".Contains(c) ? ' ' : c);
        var name = Regex.Replace(clean.ToString(), @"\s+", " ").Trim().Trim('.', ' ', '-');
        // Doubled separators left by empty placeholders ("Form -  - 2026") read as one.
        name = Regex.Replace(name, @"(\s*-\s*){2,}", " - ").Trim().Trim('.', ' ', '-');
        if (name.Length > 150) name = name[..150].TrimEnd('.', ' ');
        if (name.Length == 0) name = $"Request {id}";
        // Names Windows keeps for devices.
        if (Regex.IsMatch(name, @"^(CON|PRN|AUX|NUL|COM\d|LPT\d)(\..*)?$", RegexOptions.IgnoreCase)) name = "_" + name;
        if (name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) name = name[..^4].TrimEnd('.', ' ');
        return name + ".pdf";
    }

    /// <summary>"name.pdf", "name (2).pdf", … for the nth try at a free name.</summary>
    public static string Numbered(string fileName, int n) =>
        n <= 1 ? fileName : $"{fileName[..^4]} ({n}).pdf";
}
