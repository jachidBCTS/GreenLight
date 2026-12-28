using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using SchoolFlow.Web.Services;

namespace SchoolFlow.Web.Pages.Admin;

/// <summary>
/// Queue #88 (feature review, Dec 5, 2026): someone left or changed role. "Look" shows everywhere they are named;
/// "Hand over" moves it all to someone else in one go (workflows are listed to change in the builder).
/// </summary>
public class ReplacePersonModel : PageModel
{
    private readonly PersonReplace _replace;
    private readonly DomainPolicy _domains;

    public ReplacePersonModel(PersonReplace replace, DomainPolicy domains)
    {
        _replace = replace;
        _domains = domains;
    }

    [BindProperty(SupportsGet = true)] public string? From { get; set; }
    [BindProperty(SupportsGet = true)] public string? To { get; set; }
    public PersonReplace.Usage? Found { get; private set; }
    public PersonReplace.Outcome? Done { get; private set; }
    public string? Error { get; private set; }
    public string? Message { get; private set; }
    public List<string> Problems { get; } = new();

    public async Task OnGetAsync(CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(From)) return;
        if (Check(handOver: false)) Found = await _replace.FindAsync(From!, ct);
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken ct)
    {
        if (!Check(handOver: true)) return Page();
        Done = await _replace.ReplaceAsync(From!, To!, User.Email(), User.DisplayName(), _domains.Domains, ct);
        Found = await _replace.FindAsync(From!, ct);
        return Page();
    }

    /// <summary>Queue #156: the leaver's own open requests: cancel the ticked ones, or make someone else their requester.</summary>
    public async Task<IActionResult> OnPostOwnAsync(int[]? runs, string? act, [FromServices] RunService service, CancellationToken ct)
    {
        var give = act == "give";
        if (!give && act != "cancel") return BadRequest();
        if (!Check(handOver: give)) return Page();
        Found = await _replace.FindAsync(From!, ct);
        // Only requests listed as theirs, whatever the browser sent.
        var chosen = Found.OwnRequests.Where(r => (runs ?? Array.Empty<int>()).Contains(r.Id)).ToList();
        if (chosen.Count == 0) { Error = "Tick at least one request."; return Page(); }
        var ok = 0;
        foreach (var item in chosen)
        {
            var result = give ? await service.ChangeRequesterAsync(item.Id, From!, To!, User.Email(), User.DisplayName(), ct)
                : await service.CancelForLeaverAsync(item.Id, From!, User.Email(), User.DisplayName(), ct);
            if (result.Ok) ok++; else Problems.Add($"{item.Name}: {result.Error}");
        }
        Message = give ? $"{ok} request{(ok == 1 ? " is" : "s are")} now {To}’s." : $"{ok} request{(ok == 1 ? "" : "s")} cancelled.";
        Found = await _replace.FindAsync(From!, ct);
        return Page();
    }

    /// <summary>Queue #156: takes the leaver's personal access away.</summary>
    public async Task<IActionResult> OnPostAccessAsync([FromServices] StaffGate gate, CancellationToken ct)
    {
        if (!Check(handOver: false)) return Page();
        var removed = await _replace.RemoveAccessAsync(From!, User.Email(), User.DisplayName(), ct);
        gate.Forget(From!);
        Message = removed.Count == 0 ? "They had no such access." : $"Removed: {string.Join("; ", removed)}.";
        Found = await _replace.FindAsync(From!, ct);
        return Page();
    }

    private bool Check(bool handOver)
    {
        From = (From ?? "").Trim().ToLowerInvariant();
        To = (To ?? "").Trim().ToLowerInvariant();
        static bool IsEmail(string s) => s.Length <= 254 && System.Text.RegularExpressions.Regex.IsMatch(s, @"^[^@\s;,""\\<>]+@[^@\s;,""\\<>]+\.[^@\s;,""\\<>]+$");
        if (!IsEmail(From)) Error = "Enter the email address of the person who left or changed role.";
        else if (handOver && !IsEmail(To)) Error = "Enter the email address of the person taking over.";
        else if (handOver && !_domains.IsAllowed(To)) Error = $"The person taking over must have a district address ({_domains.Describe()}).";
        else if (handOver && To == From) Error = "Choose a different person to take over.";
        return Error is null;
    }
}
