using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using SchoolFlow.Core;
using SchoolFlow.Core.Workflows;
using SchoolFlow.Web.Data;

namespace SchoolFlow.Web.Services;

/// <summary>
/// Short-lived passes that let the server's own browser open one request's printout (queue #51). A pass is a
/// random value kept only in memory, good for 3 minutes, for one request, and only for the printout and the
/// pictures on it (letterhead, signatures). The browser gets it in the address once and as a cookie after that.
/// </summary>
public sealed class PdfExportPasses
{
    public const string Query = "pdfpass", Cookie = "sf_pdfpass", RunClaim = "sf:pdf-run", TestClaim = "sf:pdf-test", AuthType = "PdfExport";
    /// <summary>Set in HttpContext.Items by the printout when the student roster could not be reached.</summary>
    public const string RosterProblemItem = "sf:pdf-roster-problem";
    private static readonly TimeSpan Life = TimeSpan.FromMinutes(3);
    private readonly ConcurrentDictionary<string, Entry> _passes = new();

    private sealed class Entry
    {
        public required int RunId { get; init; }
        /// <summary>The request's code (queue #163): what its addresses use.</summary>
        public required string Code { get; init; }
        public required DateTime Expires { get; init; }
        /// <summary>May open a test request: only for "Download PDF" by the tester; folder copies skip test requests.</summary>
        public bool AllowTest { get; init; }
        /// <summary>The printout was served with this pass: HTTP 200, students looked up fine.</summary>
        public volatile bool PrintedCleanly;
    }

    public string Issue(int runId, string code, bool allowTest = false)
    {
        foreach (var old in _passes.Where(p => p.Value.Expires < DateTime.UtcNow).Select(p => p.Key).ToList()) _passes.TryRemove(old, out _);
        var pass = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        _passes[pass] = new Entry { RunId = runId, Code = code, Expires = DateTime.UtcNow + Life, AllowTest = allowTest };
        return pass;
    }

    public void Revoke(string pass) => _passes.TryRemove(pass, out _);

    private bool AllowsTest(string? pass) => pass is { Length: 64 } && _passes.TryGetValue(pass, out var p) && p.AllowTest;

    public int? RunFor(string? pass) =>
        pass is { Length: 64 } && _passes.TryGetValue(pass, out var p) && p.Expires > DateTime.UtcNow ? p.RunId : null;

    /// <summary>
    /// Whether the printout was really served with this pass (HTTP 200, roster reachable). The browser makes a PDF of
    /// whatever it is shown — an error page, the sign-in page — so a PDF only counts if this is true.
    /// </summary>
    public bool PrintedCleanly(string pass) => _passes.TryGetValue(pass, out var p) && p.PrintedCleanly;

    /// <summary>
    /// The pages a pass opens: this request's printout, its memos (the memo page checks the memo is this request's),
    /// signatures, and letterheads (pictures only).
    /// </summary>
    public static bool Allows(PathString path, string code) =>
        IsPrintout(path, code)
        || path.StartsWithSegments($"/signatures/run/{code}", StringComparison.OrdinalIgnoreCase)
        || path.StartsWithSegments("/letterheads", StringComparison.OrdinalIgnoreCase);

    /// <summary>The pages a PDF is made of: the request's printout, or one of its memos (queue #58).</summary>
    public static bool IsPrintout(PathString path, string code) =>
        path.Equals($"/Requests/Print/{code}", StringComparison.OrdinalIgnoreCase)
        || (path.StartsWithSegments($"/Requests/Memo/{code}", StringComparison.OrdinalIgnoreCase, out var rest)
            && int.TryParse(rest.Value?.Trim('/'), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out _));

