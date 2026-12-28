using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace SchoolFlow.Web.Services;

/// <summary>
/// Queue #162 (owner, Dec 28, 2026): two how-to videos an admin uploads (Admin → Training Videos): one for everyone (Help
/// page, link on Home) and one for admins only. Kept as files next to the uploads, never in the public repository.
/// </summary>
public sealed class TrainingVideos(AttachmentSettings uploads)
{
    public const string Staff = "staff", Admin = "admin";
    /// <summary>Just under what IIS accepts without changing its settings (30,000,000 bytes, the whole form included).</summary>
    public const long MaxBytes = 28L * 1024 * 1024;
    private string Folder => Path.Combine(uploads.Folder, "training");

    public static bool IsKind(string? kind) => kind is Staff or Admin;

    private string PathOf(string kind) => IsKind(kind) ? Path.Combine(Folder, kind + ".mp4") : throw new ArgumentException("Unknown video.", nameof(kind));

    public FileInfo? Find(string kind) => IsKind(kind) && new FileInfo(PathOf(kind)) is { Exists: true } file ? file : null;

    /// <summary>The video's address (it changes with the file, so a replaced video is not served from the browser's memory), or null.</summary>
    public string? Url(string kind) => Find(kind) is { } file ? $"/training/{kind}?v={file.LastWriteTimeUtc.Ticks}" : null;

    /// <summary>Saves an upload; returns the problem in plain words, or null.</summary>
    public async Task<string?> SaveAsync(string kind, IFormFile? file, CancellationToken ct)
    {
        if (file is null || file.Length == 0) return "Choose an MP4 video.";
        if (file.Length > MaxBytes) return $"The video is too large ({MaxBytes / 1024 / 1024} MB at most).";
        await using var input = file.OpenReadStream();
        var head = new byte[12];
        if (await input.ReadAtLeastAsync(head, head.Length, throwOnEndOfStream: false, ct) < head.Length || !head.AsSpan(4, 4).SequenceEqual("ftyp"u8))
            return "That is not an MP4 video. Export or save it as .mp4.";
        input.Position = 0;
        Directory.CreateDirectory(Folder);
        // Written beside it first, so a broken upload never replaces a working video.
        var temp = Path.Combine(Folder, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            await using (var output = File.Create(temp)) await input.CopyToAsync(output, ct);
            File.Move(temp, PathOf(kind), overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "The video could not be saved on the server (it may be playing for someone right now). Try again in a minute.";
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        return null;
    }

    public void Remove(string kind) => Find(kind)?.Delete();
}

[Authorize]
public sealed class TrainingController(TrainingVideos videos) : Controller
{
    [HttpGet("/training/{kind}")]
    public IActionResult Video(string kind)
    {
        if (kind == TrainingVideos.Admin && !User.IsAdmin()) return NotFound();
        if (videos.Find(kind) is not { } file) return NotFound();
        Response.Headers.CacheControl = "private, max-age=86400";
        return PhysicalFile(file.FullName, "video/mp4", enableRangeProcessing: true);   // lets the player skip ahead
    }
}
