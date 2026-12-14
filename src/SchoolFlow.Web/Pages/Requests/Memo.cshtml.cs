using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SchoolFlow.Core;
using SchoolFlow.Core.Freshservice;
using SchoolFlow.Core.Workflows;
using SchoolFlow.Web.Data;
using SchoolFlow.Web.Services;

namespace SchoolFlow.Web.Pages.Requests;

/// <summary>
/// A memo a "Make memo" step made (queue #58), laid out for printing and for the PDF. Same access rule as the request:
/// student details are worked out from the roster now, and only for people who may see the request's students.
/// </summary>
public class MemoModel : DetailModel
{
    private readonly AppDbContext _db;
    /// <summary>"Download PDF" starts the server's Edge: each person gets 3 at once, then one more every 20 seconds.</summary>
    internal static readonly System.Threading.RateLimiting.PartitionedRateLimiter<string> PdfLimit =
        System.Threading.RateLimiting.PartitionedRateLimiter.Create<string, string>(who =>
            System.Threading.RateLimiting.RateLimitPartition.GetTokenBucketLimiter(who, _ => new System.Threading.RateLimiting.TokenBucketRateLimiterOptions
            {
                TokenLimit = 3, TokensPerPeriod = 1, ReplenishmentPeriod = TimeSpan.FromSeconds(20), QueueLimit = 0, AutoReplenishment = true,
            }));

    public MemoModel(AppDbContext db, RunService runs, IFreshserviceClient freshservice, IConfiguration config, AccessService access, AuditService audit,
        SchoolCalendar calendar, IStudentRoster roster)
        : base(db, runs, freshservice, config, access, audit, calendar, roster) => _db = db;

    public RunMemo Memo { get; private set; } = null!;
    public MemoView View { get; private set; } = new();
    public FrozenMemo Made => View.Made;
    public bool Restricted => View.Restricted;
    /// <summary>"Download PDF" is offered: the server's PDF shows students, so only to people who may see them.</summary>
    public bool CanDownload { get; private set; }
    public string? PdfError { get; private set; }

    private async Task<bool> LoadMemoAsync(int id)
    {
        var memo = await _db.RunMemos.AsNoTracking().FirstOrDefaultAsync(m => m.Id == id);
        // #118: a memo replaced by a newer one is not shown (the request page lists only the current ones).
        if (memo is null || memo.Status == RunMemoStatus.Replaced || !await LoadAsync(memo.RunId)) return false;
        Memo = memo;
        View = MemoView.Build(memo, LoadedContext, SeesStudents, RosterProblem);
        // The memo step's own letterhead from the library (queue #72), else the form's.
        if (await Letterhead.UrlOfAsync(_db, Made.LetterheadId) is string own) LetterheadUrl = own;
        CanDownload = !Restricted && PdfExportPasses.RunOf(User) is null;
        return true;
    }

    public override async Task<IActionResult> OnGetAsync(int id, CancellationToken ct) =>
        await LoadMemoAsync(id) ? Page() : NotFound();

    /// <summary>The memo as a PDF made by the server's Edge, exactly as the folder copy (queue #58).</summary>
    public async Task<IActionResult> OnGetPdfAsync(int id, CancellationToken ct)
    {
        if (!await LoadMemoAsync(id)) return NotFound();
        if (!CanDownload)
        {
            PdfError = "The PDF shows the student details, which you cannot see. Use “Print” instead.";
            return Page();
        }
        using var lease = PdfLimit.AttemptAcquire(User.Email());
        if (!lease.IsAcquired)
        {
            PdfError = "Too many PDFs in a short time. Wait a minute and try again, or use “Print” instead.";
            return Page();
        }
        try
        {
            var pdf = await HttpContext.RequestServices.GetRequiredService<PdfExportService>().MemoPdfAsync(Run.Id, Memo.Id, Run.IsTest, ct);
            var name = PdfFileName.Make($"{Run.WorkflowName} - {Run.Id} - {Memo.Title}".Replace("{", "(").Replace("}", ")"), new Dictionary<string, string>(), Run.Id);
            return File(pdf, "application/pdf", name);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or System.ComponentModel.Win32Exception or HttpRequestException)
        {
            PdfError = "The PDF could not be made: " + ex.Message + " Use “Print” and choose “Save as PDF” instead.";
            return Page();
        }
    }
}
