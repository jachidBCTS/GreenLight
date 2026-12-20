using System.Text.RegularExpressions;

namespace SchoolFlow.Core;

/// <summary>The one email-shape check and the one district-domain check (queue #153).</summary>
public static class Emails
{
    private static readonly Regex Shape = new(@"^[^@\s]+@[^@\s]+\.[^@\s]+$", RegexOptions.Compiled, TimeSpan.FromMilliseconds(100));

    /// <summary>Looks like name@domain.tld (callers check the length themselves).</summary>
    public static bool IsEmail(string text) => Shape.IsMatch(text);

    /// <summary>Whether an address uses one of the district domains; any address when none are set.</summary>
    public static bool DomainAllowed(string email, IEnumerable<string>? domains)
    {
        if (domains is null || !domains.Any()) return true;
        var at = email.LastIndexOf('@');
        return at > 0 && domains.Contains(email[(at + 1)..].Trim(), StringComparer.OrdinalIgnoreCase);
    }
}
