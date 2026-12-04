using Microsoft.EntityFrameworkCore;
using SchoolFlow.Core.Workflows;
using SchoolFlow.Web.Data;

namespace SchoolFlow.Web.Services;

/// <summary>
/// Site-wide choices an admin makes on Admin → Settings (queue #35/#36, Dec 1, 2026), kept as rows in
/// <see cref="AppSetting"/> so no database change is needed:
/// the district name shown in emails (so the app can be set up for other districts), the email choice
/// new people start with, the reminder/escalation days a workflow step uses when its own boxes are blank, and
/// who staff should contact for help (shown on the Help page; queue #78, Dec 4, 2026).
/// </summary>
public static class SiteSettings
{
    public const string DistrictNameKey = "site.districtName";
    public const string DefaultDigestKey = "email.defaultDigestMinute";
    public const string RemindDaysKey = "followUp.remindDays";
    public const string EscalateDaysKey = "followUp.escalateDays";
    public const string HelpContactKey = "site.helpContact";
    public const int MaxDistrictName = 120;

    public sealed record Values(string DistrictName, int? DefaultDigestMinute, int RemindDays, int EscalateDays, string HelpContact = "");

    /// <summary>The district name last read from the database, for emails sent when the database cannot be reached.</summary>
    public static string LastDistrictName { get; private set; } = "";

    /// <summary>The half-hour steps people can choose for their daily summary (6 AM–6 PM), shared with the Notifications page.</summary>
    public static IEnumerable<int> DigestMinutes => Enumerable.Range(0, 25).Select(i => 6 * 60 + i * 30);

    public static async Task<Values> LoadAsync(AppDbContext db, CancellationToken ct = default)
    {
        var keys = new[] { DistrictNameKey, DefaultDigestKey, RemindDaysKey, EscalateDaysKey, HelpContactKey };
        var rows = await db.Settings.AsNoTracking().Where(s => keys.Contains(s.Key)).ToDictionaryAsync(s => s.Key, s => s.Value, ct);
        string Get(string key) => rows.TryGetValue(key, out var v) ? v : "";
        var district = Get(DistrictNameKey).Trim();
        LastDistrictName = district;
        return new Values(district, ParseDigest(Get(DefaultDigestKey)),
            ParseDays(Get(RemindDaysKey)) ?? WorkflowEngine.DefaultRemindDays, ParseDays(Get(EscalateDaysKey)) ?? 0, Get(HelpContactKey).Trim());
    }

    public static async Task<string> DistrictNameAsync(AppDbContext db, CancellationToken ct = default) => (await LoadAsync(db, ct)).DistrictName;

    public static async Task<int?> DefaultDigestMinuteAsync(AppDbContext db, CancellationToken ct = default) => (await LoadAsync(db, ct)).DefaultDigestMinute;

    public static async Task SaveAsync(AppDbContext db, Values values, string by, CancellationToken ct = default)
    {
        var name = values.DistrictName.Trim();
        if (name.Length > MaxDistrictName) name = name[..MaxDistrictName];
        await SetAsync(db, DistrictNameKey, name, by, ct);
        var contact = values.HelpContact.Trim();
        await SetAsync(db, HelpContactKey, contact.Length > MaxDistrictName ? contact[..MaxDistrictName] : contact, by, ct);
        await SetAsync(db, DefaultDigestKey, values.DefaultDigestMinute?.ToString() ?? "", by, ct);
        await SetAsync(db, RemindDaysKey, Math.Clamp(values.RemindDays, 0, 60).ToString(), by, ct);
        await SetAsync(db, EscalateDaysKey, Math.Clamp(values.EscalateDays, 0, 60).ToString(), by, ct);
        await db.SaveChangesAsync(ct);
        LastDistrictName = name;
    }

    private static async Task SetAsync(AppDbContext db, string key, string value, string by, CancellationToken ct)
    {
        var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == key, ct);
        if (row is null) db.Settings.Add(row = new AppSetting { Key = key });
        if (row.Value == value && row.UpdatedAt != default) return;
        row.Value = value;
        row.UpdatedAt = DateTime.UtcNow;
        row.UpdatedBy = by.Length > 0 ? by : "admin";
    }

    /// <summary>A stored summary time, or null for "right away" (also for anything not one of the offered times).</summary>
    public static int? ParseDigest(string? text) =>
        int.TryParse(text, out var m) && DigestMinutes.Contains(m) ? m : null;

    private static int? ParseDays(string text) =>
        int.TryParse(text, out var n) && n >= 0 && n <= 60 ? n : null;
}
