using System.Security.Claims;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using SchoolFlow.Web.Data;

namespace SchoolFlow.Web.Services;

/// <summary>
/// Queue #29 (Nov 29, 2026): an administrator sees the site as a given staff member would — which forms,
/// requests and approvals they get — to answer "why can't I see this?". Admins only (owner's choice).
/// <list type="bullet">
/// <item>Read only: while viewing, anything that would change something is refused (every non-GET, and the
///   few GET addresses that write), apart from stopping and signing out.</item>
/// <item>Student details are always shown as "Restricted" while viewing, so an admin never sees more
///   than they could on their own (they may have no student access of their own).</item>
/// <item>Starting and stopping are written to the audit log. It ends after an hour on its own.</item>
/// </list>
/// The choice is kept in a cookie the server encrypts and that only works for the admin who set it.
/// </summary>
public sealed class ViewAsService
{
    public const string CookieName = "sf_viewas";
    public static readonly TimeSpan Lasts = TimeSpan.FromHours(1);
    private const string ItemKey = "SchoolFlow.ViewAs";
    private readonly IDataProtector _protector;
    private readonly IConfiguration _config;

    public ViewAsService(IDataProtectionProvider protection, IConfiguration config)
    {
        _protector = protection.CreateProtector("SchoolFlow.ViewAs.v1");
        _config = config;
    }

    /// <summary>Set on a request made while viewing as someone.</summary>
    public sealed record Session(ClaimsPrincipal Admin, string AdminEmail, string AdminName, string TargetEmail, string TargetName, DateTime EndsUtc);

    public static Session? Current(HttpContext context) => context.Items.TryGetValue(ItemKey, out var s) ? s as Session : null;

    /// <summary>
    /// True while the current request is being shown as someone else. Flows with the request's async work,
    /// so the student checks (which have no access to the request) can see it.
    /// </summary>
    public static bool Active => _active.Value;
    private static readonly AsyncLocal<bool> _active = new();

    public void Start(HttpContext context, string adminEmail, string targetEmail)
    {
        var ends = DateTime.UtcNow + Lasts;
        var value = _protector.Protect($"{adminEmail}\n{targetEmail}\n{ends.Ticks}");
        context.Response.Cookies.Append(CookieName, value, new CookieOptions
        {
            HttpOnly = true, Secure = context.Request.IsHttps, SameSite = SameSiteMode.Strict, IsEssential = true, Path = "/",
        });
    }

    public static void Stop(HttpContext context) => context.Response.Cookies.Delete(CookieName, new CookieOptions { Path = "/" });

    /// <summary>Paths that may be used while viewing as someone even though they are not plain reads.</summary>
    public static bool AlwaysAllowed(PathString path) =>
        path.StartsWithSegments("/Account/StopViewAs") || path.StartsWithSegments("/Account/SignOut")
        // Live form checking (defaults, shown/hidden fields) only reads; saving stays blocked.
        || path.Equals("/api/forms/evaluate", StringComparison.OrdinalIgnoreCase)
        // "Earlier request" fields (#107): the list and the answers a pick fills in only read (never student data).
        || path.Equals("/api/forms/link-choices", StringComparison.OrdinalIgnoreCase)
        || path.Equals("/api/forms/link-fill", StringComparison.OrdinalIgnoreCase)
        || IsTaskEvaluate(path.Value);

