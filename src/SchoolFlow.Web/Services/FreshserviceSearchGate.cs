using System.Threading.RateLimiting;

namespace SchoolFlow.Web.Services;

/// <summary>
/// Queue #32 (Nov 30, 2026): searches typed by people that go to Freshservice (Requester and "My devices"
/// lookups, and the people search when there is no staff list) share one site-wide allowance, so however
/// many people are typing they never use up the account's API allowance that ticket work needs. The school
/// is on the Growth plan (about 200 calls a minute, to be confirmed on Admin → System check); searches get
/// at most about 60 a minute (a burst of 20, then one a second). Results are also remembered for a few
/// minutes, so the same search does not call Freshservice twice.
/// </summary>
public sealed class FreshserviceSearchGate : IDisposable
{
    public const int Burst = 20;
    public const int PerMinute = 60;
    public static readonly TimeSpan RememberFor = TimeSpan.FromMinutes(5);
    public const string BusyMessage = "The help desk is busy with a lot of searches right now. Wait a moment, then keep typing.";

    private readonly TokenBucketRateLimiter _limiter = new(new TokenBucketRateLimiterOptions
    {
        TokenLimit = Burst, TokensPerPeriod = 1, ReplenishmentPeriod = TimeSpan.FromSeconds(60.0 / PerMinute),
        QueueLimit = 0, AutoReplenishment = true,
    });

    /// <summary>True if a search may go to Freshservice now.</summary>
    public bool TryTake()
    {
        using var lease = _limiter.AttemptAcquire(1);
        return lease.IsAcquired;
    }

    public void Dispose() => _limiter.Dispose();
}
