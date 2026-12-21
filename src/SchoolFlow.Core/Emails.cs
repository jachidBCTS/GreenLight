namespace SchoolFlow.Core;

/// <summary>The one email-shape check and the one district-domain check (queue #153).</summary>
public static class Emails
{
    /// <summary>The longest address there can be.</summary>
    public const int MaxLength = 320;

    /// <summary>
    /// Looks like name@domain.tld: one @, no spaces, a dot inside the domain, at most 320 characters. Scan fix: checked
    /// in one pass instead of a regex, so very long text can never time it out (a 500).
    /// </summary>
    public static bool IsEmail(string? text)
    {
        if (string.IsNullOrEmpty(text) || text.Length > MaxLength) return false;
        var at = -1;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (char.IsWhiteSpace(c)) return false;
            if (c == '@')
            {
                if (at >= 0) return false;
                at = i;
            }
        }
        if (at <= 0) return false;
        // The same as the old pattern [^@\s]+\.[^@\s]+ after the @: a dot with something on both sides.
        for (var i = at + 2; i < text.Length - 1; i++)
            if (text[i] == '.') return true;
        return false;
    }

    /// <summary>Whether an address uses one of the district domains; any address when none are set.</summary>
    public static bool DomainAllowed(string email, IEnumerable<string>? domains)
    {
        if (domains is null || !domains.Any()) return true;
        var at = email.LastIndexOf('@');
        return at > 0 && domains.Contains(email[(at + 1)..].Trim(), StringComparer.OrdinalIgnoreCase);
    }
}
