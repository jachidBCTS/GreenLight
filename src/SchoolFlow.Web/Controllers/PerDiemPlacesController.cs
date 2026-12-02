using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SchoolFlow.Web.Services;

namespace SchoolFlow.Web.Controllers;

/// <summary>Places with State Department per diem rates, for text fields with "foreign_place" suggestions (queue #41).</summary>
[ApiController]
[Authorize]
[AutoValidateAntiforgeryToken]
[Route("api/perdiem/places")]
[Microsoft.AspNetCore.RateLimiting.EnableRateLimiting(LookupLimit.Policy)]
public sealed class PerDiemPlacesController : ControllerBase
{
    private readonly ForeignPerDiemStore _store;
    public PerDiemPlacesController(ForeignPerDiemStore store) => _store = store;

    [HttpGet]
    public async Task<IActionResult> Search(string? q, CancellationToken ct)
    {
        q = (q ?? "").Trim();
        if (q.Length > 100) q = q[..100];
        if (q.Length < 2) return Ok(new { items = Array.Empty<object>() });
        var found = await _store.SearchAsync(q, ct);
        return Ok(new { items = found.Select(label => new { label }) });
    }
}
