using Microsoft.AspNetCore.Mvc;
using SchoolFlow.Core;
using SchoolFlow.Core.Freshservice;
using SchoolFlow.Core.Workflows;
using SchoolFlow.Web.Data;
using SchoolFlow.Web.Services;

namespace SchoolFlow.Web.Pages.Requests;

/// <summary>
/// A clean, printable record of one request: its answers and signatures, without the approvals list or history
/// (queue #96). Same access rule and same data as the request page. Once the request is complete it can also be
/// printed with its memos first (<c>?with=memo</c>), or downloaded as one PDF with its memos and attachments
/// (<c>?handler=Pdf</c>; the server's Edge prints <c>?with=all</c>).
/// </summary>
public class PrintModel : DetailModel
{
    private readonly AppDbContext _db;

    public PrintModel(AppDbContext db, RunService runs, IFreshserviceClient freshservice, IConfiguration config, AccessService access, AuditService audit,
        SchoolCalendar calendar, IStudentRoster roster)
        : base(db, runs, freshservice, config, access, audit, calendar, roster)
    {
        _db = db;
        LayoutLikeForm = true; // queue #103: answers laid out like the form
    }

    /// <summary>The finished memos printed before the request, each with its own letterhead.</summary>
    public List<(MemoView View, string? Letterhead)> PrintedMemos { get; } = new();
    /// <summary>For the combined PDF: the request's files, and whether each is added after the printout.</summary>
    public List<(string Name, bool Added)> Files { get; } = new();
    public bool WithFiles { get; private set; }
    public string? PdfError { get; private set; }

    /// <summary>The three printouts are offered once the request is complete; before that, just the request.</summary>
    public static bool OffersChoices(WorkflowRun run) => run.Status == RunStatus.Completed;

    /// <summary>The request's files in the order it lists them: (attachment id, file name).</summary>
    public List<(string Id, string Name)> FileList() =>
        Fields.Where(f => f.Files is not null).SelectMany(f => f.Files!)
            .Select(f => (Id: Uri.UnescapeDataString(f.Url.StartsWith("/files/", StringComparison.Ordinal) ? f.Url["/files/".Length..] : ""), f.Name))
            .Where(f => f.Id.Length > 0).DistinctBy(f => f.Id).ToList();

    private async Task FillAsync(string? with, string? skip)
    {
        if (!OffersChoices(Run) || with is not ("memo" or "all")) return;
        foreach (var view in MemoViews.Where(v => v.Row.Status == RunMemoStatus.Final))
            PrintedMemos.Add((view, await Letterhead.UrlOfAsync(_db, view.Made.LetterheadId) ?? LetterheadUrl));
        if (with != "all") return;
        WithFiles = true;
        var skipped = (skip ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet();
        foreach (var (id, name) in FileList()) Files.Add((name, PdfBundle.CanAdd(name) && !skipped.Contains(id)));
    }

    public override async Task<IActionResult> OnGetAsync(int id, CancellationToken ct)
    {
        if (!await LoadAsync(id)) return NotFound();
        await FillAsync(Request.Query["with"], Request.Query["skip"]);
        return Page();
    }

    /// <summary>"Memo, request and attachments": one PDF made by the server (queue #96).</summary>
    public async Task<IActionResult> OnGetPdfAsync(int id, CancellationToken ct)
    {
        if (!await LoadAsync(id)) return NotFound();
        if (!OffersChoices(Run) || PdfExportPasses.RunOf(User) is not null) return NotFound();
        await FillAsync("memo", null);
        if (!SeesStudents)
        {
            PdfError = "The PDF shows the student details, which you cannot see. Use “Print” instead.";
            return Page();
        }
        using var lease = MemoModel.PdfLimit.AttemptAcquire(User.Email());
        if (!lease.IsAcquired)
        {
            PdfError = "Too many PDFs in a short time. Wait a minute and try again, or use “Print” instead.";
            return Page();
        }
        try
        {
            var pdf = await HttpContext.RequestServices.GetRequiredService<PdfExportService>()
                .BundlePdfAsync(Run.Id, Run.IsTest, FileList(), HttpContext.RequestServices.GetRequiredService<AttachmentService>(), ct);
            var name = PdfFileName.Make($"{Run.WorkflowName} - {Run.Id} - complete".Replace("{", "(").Replace("}", ")"), new Dictionary<string, string>(), Run.Id);
            return File(pdf, "application/pdf", name);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or System.ComponentModel.Win32Exception or HttpRequestException or PdfSharp.PdfSharpException)
        {
            PdfError = "The PDF could not be made: " + ex.Message + " Use “Print” and choose “Save as PDF” instead.";
            return Page();
        }
    }
}
