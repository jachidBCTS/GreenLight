using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.EntityFrameworkCore;
using SchoolFlow.Web.Data;

namespace SchoolFlow.Web.Services;

/// <summary>
/// Queue #163: a page or API parameter that names a request in its address. The address holds the request's random code
/// (<see cref="WorkflowRun.PublicId"/>); the handler gets its number, or 0 (no such request) when nothing matches.
/// </summary>
[AttributeUsage(AttributeTargets.Parameter)]
public sealed class RunCodeAttribute() : ModelBinderAttribute(typeof(RunCodeBinder));

public sealed class RunCodeBinder(AppDbContext db) : IModelBinder
{
    public async Task BindModelAsync(ModelBindingContext context) =>
        context.Result = ModelBindingResult.Success(
            await RunCodes.ResolveAsync(db, context.ValueProvider.GetValue(context.ModelName).FirstValue, context.HttpContext.RequestAborted));
}

public static class RunCodes
{
    /// <summary>
    /// The request a code names, or 0. Links sent before codes used the number: those still work until the site goes
    /// live (owner, Dec 28, 2026), then read as missing. Whoever follows one still needs access to the request.
    /// </summary>
    public static async Task<int> ResolveAsync(AppDbContext db, string? text, CancellationToken ct)
    {
        text = (text ?? "").Trim().ToLowerInvariant();
        if (text.Length == 32) return await db.Runs.AsNoTracking().Where(r => r.PublicId == text).Select(r => r.Id).FirstOrDefaultAsync(ct);
        return int.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number)
            && !await db.Settings.AsNoTracking().AnyAsync(s => s.Key == GoLiveService.LiveSinceKey, ct) ? number : 0;
    }

    /// <summary>A notification's link as it should be opened now: one saved with the number becomes the code (the notification is the person's own).</summary>
    public static async Task<string> RefreshAsync(AppDbContext db, string link, CancellationToken ct)
    {
        const string page = "/Requests/Detail/";
        if (!link.StartsWith(page, StringComparison.Ordinal) || !int.TryParse(link[page.Length..], out var id)) return link;
        return await db.Runs.AsNoTracking().Where(r => r.Id == id).Select(r => r.PublicId).FirstOrDefaultAsync(ct) is string code ? WorkflowRun.UrlOf(code) : link;
    }
}
