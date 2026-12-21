using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using SchoolFlow.Web.Data;
using SchoolFlow.Web.Services;

namespace SchoolFlow.Web.Pages.Admin;

/// <summary>
/// The letterhead library (queue #72, owner Dec 4, 2026): admins upload the district's letterheads here; each form
/// (builder → Settings) and each memo step picks one from a dropdown.
/// </summary>
[RequestFormLimits(MultipartBodyLengthLimit = Letterhead.MaxBytes + 64 * 1024)]
[RequestSizeLimit(Letterhead.MaxBytes + 64 * 1024)]
public class LetterheadsModel : PageModel
{
    private readonly AppDbContext _db;
    private readonly AuditService _audit;

    public LetterheadsModel(AppDbContext db, AuditService audit)
    {
        _db = db;
        _audit = audit;
    }

    public sealed record Row(int Id, string Name, string FileName, string Url, int KiloBytes, List<string> Forms, List<string> Memos);
    public List<Row> List { get; private set; } = new();
    /// <summary>How many workflows use a letterhead (as their form's, or in a memo step).</summary>
    public int Forms(Row row) => row.Forms.Union(row.Memos).Count();

    public async Task OnGetAsync(CancellationToken ct)
    {
        var rows = await _db.Letterheads.AsNoTracking().OrderBy(l => l.Name)
            .Select(l => new { l.Id, l.Name, l.FileName, l.UpdatedAt, Size = l.Data.Length }).ToListAsync(ct);
        var forms = await _db.Workflows.AsNoTracking().Where(w => w.LetterheadId != null).Select(w => new { w.Name, w.LetterheadId }).ToListAsync(ct);
        var memos = await WorkflowUsage.ScanAsync(_db, MemoLetterheads, ct: ct);
        List = rows.Select(l => new Row(l.Id, l.Name, l.FileName, Letterhead.UrlFor(l.Id, l.UpdatedAt), (l.Size + 1023) / 1024,
            forms.Where(w => w.LetterheadId == l.Id).Select(w => w.Name).OrderBy(n => n).ToList(),
            memos.Where(w => w.Used.Contains(l.Id)).Select(w => w.Name).OrderBy(n => n).ToList())).ToList();
    }

    /// <summary>Scan fix: requests whose memos (made, kept with the request) show this letterhead.</summary>
    public static async Task<List<int>> RequestsWithMemosOnAsync(AppDbContext db, int letterheadId, CancellationToken ct = default)
    {
        // A text search narrows it down; each memo found is then read to be sure.
        var text = "\"letterheadId\":" + letterheadId;
        var memos = await db.RunMemos.AsNoTracking().Where(m => m.ContentJson.Contains(text)).Select(m => new { m.RunId, m.ContentJson }).ToListAsync(ct);
        return memos.Where(m =>
        {
            try { return System.Text.Json.JsonSerializer.Deserialize<SchoolFlow.Core.Workflows.FrozenMemo>(m.ContentJson, SchoolFlow.Core.Json.Options)?.LetterheadId == letterheadId; }
            catch (System.Text.Json.JsonException) { return false; }
        }).Select(m => m.RunId).Distinct().OrderBy(i => i).ToList();
    }

    /// <summary>The letterheads the definition's memo steps pick.</summary>
    private static IEnumerable<int> MemoLetterheads(SchoolFlow.Core.WorkflowDefinition def) => def.Flow.Nodes.Select(n => n.Memo?.Letterhead).OfType<int>();