    /// <summary>
    /// Runs after sign-in is read. A GET with a valid pass for an allowed page is served as the "PDF export"
    /// identity, which can view that one request and nothing else (see <see cref="AccessService.CanViewRunAsync"/>).
    /// </summary>
    public async Task InvokeAsync(HttpContext context, Func<Task> next)
    {
        if (HttpMethods.IsGet(context.Request.Method))
        {
            var fromQuery = context.Request.Query[Query].ToString();
            var pass = fromQuery.Length > 0 ? fromQuery : context.Request.Cookies[Cookie];
            if (RunFor(pass) is int runId && _passes.TryGetValue(pass!, out var issued) && Allows(context.Request.Path, issued.Code))
            {
                var printout = IsPrintout(context.Request.Path, issued.Code);
                context.User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                {
                    new Claim(ClaimTypes.Name, "Greenlight PDF export"),
                    new Claim(RunClaim, runId.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                }.Concat(AllowsTest(pass) ? new[] { new Claim(TestClaim, "1") } : Array.Empty<Claim>()), AuthType));
                if (fromQuery.Length > 0)
                    context.Response.Cookies.Append(Cookie, pass!, new CookieOptions
                    {
                        HttpOnly = true, Secure = context.Request.IsHttps, SameSite = SameSiteMode.Strict, MaxAge = Life, Path = "/",
                    });
                await next();
                if (printout && context.Response.StatusCode == StatusCodes.Status200OK && !context.Items.ContainsKey(RosterProblemItem)
                    && _passes.TryGetValue(pass!, out var entry))
                    entry.PrintedCleanly = true;
                return;
            }
        }
        await next();
    }

    /// <summary>Whether this "PDF export" identity may open a test request (see <see cref="Issue"/>).</summary>
    public static bool MayOpenTest(ClaimsPrincipal user) =>
        user.Identity?.AuthenticationType == AuthType && user.HasClaim(c => c.Type == TestClaim);

    /// <summary>The request a "PDF export" identity may view, if this is one.</summary>
    public static int? RunOf(ClaimsPrincipal user) =>
        user.Identity?.AuthenticationType == AuthType && int.TryParse(user.FindFirst(RunClaim)?.Value, out var id) ? id : null;
}

