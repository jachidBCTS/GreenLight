using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using SchoolFlow.Web.Data;
using SchoolFlow.Web.Services;

namespace SchoolFlow.Web.Pages.Admin;

/// <summary>Queue #162: upload, watch, replace or remove the training videos.</summary>
[RequestSizeLimit(30_000_000)]
public class TrainingModel(TrainingVideos videos, AuditService audit, AppDbContext db) : PageModel
{
    public sealed record Row(string Kind, string Title, string Where, string? Url, long Size, DateTime? SavedUtc);

    public List<Row> Rows { get; private set; } = new();

    public void OnGet() => Rows = new[]
    {
        (TrainingVideos.Staff, "Video for staff", "Everyone sees it at the top of the Help page. Home shows a link to it until each person hides it."),
        (TrainingVideos.Admin, "Video for admins", "Only admins see it, at the top of the Help page and here."),
    }.Select(v => (v, File: videos.Find(v.Item1))).Select(x => new Row(x.v.Item1, x.v.Item2, x.v.Item3, videos.Url(x.v.Item1), x.File?.Length ?? 0, x.File?.LastWriteTimeUtc)).ToList();

    public async Task<IActionResult> OnPostUploadAsync(string? kind, IFormFile? file, CancellationToken ct)
    {
        if (!TrainingVideos.IsKind(kind)) return NotFound();
        var problem = await videos.SaveAsync(kind!, file, ct);
        if (problem is null)
        {
            audit.Record(User, "training.uploaded", $"Training video ({kind})", $"{AttachmentService.DisplaySize(file!.Length)}.");
            await db.SaveChangesAsync(ct);
        }
        TempData["Flash"] = problem ?? "Video saved.";
        TempData["FlashKind"] = problem is null ? "ok" : "bad";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostRemoveAsync(string? kind, CancellationToken ct)
    {
        if (!TrainingVideos.IsKind(kind)) return NotFound();
        videos.Remove(kind!);
        audit.Record(User, "training.removed", $"Training video ({kind})", "");
        await db.SaveChangesAsync(ct);
        TempData["Flash"] = "Video removed.";
        return RedirectToPage();
    }
}