    public async Task<IActionResult> OnPostAddAsync(string? name, IFormFile? file, CancellationToken ct)
    {
        name = (name ?? "").Trim();
        if (name.Length == 0 || name.Length > 200) return Fail("Give the letterhead a name (up to 200 characters).");
        if (await _db.Letterheads.AnyAsync(l => l.Name == name, ct)) return Fail($"There is already a letterhead called “{name}”.");
        var (image, error) = await ReadAsync(file, ct);
        if (image is null) return Fail(error!);
        image.Name = name;
        _db.Letterheads.Add(image);
        _audit.Record(User, "letterhead.added", name, $"Uploaded “{image.FileName}” ({image.Data.Length / 1024} KB).");
        await _db.SaveChangesAsync(ct);
        TempData["Flash"] = $"Added {name}. Choose it on a form in the builder's Settings tab.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostSaveAsync(int id, string? name, IFormFile? file, CancellationToken ct)
    {
        var row = await _db.Letterheads.FirstOrDefaultAsync(l => l.Id == id, ct);
        if (row is null) return NotFound();
        name = (name ?? "").Trim();
        if (name.Length == 0 || name.Length > 200) return Fail("Give the letterhead a name (up to 200 characters).");
        if (await _db.Letterheads.AnyAsync(l => l.Name == name && l.Id != id, ct)) return Fail($"There is already a letterhead called “{name}”.");
        if (name != row.Name)
        {
            _audit.Record(User, "letterhead.renamed", name, $"Renamed from “{row.Name}”.");
            row.Name = name;
        }
        if (file is { Length: > 0 })
        {
            var (image, error) = await ReadAsync(file, ct);
            if (image is null) return Fail(error!);
            row.ContentType = image.ContentType;
            row.Data = image.Data;
            row.FileName = image.FileName;
            row.UpdatedAt = image.UpdatedAt;
            row.UpdatedBy = image.UpdatedBy;
            _audit.Record(User, "letterhead.replaced", name, $"New picture “{image.FileName}” ({image.Data.Length / 1024} KB); every form using it shows the new one.");
        }
        await _db.SaveChangesAsync(ct);
        TempData["Flash"] = $"Saved {name}.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostRemoveAsync(int id, CancellationToken ct)
    {
        var row = await _db.Letterheads.FirstOrDefaultAsync(l => l.Id == id, ct);
        if (row is null) return NotFound();
        var users = (await _db.Workflows.AsNoTracking().Where(w => w.LetterheadId == id).Select(w => w.Name).ToListAsync(ct))
            .Union(await WorkflowUsage.NamesAsync(_db, d => MemoLetterheads(d).Contains(id), ct)).ToList();
        if (users.Count > 0) return Fail($"“{row.Name}” is in use: {string.Join(", ", users)}. Choose another letterhead there first.");
        var memoRequests = await RequestsWithMemosOnAsync(_db, id, ct);
        if (memoRequests.Count > 0)
            return Fail($"“{row.Name}” is on memos already made for {memoRequests.Count} request{(memoRequests.Count == 1 ? "" : "s")} "
                + $"(#{string.Join(", #", memoRequests.Take(10))}{(memoRequests.Count > 10 ? ", …" : "")}), so it is kept for them.");
        _db.Letterheads.Remove(row);
        _audit.Record(User, "letterhead.removed", row.Name, "Removed from the library.");
        await _db.SaveChangesAsync(ct);
        TempData["Flash"] = $"Removed {row.Name}.";
        return RedirectToPage();
    }

    private async Task<(LetterheadImage? Image, string? Error)> ReadAsync(IFormFile? file, CancellationToken ct)
    {
        if (file is null || file.Length == 0) return (null, "Choose an image file.");
        if (file.Length > Letterhead.MaxBytes) return (null, "The image is too large (2 MB at most). Save it smaller, e.g. as a JPEG about 1600 pixels wide.");
        using var buffer = new MemoryStream();
        await file.CopyToAsync(buffer, ct);
        var bytes = buffer.ToArray();
        var type = Letterhead.ContentTypeOf(bytes);
        if (type is null) return (null, "That is not a PNG, JPEG, GIF or WebP image.");
        var fileName = Path.GetFileName(file.FileName ?? "letterhead");
        if (fileName.Length > 200) fileName = fileName[^200..];
        return (new LetterheadImage { ContentType = type, Data = bytes, FileName = fileName, UpdatedAt = DateTime.UtcNow, UpdatedBy = User.Email() }, null);
    }

    private IActionResult Fail(string message)
    {
        TempData["Flash"] = message;
        TempData["FlashKind"] = "bad";
        return RedirectToPage();
    }
}
