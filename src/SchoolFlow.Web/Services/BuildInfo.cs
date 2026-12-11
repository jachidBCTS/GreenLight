using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;

namespace SchoolFlow.Web.Services;

/// <summary>
/// Queue #116: which Greenlight build is running, read from the stamps CI puts into the package
/// (<c>BuildRunNumber</c>, <c>BuildCommit</c>, <c>BuildDate</c> in SchoolFlow.Web.csproj), and the .NET version.
/// </summary>
public static class BuildInfo
{
    public sealed record Info(string? RunNumber, string? Commit, DateTime? BuiltUtc, string DotNet);

    private static readonly Lazy<Info> Current = new(Read);

    public static Info Get() => Current.Value;

    private static Info Read()
    {
        var assembly = typeof(BuildInfo).Assembly;
        string? Meta(string key) => assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == key)?.Value is { Length: > 0 } v ? v : null;
        DateTime? built = DateTime.TryParse(Meta("BuildDate"), CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var d) ? d : null;
        return new Info(Meta("BuildRunNumber"), Meta("BuildCommit"), built, RuntimeInformation.FrameworkDescription);
    }

    /// <summary>The first 7 characters of the commit, as GitHub shows it.</summary>
    public static string? ShortCommit(string? commit) => commit is { Length: > 7 } ? commit[..7] : commit;
}