    private static bool IsTaskEvaluate(string? path) =>
        path is not null && System.Text.RegularExpressions.Regex.IsMatch(path, @"^/api/tasks/[0-9]+/evaluate/?$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>GET addresses that change something (they mark a notification read, write the audit log, or show the person's own signature).</summary>
    private static bool WritingGet(HttpRequest request) =>
        request.Query.ContainsKey("handler")
        || (request.Path.StartsWithSegments("/Notifications") && request.Query.ContainsKey("open"))
        || request.Path.StartsWithSegments("/signatures/mine");

    /// <summary>Middleware step, after sign-in is read and before anything is authorised.</summary>
    public async Task InvokeAsync(HttpContext context, Func<Task> next)
    {
        if (!context.Request.Cookies.TryGetValue(CookieName, out var raw) || context.User.Identity?.IsAuthenticated != true)
        {
            await next();
            return;
        }
        var session = await ResolveAsync(context, raw);
        if (session is null)
        {
            Stop(context); // expired, or not this admin's: forget it quietly
            await next();
            return;
        }

        var request = context.Request;
        var reading = HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method);
        if (!AlwaysAllowed(request.Path) && (!reading || WritingGet(request)))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            var message = $"Read only: you are viewing Greenlight as {session.TargetName}. Stop viewing as them (the bar at the top) to make changes.";
            if (request.Path.StartsWithSegments("/api"))
            {
                context.Response.ContentType = "application/json; charset=utf-8";
                await context.Response.WriteAsync(System.Text.Json.JsonSerializer.Serialize(new { error = message }));
            }
            else
            {
                context.Response.ContentType = "text/plain; charset=utf-8";
                await context.Response.WriteAsync(message);
            }
            return;
        }

        context.Items[ItemKey] = session;
        context.User = await PrincipalForAsync(context, session);
        _active.Value = true;
        try { await next(); }
        finally { _active.Value = false; }
    }

    private async Task<Session?> ResolveAsync(HttpContext context, string raw)
    {
        string[] parts;
        try { parts = _protector.Unprotect(raw).Split('\n'); }
        catch (System.Security.Cryptography.CryptographicException) { return null; }
        if (parts.Length != 3 || !long.TryParse(parts[2], out var ticks)) return null;
        var ends = new DateTime(ticks, DateTimeKind.Utc);
        var admin = context.User;
        // Only the admin who started it, while they are still an admin, and only for an hour.
        if (ends < DateTime.UtcNow || !admin.IsAdmin() || admin.Email() != parts[0]) return null;
        var db = context.RequestServices.GetRequiredService<AppDbContext>();
        var target = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Email == parts[1]);
        if (target is null) return null;
        return new Session(admin, parts[0], admin.DisplayName(), target.Email, target.Name.Length > 0 ? target.Name : target.Email, ends);
    }

    /// <summary>
    /// The person as the site would see them: their email and name, the Entra groups and app role from their
    /// last sign-in, and the role worked out the same way as at sign-in.
    /// </summary>
    private async Task<ClaimsPrincipal> PrincipalForAsync(HttpContext context, Session session)
    {
        var db = context.RequestServices.GetRequiredService<AppDbContext>();
        var user = await db.Users.AsNoTracking().FirstAsync(u => u.Email == session.TargetEmail);
        var groups = user.Groups.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(g => g.Trim().ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);
        var configuredAdmin = (_config.GetSection("Auth:Admins").Get<string[]>() ?? Array.Empty<string>())
            .Any(a => string.Equals(a?.Trim(), user.Email, StringComparison.OrdinalIgnoreCase));
        var grants = await context.RequestServices.GetRequiredService<GroupDirectory>().RoleGrantsAsync();
        var role = RoleResolver.Resolve(Array.IndexOf(Roles.All, user.Role) >= 0 ? user.Role : Roles.Staff, configuredAdmin, user.EntraRole, groups, grants).Role;

        var identity = new ClaimsIdentity("ViewAs", "name", ClaimTypes.Role);
        identity.AddClaim(new Claim("preferred_username", user.Email));
        identity.AddClaim(new Claim("name", session.TargetName));
        foreach (var g in groups) identity.AddClaim(new Claim("groups", g));
        if (user.EntraRole.Length > 0) identity.AddClaim(new Claim("roles", user.EntraRole));
        identity.AddClaim(new Claim("schoolflow_role_loaded", "1"));
        identity.AddClaim(new Claim(ClaimTypes.Role, role));
        return new ClaimsPrincipal(identity);
    }
}
