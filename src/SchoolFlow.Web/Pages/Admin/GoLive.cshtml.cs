using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using SchoolFlow.Web.Services;

namespace SchoolFlow.Web.Pages.Admin;

/// <summary>Queue #31: the one-way "Go live" step, with an optional clear-out of test data first.</summary>
public class GoLiveModel : PageModel
{
    private readonly GoLiveService _goLive;
    public GoLiveModel(GoLiveService goLive) => _goLive = goLive;

    public GoLiveService.Status Status { get; private set; } = new(false, null, null);
    public GoLiveService.Counts Counts { get; private set; } = new(0, 0, 0, 0, 0, 0, 0, 0);
    public string? Problem { get; private set; }

    public async Task OnGetAsync(CancellationToken ct)
    {
        Status = await _goLive.StatusAsync(ct);
        if (!Status.IsLive) Counts = await _goLive.CountAsync(ct);
    }

    public async Task<IActionResult> OnPostAsync(bool clearRequests, bool clearSignatures, bool clearChains, bool clearStandIns, string? confirm, CancellationToken ct)
    {
        var (ok, message) = await _goLive.GoLiveAsync(User.Email(), User.DisplayName(),
            new GoLiveService.Choices(clearRequests, clearSignatures, clearChains, clearStandIns), confirm, ct);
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
