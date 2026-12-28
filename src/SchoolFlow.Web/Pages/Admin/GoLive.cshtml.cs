using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using SchoolFlow.Web.Services;

namespace SchoolFlow.Web.Pages.Admin;

/// <summary>Queue #31: the one-way "Go live" step, with an optional clear-out of test data first.</summary>
[RequestFormLimits(ValueCountLimit = 50_000)]   // one value per ticked request
public class GoLiveModel : PageModel
{
    private readonly GoLiveService _goLive;
    public GoLiveModel(GoLiveService goLive) => _goLive = goLive;

    public GoLiveService.Status Status { get; private set; } = new(false, null, null);
    public GoLiveService.Counts Counts { get; private set; } = new(0, 0, 0, 0, 0, 0, 0, 0);
    /// <summary>Queue #161: every request by who sent it, to tick what goes.</summary>
    public List<GoLiveService.PersonGroup> People { get; private set; } = new();
    public string What { get; private set; } = "some";
    public HashSet<int> Ticked { get; private set; } = new();
    public HashSet<string> TickedDrafts { get; private set; } = new();
    public string? Problem { get; private set; }

    public async Task OnGetAsync(CancellationToken ct)
    {
        Status = await _goLive.StatusAsync(ct);
        if (Status.IsLive) return;
        Counts = await _goLive.CountAsync(ct);
        People = await _goLive.ByPersonAsync(User.Email(), ct);
    }

    public async Task<IActionResult> OnPostAsync(string? what, int[]? runs, string[]? drafts, bool clearSignatures, bool clearChains, bool clearStandIns, string? confirm, CancellationToken ct)
    {
        // "all", "some" (the ticked ones) or "none". Anything else is a mistake, and deletes nothing.
        if (what is not ("all" or "some" or "none")) return BadRequest();
        What = what;
        Ticked = (runs ?? Array.Empty<int>()).ToHashSet();
        TickedDrafts = (drafts ?? Array.Empty<string>()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var some = what == "some";
        var (ok, message) = await _goLive.GoLiveAsync(User.Email(), User.DisplayName(),
            new GoLiveService.Choices(what == "all", clearSignatures, clearChains, clearStandIns, some ? Ticked : null, some ? TickedDrafts : null), confirm, ct);
        if (!ok)
        {
            Problem = message;
            await OnGetAsync(ct);
            return Page();
        }
        TempData["Flash"] = message;
        return RedirectToPage();
    }
}
