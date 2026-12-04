using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SchoolFlow.Web.Data;

namespace SchoolFlow.Web.Services;

/// <summary>Letterheads from the library (queue #72): where they are served, and which files are accepted.</summary>
public static class Letterhead
{
    public const int MaxBytes = 2 * 1024 * 1024;

    /// <summary>The address of a letterhead; the time stamp changes the address whenever the image changes.</summary>
    public static string UrlFor(int letterheadId, DateTime updatedAt) => $"/letterheads/{letterheadId}?v={updatedAt.Ticks:x}";

    /// <summary>The image type from the file's first bytes (never from its name): PNG, JPEG, GIF or WebP; null otherwise. SVG is refused (it can carry script).</summary>
    public static string? ContentTypeOf(byte[] b)
    {
        if (b.Length > 8 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47) return "image/png";
        if (b.Length > 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) return "image/jpeg";
        if (b.Length > 6 && b[0] == 'G' && b[1] == 'I' && b[2] == 'F' && b[3] == '8') return "image/gif";
        if (b.Length > 12 && b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F' && b[8] == 'W' && b[9] == 'E' && b[10] == 'B' && b[11] == 'P') return "image/webp";
        return null;
    }

    /// <summary>A letterhead's address, or null when there is none with that id.</summary>
    public static async Task<string?> UrlOfAsync(AppDbContext db, int? letterheadId, CancellationToken ct = default)
    {
        if (letterheadId is not int id) return null;
        return await db.Letterheads.AsNoTracking().Where(i => i.Id == id).Select(i => (DateTime?)i.UpdatedAt).FirstOrDefaultAsync(ct) is DateTime at
            ? UrlFor(id, at) : null;
    }

    /// <summary>The letterhead address a workflow's form uses, or null when it has none.</summary>
    public static async Task<string?> UrlAsync(AppDbContext db, int workflowId, CancellationToken ct = default) =>
        await UrlOfAsync(db, await db.Workflows.AsNoTracking().Where(w => w.Id == workflowId).Select(w => w.LetterheadId).FirstOrDefaultAsync(ct), ct);

    /// <summary>The library for dropdowns: id, name and address, by name.</summary>
    public static async Task<List<Choice>> ChoicesAsync(AppDbContext db, CancellationToken ct = default) =>
        (await db.Letterheads.AsNoTracking().OrderBy(l => l.Name).Select(l => new { l.Id, l.Name, l.UpdatedAt }).ToListAsync(ct))
            .Select(l => new Choice(l.Id, l.Name, UrlFor(l.Id, l.UpdatedAt))).ToList();

    public sealed record Choice(int Id, string Name, string Url);
}

/// <summary>Serves letterheads to anyone signed in (they are a school's letterhead, not private).</summary>
[ApiController]
[Authorize]
public sealed class LetterheadController : ControllerBase
{
    private readonly AppDbContext _db;
    public LetterheadController(AppDbContext db) => _db = db;

    [HttpGet("/letterheads/{id:int}")]
    public async Task<IActionResult> Get(int id, CancellationToken ct)
    {
        var image = await _db.Letterheads.AsNoTracking().FirstOrDefaultAsync(i => i.Id == id, ct);
        if (image is null) return NotFound();
        // The address changes with every new image, so the browser may keep it.
        Response.Headers.CacheControl = "private, max-age=604800";
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        return File(image.Data, image.ContentType);
    }
}