/// <summary>
/// Makes a PDF of a web page with the server's Microsoft Edge (or Chrome/Chromium), headless (queue #51; owner's
/// choice: the PDF looks exactly like Print → Save as PDF). PdfExport:BrowserPath overrides where it is found.
/// </summary>
public sealed class PdfMaker
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(90);
    /// <summary>At most this many browsers making PDFs at once, for the whole site, so clicks or a script cannot flood the server.</summary>
    public const int MaxAtOnce = 2;
    private static readonly SemaphoreSlim Slots = new(MaxAtOnce, MaxAtOnce);
    private readonly IConfiguration _config;
    private readonly ILogger<PdfMaker> _log;

    public PdfMaker(IConfiguration config, ILogger<PdfMaker> log)
    {
        _config = config;
        _log = log;
    }

    /// <summary>The browser that makes PDFs, or null if none was found.</summary>
    public string? BrowserPath
    {
        get
        {
            var configured = (_config["PdfExport:BrowserPath"] ?? "").Trim();
            if (configured.Length > 0) return File.Exists(configured) ? configured : null;
            string[] candidates = OperatingSystem.IsWindows()
                ? new[]
                {
                    Environment.ExpandEnvironmentVariables(@"%ProgramFiles(x86)%\Microsoft\Edge\Application\msedge.exe"),
                    Environment.ExpandEnvironmentVariables(@"%ProgramFiles%\Microsoft\Edge\Application\msedge.exe"),
                }
                : new[] { "/usr/bin/microsoft-edge", "/usr/bin/google-chrome", "/usr/bin/chromium", "/opt/pw-browsers/chromium" };
            return candidates.FirstOrDefault(File.Exists);
        }
    }

    /// <summary>Prints <paramref name="url"/> to a PDF file; returns its bytes. Throws with a plain message on failure.</summary>
    public async Task<byte[]> MakeAsync(string url, CancellationToken ct)
    {
        var browser = BrowserPath ?? throw new InvalidOperationException(
            "Microsoft Edge was not found on the server. Install it, or set PdfExport:BrowserPath to msedge.exe.");
        if (!await Slots.WaitAsync(TimeSpan.FromMinutes(2), ct))
            throw new InvalidOperationException("The server is busy making other PDFs. Try again in a few minutes.");
        try { return await RunBrowserAsync(browser, url, ct); }
        finally { Slots.Release(); }
    }

    private async Task<byte[]> RunBrowserAsync(string browser, string url, CancellationToken ct)
    {
        var work = Path.Combine(Path.GetTempPath(), "greenlight-pdf-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        var output = Path.Combine(work, "out.pdf");
        try
        {
            var start = new ProcessStartInfo(browser)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            };
            foreach (var arg in new[]
            {
                "--headless=new", "--disable-gpu", "--no-first-run", "--no-default-browser-check", "--disable-extensions",
                "--disable-sync", "--no-pdf-header-footer", "--run-all-compositor-stages-before-draw",
                "--user-data-dir=" + Path.Combine(work, "profile"), "--print-to-pdf=" + output,
            }) start.ArgumentList.Add(arg);
            // Chromium needs this to run as root (Linux test machines only); Edge on Windows never does.
            if (!OperatingSystem.IsWindows()) start.ArgumentList.Add("--no-sandbox");
            start.ArgumentList.Add(url);

            using var process = Process.Start(start) ?? throw new InvalidOperationException("The browser did not start.");
            var stderr = process.StandardError.ReadToEndAsync(ct);
            _ = process.StandardOutput.ReadToEndAsync(ct);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(Limit);
            try { await process.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                throw new InvalidOperationException($"The browser took longer than {Limit.TotalSeconds:0} seconds to make the PDF.");
            }
            var bytes = File.Exists(output) ? await File.ReadAllBytesAsync(output, ct) : Array.Empty<byte>();
            if (bytes.Length < 5 || bytes[0] != '%' || bytes[1] != 'P' || bytes[2] != 'D' || bytes[3] != 'F')
            {
                var said = (await stderr).Trim();
                _log.LogWarning("PDF browser exited {Code} without a PDF: {Error}", process.ExitCode, said.Length > 500 ? said[^500..] : said);
                throw new InvalidOperationException($"The browser did not make a PDF (exit code {process.ExitCode}).");
            }
            return bytes;
        }
        finally
        {
            try { Directory.Delete(work, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}

/// <summary>Saves finished requests' PDFs to their network folders (queue #51). Used by the worker and the System check.</summary>
public sealed class PdfExportService
{
    /// <summary>Minutes to wait after each failed try; after the last, it is marked failed and admins are told.</summary>
    public static readonly int[] RetryMinutes = { 1, 5, 15, 60, 240 };

    private readonly AppDbContext _db;
    private readonly PdfMaker _maker;
    private readonly PdfExportPasses _passes;
    private readonly IConfiguration _config;
    private readonly IWebHostEnvironment _env;
    private readonly NotificationService _notifications;
    private readonly EmailSettings _email;
    private readonly ILogger<PdfExportService> _log;
    private readonly IStudentRoster? _roster;
    private readonly DefinitionStore? _definitions;

    public PdfExportService(AppDbContext db, PdfMaker maker, PdfExportPasses passes, IConfiguration config, IWebHostEnvironment env,
        NotificationService notifications, EmailSettings email, ILogger<PdfExportService> log,
        IStudentRoster? roster = null, DefinitionStore? definitions = null)
    {
        _roster = roster;
        _definitions = definitions;
        _db = db;
        _maker = maker;
        _passes = passes;
        _config = config;
        _env = env;
        _notifications = notifications;
        _email = email;
        _log = log;
    }

    /// <summary>
    /// The address the server's browser opens the site at: PdfExport:SiteUrl, else Email:BaseUrl (the site's own address).
    /// </summary>
    public string? SiteUrl
    {
        get
        {
            var url = (_config["PdfExport:SiteUrl"] ?? "").Trim().TrimEnd('/');
            return url.Length > 0 ? url : _email.BaseUrl.Length > 0 ? _email.BaseUrl : null;
        }
    }

    /// <summary>
    /// Where a file really goes. In Development only, PdfExport:DevFolder stands in for every network folder,
    /// so the feature can be tried on a machine with no share.
    /// </summary>
    public string Destination(string folder)
    {
        var dev = (_config["PdfExport:DevFolder"] ?? "").Trim();
        return _env.IsDevelopment() && dev.Length > 0 ? dev : folder;
    }

    /// <summary>Queues a finished request's PDF when its form says to save one. Called as the request completes.</summary>
    public static void Enqueue(AppDbContext db, WorkflowRun run, FormDefinition form, List<RunEventRow> events)
    {
        if (run.IsTest || string.IsNullOrWhiteSpace(form.SavePdfFolder)) return;
        var folder = form.SavePdfFolder.Trim();
        var name = RequestFileName(run, form);
        db.PdfExports.Add(new PdfExport { RunId = run.Id, Folder = folder, FileName = name, CreatedAt = DateTime.UtcNow, NextTryAt = DateTime.UtcNow });
        events.Add(new RunEventRow { RunId = run.Id, Kind = "info", Message = $"A PDF will be saved to {folder} as “{name}”." });
    }

    /// <summary>Queues a memo's PDF (queue #58) for the form's network folder, if it has one: "… - {memo title}.pdf".</summary>
    public static void EnqueueMemo(AppDbContext db, WorkflowRun run, FormDefinition form, RunMemo memo, List<RunEventRow> events)
    {
        if (run.IsTest || string.IsNullOrWhiteSpace(form.SavePdfFolder)) return;
        var folder = form.SavePdfFolder.Trim();
        var request = RequestFileName(run, form);
        var name = PdfFileName.Make(request[..^4] + " - " + memo.Title.Replace("{", "(").Replace("}", ")"), new Dictionary<string, string>(), run.Id);
        db.PdfExports.Add(new PdfExport { RunId = run.Id, Memo = memo, Folder = folder, FileName = name, CreatedAt = DateTime.UtcNow, NextTryAt = DateTime.UtcNow });
        events.Add(new RunEventRow { RunId = run.Id, Kind = "info", Message = $"The memo “{memo.Title}” will be saved as a PDF to {folder} as “{name}”." });
    }

    /// <summary>The request's PDF file name, from the form's naming pattern.</summary>
    private static string RequestFileName(WorkflowRun run, FormDefinition form)
    {
        var values = new Dictionary<string, string>
        {
            ["form"] = run.WorkflowName, ["id"] = run.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), ["title"] = run.Title,
            ["requester"] = string.IsNullOrWhiteSpace(run.SubmitterName) ? run.SubmitterEmail : run.SubmitterName,
            ["department"] = run.DepartmentName, ["date"] = Ui.Local(DateTime.UtcNow).ToString("yyyy-MM-dd"),
        };
        return PdfFileName.Make(form.SavePdfName, values, run.Id);
    }

    /// <summary>A memo's PDF made now, for "Download PDF" (queue #58). Throws with a plain message on failure.</summary>
    public async Task<byte[]> MemoPdfAsync(int runId, string code, int memoId, bool isTest, CancellationToken ct)
    {
        var site = SiteUrl ?? throw new InvalidOperationException("The site's address is not set (PdfExport:SiteUrl or Email:BaseUrl), so the server cannot make the PDF.");
        // A test request's memo can be downloaded by its tester (the page already checked that); never saved to a folder.
        var pass = _passes.Issue(runId, code, allowTest: isTest);
        try
        {
            var pdf = await _maker.MakeAsync($"{site}/Requests/Memo/{code}/{memoId}?{PdfExportPasses.Query}={pass}", ct);
            if (!_passes.PrintedCleanly(pass))
                throw new InvalidOperationException("The server's browser could not open the memo (or the student roster could not be reached), so no PDF was made.");
            return pdf;
        }
        finally { _passes.Revoke(pass); }
    }

    /// <summary>Works through PDFs that are due. Returns (saved, failed tries).</summary>
    /// <summary>Most bytes of attachments added to one combined PDF, so one download cannot tie up the server.</summary>
    public const long MaxBundleBytes = 100L * 1024 * 1024;

    /// <summary>
    /// Queue #96: the finished request as one PDF — its memos, the printout, then its PDF and picture attachments (in
    /// the order the request lists them). Files that cannot be added are named on the printout instead. Throws with a
    /// plain message on failure.
    /// </summary>
    public async Task<byte[]> BundlePdfAsync(int runId, string code, bool isTest, IReadOnlyList<(string Id, string Name)> files, AttachmentService attachments, CancellationToken ct)
    {
        var site = SiteUrl ?? throw new InvalidOperationException("The site's address is not set (PdfExport:SiteUrl or Email:BaseUrl), so the server cannot make the PDF.");
        var added = new List<(string Name, byte[] Bytes)>();
        var skipped = new List<string>();
        long total = 0;
        foreach (var (id, name) in files)
        {
            if (!PdfBundle.CanAdd(name)) continue;
            var opened = await attachments.OpenAsync(id, ct);
            if (opened is null || opened.Value.Attachment.RunId != runId) { skipped.Add(id); continue; }
            byte[] bytes;
            await using (var stream = opened.Value.Stream)
            {
                if (total + stream.Length > MaxBundleBytes) { skipped.Add(id); continue; }
                using var memory = new MemoryStream();
                await stream.CopyToAsync(memory, ct);
                bytes = memory.ToArray();
            }
            if (!PdfBundle.Opens(name, bytes)) { skipped.Add(id); continue; }
            total += bytes.Length;
            added.Add((name, bytes));
        }
        var pass = _passes.Issue(runId, code, allowTest: isTest);
        try
        {
            var skip = skipped.Count == 0 ? "" : "&skip=" + Uri.EscapeDataString(string.Join(",", skipped));
            var printout = await _maker.MakeAsync($"{site}/Requests/Print/{code}?with=all{skip}&{PdfExportPasses.Query}={pass}", ct);
            if (!_passes.PrintedCleanly(pass))
                throw new InvalidOperationException("The server's browser could not open the request (or the student roster could not be reached), so no PDF was made.");
            return PdfBundle.Combine(printout, added);
        }
        finally { _passes.Revoke(pass); }
    }

    public async Task<(int Saved, int Failed)> ProcessDueAsync(CancellationToken ct)
    {
        var due = await _db.PdfExports.Where(x => x.Status == PdfExportStatus.Pending && x.NextTryAt <= DateTime.UtcNow)
            .OrderBy(x => x.NextTryAt).Take(5).ToListAsync(ct);
        int saved = 0, failed = 0;
        foreach (var job in due)
        {
            if (await SaveOneAsync(job, ct)) saved++; else failed++;
            await _db.SaveChangesAsync(ct);
        }
        return (saved, failed);
    }

    private async Task<bool> SaveOneAsync(PdfExport job, CancellationToken ct)
    {
        var run = await _db.Runs.AsNoTracking().Where(r => r.Id == job.RunId).Select(r => new { r.Id, r.PublicId, r.WorkflowName, r.Title, r.Status }).FirstOrDefaultAsync(ct);
        if (run is null || run.Status == RunStatus.Cancelled)
        {
            _db.PdfExports.Remove(job); // the request was deleted, or cancelled (review fix, PR #22): nothing goes to the share
            return true;
        }
        job.Attempts++;
        try
        {
            if (!PdfFileName.IsNetworkFolder(job.Folder) && Destination(job.Folder) == job.Folder)
                throw new InvalidOperationException($"'{job.Folder}' is not a network folder.");
            await CheckStudentsReachableAsync(job.RunId, ct);
            var site = SiteUrl ?? throw new InvalidOperationException("The site's address is not set (PdfExport:SiteUrl or Email:BaseUrl), so the server's browser cannot open the printout.");
            var pass = _passes.Issue(job.RunId, run.PublicId);
            byte[] pdf;
            try
            {
                var page = job.MemoId is int memoId ? $"/Requests/Memo/{run.PublicId}/{memoId}" : $"/Requests/Print/{run.PublicId}";
                pdf = await _maker.MakeAsync($"{site}{page}?{PdfExportPasses.Query}={pass}", ct);
                // Edge makes a PDF of an error or sign-in page too; only keep it if the printout itself was served.
                if (!_passes.PrintedCleanly(pass))
                    throw new InvalidOperationException($"The server's browser did not get the printout from {site} (an error or sign-in page, or the student roster could not be reached), so no PDF was saved.");
            }
            finally { _passes.Revoke(pass); }
            var path = await WriteAsync(Destination(job.Folder), job.FileName, pdf, ct);
            job.Status = PdfExportStatus.Done;
            job.SavedAs = path;
            job.DoneAt = DateTime.UtcNow;
            job.LastError = null;
            _db.RunEvents.Add(new RunEventRow { RunId = job.RunId, At = DateTime.UtcNow, Kind = "info", Message = $"Saved {(job.MemoId is null ? "a PDF" : "the memo's PDF")} to {path}." });
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
                                       or System.ComponentModel.Win32Exception or HttpRequestException)
        {
            var message = ex is UnauthorizedAccessException
                ? $"No permission to write to {job.Folder}. Give the server's app pool account (the computer account, e.g. DOMAIN\\SERVER$) Modify rights on that share."
                : ex.Message;
            job.LastError = message.Length > 1000 ? message[..1000] : message;
            _log.LogWarning(ex, "Saving the PDF of request {RunId} to {Folder} failed (try {Attempt})", job.RunId, job.Folder, job.Attempts);
            if (job.Attempts > RetryMinutes.Length)
            {
                job.Status = PdfExportStatus.Failed;
                _db.RunEvents.Add(new RunEventRow { RunId = job.RunId, At = DateTime.UtcNow, Kind = "warning",
                    Message = $"Could not save the PDF to {job.Folder} after {job.Attempts} tries: {job.LastError} Admins were told." });
                var label = run.Title.Length > 0 ? $"{run.Title} ({run.WorkflowName} #{run.Id})" : $"{run.WorkflowName} #{run.Id}";
                await _notifications.NotifyAsync(await _notifications.AdminEmailsAsync(ct), $"PDF not saved: {label}",
                    $"Greenlight could not save the PDF of {label} to {job.Folder}.\n\n{job.LastError}\n\nThe request itself is fine. Fix the problem, then use “Save the PDF again” on the request page.",
                    WorkflowRun.UrlOf(run.PublicId), ct, urgent: true);
            }
            else job.NextTryAt = DateTime.UtcNow.AddMinutes(RetryMinutes[job.Attempts - 1]);
            return false;
        }
    }

    /// <summary>
    /// The PDF shows the request's students by name (queue #53), looked up in the roster as the printout is made.
    /// If the roster cannot be reached now, this try fails (and is retried) rather than saving a PDF without them.
    /// </summary>
    private async Task CheckStudentsReachableAsync(int runId, CancellationToken ct)
    {
        if (_roster is null || _definitions is null) return;
        var run = await _db.Runs.AsNoTracking().FirstOrDefaultAsync(r => r.Id == runId, ct);
        if (run is null) return;
        await _definitions.FillAsync(_db, run, ct);
        var ids = StudentAnswers.IdsOf(Json.ParseDefinition(run.DefinitionJson), Json.ToValues(run.ContextJson)).ToList();
        if (ids.Count == 0) return;
        try { await _roster.FindAsync(ids.Distinct(StringComparer.OrdinalIgnoreCase).ToList(), ct); }
        catch (Exception ex) when (ex is Microsoft.Data.SqlClient.SqlException or InvalidOperationException)
        {
            throw new InvalidOperationException("The student roster could not be reached, so the students' names could not be put on the PDF. It will be tried again.", ex);
        }
    }

    /// <summary>Writes the file without ever replacing one: "name (2).pdf" and so on if the name is taken.</summary>
    public static async Task<string> WriteAsync(string folder, string fileName, byte[] pdf, CancellationToken ct)
    {
        if (!Directory.Exists(folder))
            throw new IOException($"The folder {folder} was not found, or the server's app pool account cannot see it.");
        for (var n = 1; n <= 50; n++)
        {
            var path = Path.Combine(folder, PdfFileName.Numbered(fileName, n));
            try
            {
                await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                await file.WriteAsync(pdf, ct);
                return path;
            }
            catch (IOException) when (File.Exists(path)) { } // taken: try the next number
        }
        throw new IOException($"Could not find a free file name for {fileName} in {folder}.");
    }

    /// <summary>System check: can the server write (and remove) a small file in this folder? The reason never names the folder (queue #126).</summary>
    public async Task<string?> TryWriteAsync(string folder, CancellationToken ct)
    {
        var target = Destination(folder);
        try
        {
            if (!Directory.Exists(target)) return "not found, or the app pool account cannot see it.";
            var path = Path.Combine(target, $"greenlight-check-{Guid.NewGuid():N}.tmp");
            await File.WriteAllTextAsync(path, "Greenlight system check. Safe to delete.", ct);
            File.Delete(path);
            return null;
        }
        catch (UnauthorizedAccessException) { return "no permission to write. Give the app pool account (the computer account, e.g. DOMAIN\\SERVER$) Modify rights."; }
        catch (IOException ex) { return ConnectionProblem.LogAndDescribe(_log, "PDF folder", ex); }
    }

    /// <summary>Puts a failed PDF back in the queue (an admin's "Save the PDF again").</summary>
    public async Task<bool> RetryAsync(int runId, CancellationToken ct)
    {
        // Every failed PDF of the request (its printout and its memos), not just the newest.
        var jobs = await _db.PdfExports.Where(x => x.RunId == runId && x.Status == PdfExportStatus.Failed).ToListAsync(ct);
        foreach (var job in jobs)
        {
            job.Status = PdfExportStatus.Pending;
            job.Attempts = 0;
            job.NextTryAt = DateTime.UtcNow;
            job.LastError = null;
        }
        return jobs.Count > 0;
    }
}

/// <summary>Every 30 seconds: saves finished requests' PDFs to their network folders (queue #51).</summary>
public sealed class PdfExportWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<PdfExportWorker> _log;
    private readonly DatabaseHealth _health;
    private readonly JobHeartbeats _beats;

    public PdfExportWorker(IServiceScopeFactory scopes, ILogger<PdfExportWorker> log, DatabaseHealth health, JobHeartbeats beats)
    {
        _scopes = scopes;
        _log = log;
        _health = health;
        _beats = beats;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await _health.WaitUntilReadyAsync(stoppingToken); }
        catch (OperationCanceledException) { return; }
        var job = JobHeartbeats.For(JobHeartbeats.PdfSaving);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(job.Every, stoppingToken);
                if (_health.IsDown) continue;
                using var scope = _scopes.CreateScope();
                var (saved, failed) = await scope.ServiceProvider.GetRequiredService<PdfExportService>().ProcessDueAsync(stoppingToken);
                if (saved + failed > 0) _log.LogInformation("PDF saving: {Saved} saved, {Failed} failed try(ies)", saved, failed);
                _beats.Ran(JobHeartbeats.PdfSaving, saved + failed > 0 ? $"Last run: {saved} saved, {failed} failed try(ies)." : "");
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                _beats.Failed(JobHeartbeats.PdfSaving, ex);
                _log.LogError(ex, "PDF saving pass failed");
            }
        }
    }
}
