using System.Collections.Concurrent;

namespace SchoolFlow.Web.Services;

/// <summary>
/// Queue #24 (Nov 29, 2026): when each background job last ran, so the System check page can show one that
/// has stopped (usually an IIS app pool that is not AlwaysRunning). Kept in memory: a restart starts afresh,
/// and the page says when the site last started, which is itself the clue when pools stop when idle.
/// </summary>
public sealed class JobHeartbeats
{
    public sealed record Job(string Key, string Name, string What, TimeSpan Every, TimeSpan FirstAfter);

    public const string Tickets = "tickets", FollowUp = "followup", Email = "email", Retention = "retention", Uploads = "uploads", ForeignRates = "foreign-rates", PdfSaving = "pdf-saving";

    public static readonly IReadOnlyList<Job> Jobs = new[]
    {
        new Job(Tickets, "Ticket check", "Asks Freshservice about tickets that requests are waiting on, in case a webhook event was missed.", TimeSpan.FromMinutes(15), TimeSpan.FromMinutes(2)),
        new Job(FollowUp, "Reminders and escalation", "Reminds approvers, escalates late steps and sends due-date and overdue notices.", TimeSpan.FromHours(1), TimeSpan.FromMinutes(2)),
        new Job(Email, "Email sending", "Sends queued emails and the daily summaries.", TimeSpan.FromSeconds(15), TimeSpan.Zero),
        new Job(Retention, "Clean-up of old and test requests", "Deletes requests past the retention period and test requests after 7 days.", TimeSpan.FromHours(24), TimeSpan.FromMinutes(20)),
        new Job(Uploads, "Clean-up of unused uploads", "Deletes files uploaded to forms that were never sent or saved (after 30 days).", TimeSpan.FromHours(24), TimeSpan.FromMinutes(10)),
        new Job(ForeignRates, "International per diem rates", "On or after the 1st of each month, fetches the State Department's new foreign per diem rates (allowances.state.gov).", TimeSpan.FromHours(6), TimeSpan.FromMinutes(5)),
        new Job(PdfSaving, "Saving PDFs to network folders", "Saves a PDF of each finished request whose form says to, in its network folder (tries again if it fails).", TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30)),
    };

    /// <summary>A job's timing; every background worker reads its timing from <see cref="Jobs"/> (queue #152).</summary>
    public static Job For(string key) => Jobs.First(j => j.Key == key);

    public sealed record Beat(DateTime AtUtc, bool Ok, string Summary);

    private readonly ConcurrentDictionary<string, Beat> _beats = new();
    private readonly ConcurrentDictionary<string, string> _off = new();

    public DateTime StartedUtc { get; } = DateTime.UtcNow;

    public void Ran(string key, string summary = "") => _beats[key] = new Beat(DateTime.UtcNow, true, summary);

    public void Failed(string key, Exception ex)
    {
        var message = ex.Message.Length > 300 ? ex.Message[..300] : ex.Message;
        _beats[key] = new Beat(DateTime.UtcNow, false, message);
    }

    /// <summary>A job that is switched off on purpose (for example email when Email:Mode is Off).</summary>
    public void Off(string key, string why) => _off[key] = why;

    public Beat? Last(string key) => _beats.TryGetValue(key, out var b) ? b : null;

    public enum State { Ok, Waiting, Late, Failed, Off }

    public (State State, string Text) Status(Job job, DateTime nowUtc, bool databaseDown)
    {
        if (_off.TryGetValue(job.Key, out var why)) return (State.Off, why);
        var last = Last(job.Key);
        if (databaseDown) return (State.Failed, "Paused while the database is down.");
        // Late: nothing for two whole periods (plus the start-up pause).
        var allowed = job.FirstAfter + job.Every + job.Every + TimeSpan.FromMinutes(1);
        if (last is null)
            return nowUtc - StartedUtc > allowed
                ? (State.Late, "Has not run since the site started.")
                : (State.Waiting, "Not run yet: the site started recently.");
        if (!last.Ok) return (State.Failed, "Last run failed: " + last.Summary);
        if (nowUtc - last.AtUtc > job.Every + job.Every + TimeSpan.FromMinutes(1)) return (State.Late, "Late: it should have run again by now.");
        return (State.Ok, last.Summary.Length > 0 ? last.Summary : "Running normally.");
    }
}
