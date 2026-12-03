using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SchoolFlow.Core;
using SchoolFlow.Core.Expressions;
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
    private static readonly System.Threading.RateLimiting.PartitionedRateLimiter<string> PdfLimit =
        System.Threading.RateLimiting.PartitionedRateLimiter.Create<string, string>(who =>
            System.Threading.RateLimiting.RateLimitPartition.GetTokenBucketLimiter(who, _ => new System.Threading.RateLimiting.TokenBucketRateLimiterOptions
            {
                TokenLimit = 3, TokensPerPeriod = 1, ReplenishmentPeriod = TimeSpan.FromSeconds(20), QueueLimit = 0, AutoReplenishment = true,
            }));

    public MemoModel(AppDbContext db, RunService runs, IFreshserviceClient freshservice, IConfiguration config, AccessService access, AuditService audit,
        SchoolCalendar calendar, IStudentRoster roster)
        : base(db, runs, freshservice, config, access, audit, calendar, roster) => _db = db;

    public sealed record Line(string Label, string Text);

    public RunMemo Memo { get; private set; } = null!;
    public FrozenMemo Made { get; private set; } = new();
    public string Heading { get; private set; } = "";
    public string Subheading { get; private set; } = "";
    public List<Line> Header { get; private set; } = new();
    public List<string> Paragraphs { get; private set; } = new();
    /// <summary>Student details are hidden from this person (or the roster could not be reached).</summary>
    public bool Restricted { get; private set; }
    /// <summary>"Download PDF" is offered: the server's PDF shows students, so only to people who may see them.</summary>
    public bool CanDownload { get; private set; }
    public string? PdfError { get; private set; }

    private async Task<bool> LoadMemoAsync(int id)
    {
        var memo = await _db.RunMemos.AsNoTracking().FirstOrDefaultAsync(m => m.Id == id);
        if (memo is null || !await LoadAsync(memo.RunId)) return false;
        Memo = memo;
        Made = System.Text.Json.JsonSerializer.Deserialize<FrozenMemo>(memo.ContentJson, Json.Options) ?? new FrozenMemo();
        var scope = new Scope(LoadedContext);
        string Live(string formula)
        {
            if (!SeesStudents)
            {
                Restricted = true;
                return RosterProblem ? "[student details unavailable]" : "[restricted]";
            }
            try { return Values.ToText(Formula.Evaluate(formula, scope)); }
            catch (ExpressionException) { return "[could not be worked out]"; }
        }
        Heading = SchoolFlow.Core.Workflows.Memos.Show(Made.Heading, Live);
        Subheading = SchoolFlow.Core.Workflows.Memos.Show(Made.Subheading, Live);
        Header = Made.Header.Select(l => new Line(l.Label, SchoolFlow.Core.Workflows.Memos.Show(l.Parts, Live))).ToList();
        Paragraphs = Made.Paragraphs.Select(p => SchoolFlow.Core.Workflows.Memos.Show(p, Live)).ToList();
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
