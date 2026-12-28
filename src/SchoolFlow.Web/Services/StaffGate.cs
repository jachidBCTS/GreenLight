using System.Collections.Concurrent;
using System.Security.Claims;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using SchoolFlow.Web.Data;

namespace SchoolFlow.Web.Services;

/// <summary>
/// Queue #157 (owner, Dec 28, 2026): only staff use the site, checked here as well as by Entra's "Assignment required", so a
/// changed Entra setting cannot let students or outsiders in. Staff = on the district's staff list, or on the "also allowed"
/// list (Admin → People and Roles), or named under Auth:Admins. When the staff list cannot be read, people it confirmed
/// before still get in. Off without a staff list, or with <c>Auth:StaffOnly</c> = false in the server's settings.
/// Nothing is stored about someone refused (they could be a student): their address is only kept in memory for admins.
/// </summary>
public sealed class StaffGate(IStaffDirectory staff, IConfiguration config, IServiceScopeFactory scopes, ILogger<StaffGate> log)
{
    public const string RefusedClaim = "schoolflow_not_staff";
    private static readonly TimeSpan KeepAllowed = TimeSpan.FromMinutes(10), KeepRefused = TimeSpan.FromMinutes(1);
    private readonly ConcurrentDictionary<string, (bool Allowed, DateTime Until)> _known = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, DateTime> _refused = new(StringComparer.OrdinalIgnoreCase);

    public bool SwitchedOff => config.GetValue("Auth:StaffOnly", true) == false;
    public bool IsOn => staff.IsConfigured && !SwitchedOff;

    /// <summary>Recently refused, newest first (since the site last started; at most 50).</summary>
    public List<(string Email, DateTime AtUtc)> Refused => _refused.OrderByDescending(r => r.Value).Take(50).Select(r => (r.Key, r.Value)).ToList();

    public static bool IsRefused(ClaimsPrincipal user) => user.HasClaim(c => c.Type == RefusedClaim);

    /// <summary>Forget what was decided about someone, after the "also allowed" list changed.</summary>
    public void Forget(string email)
    {
        _known.TryRemove(email, out _);
        _refused.TryRemove(email, out _);
    }

    public async Task<bool> AllowsAsync(string email, CancellationToken ct = default)
    {
        if (!IsOn) return true;
        if (email.Length == 0) return false;
        if (config.ConfiguredAdmins().Contains(email, StringComparer.OrdinalIgnoreCase)) return true;
        var now = DateTime.UtcNow;
        if (_known.TryGetValue(email, out var hit) && hit.Until > now) return hit.Allowed;
        var allowed = await DecideAsync(email, now, ct);
        if (_known.Count > 5000) _known.Clear();
        _known[email] = (allowed, now + (allowed ? KeepAllowed : KeepRefused));
        if (allowed) _refused.TryRemove(email, out _);
        else
        {
            if (_refused.Count >= 200) _refused.Clear();
            _refused[email] = now;
            log.LogWarning("Someone who is not on the staff list tried to sign in and was refused (see Admin → People and Roles)");
        }
        return allowed;
    }

    private async Task<bool> DecideAsync(string email, DateTime now, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        if (await db.StaffExceptions.AsNoTracking().AnyAsync(x => x.Email == email, ct)) return true;
        bool onList;
        try { onList = (await staff.FindByEmailAsync(email, ct)).Count > 0; }
        catch (Exception ex) when (ex is SqlException or InvalidOperationException or TimeoutException)
        {
            log.LogWarning(ex, "The staff list could not be read for the staff-only check; people it confirmed before are let in");
            return await db.Users.AsNoTracking().AnyAsync(u => u.Email == email && u.StaffConfirmedAt != null, ct);
        }
        // Remembered on the person's row (made at their first sign-in), for when the list cannot be read.
        await db.Users.Where(u => u.Email == email).ExecuteUpdateAsync(s => s.SetProperty(u => u.StaffConfirmedAt, onList ? now : (DateTime?)null), ct);
        return onList;
    }

    /// <summary>
    /// Middleware step after sign-in is read: someone who is not staff gets the "no access" page (403 for API calls) and
    /// nothing else. Signing out stays possible.
    /// </summary>
    public static async Task InvokeAsync(HttpContext context, Func<Task> next)
    {
        var path = context.Request.Path;
        if (!IsRefused(context.User) || path.StartsWithSegments("/Account/SignOut") || path.StartsWithSegments("/Error") || path.StartsWithSegments("/healthz")
            || path.StartsWithSegments("/Account/NotStaff") || path.StartsWithSegments("/Account/DevLogin"))
        {
            await next();
            return;
        }
        if (path.StartsWithSegments("/api"))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsJsonAsync(new { error = "Greenlight is for district staff only." });
            return;
        }
        context.Response.Redirect("/Account/NotStaff");
    }
}
