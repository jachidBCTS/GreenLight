namespace SchoolFlow.Web.Services;

/// <summary>Hourly: approval reminders and escalation. Every 15 minutes: check Freshservice for tickets that requests are waiting on.</summary>
public sealed class FollowUpWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<FollowUpWorker> _log;
    private readonly DatabaseHealth _health;
    private readonly JobHeartbeats _beats;

    public FollowUpWorker(IServiceScopeFactory scopes, ILogger<FollowUpWorker> log, DatabaseHealth health, JobHeartbeats beats)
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
        var pass = 0;
        var (tickets, followUp) = (JobHeartbeats.For(JobHeartbeats.Tickets), JobHeartbeats.For(JobHeartbeats.FollowUp));
        var followUpEvery = (int)(followUp.Every / tickets.Every); // reminders run every so many ticket checks
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(pass == 0 ? tickets.FirstAfter : tickets.Every, stoppingToken); // first pass shortly after start-up
                if (_health.IsDown) continue; // the outage is reported once by DatabaseHealth; try again next time
                using var scope = _scopes.CreateScope();
                var runs = scope.ServiceProvider.GetRequiredService<RunService>();
                try
                {
                    var moved = await runs.CheckWaitingTicketsAsync(DateTime.UtcNow, stoppingToken);
                    if (moved > 0) _log.LogInformation("Ticket check moved {Count} waiting request(s) on", moved);
                    _beats.Ran(JobHeartbeats.Tickets, moved > 0 ? $"Last run moved {moved} waiting request(s) on." : "");
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _beats.Failed(JobHeartbeats.Tickets, ex);
                    throw;
                }
                try
                {
                    var dropped = await runs.DropEndedStandInsAsync(stoppingToken);
                    if (dropped > 0) _log.LogInformation("Ended stand-ins were taken off {Count} waiting step(s)", dropped);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // A request changed at the same moment, or the database hiccuped: the next pass tries again.
                    _log.LogWarning(ex, "Could not take ended stand-ins off waiting steps");
                }
                try
                {
                    var filled = await runs.FillBuildingsAsync(stoppingToken);
                    if (filled > 0) _log.LogInformation("Filled in the requester's building on {Count} request(s)", filled);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _log.LogWarning(ex, "Could not fill in requesters' buildings");
                }
                if (pass % followUpEvery == 0)
                {
                    try
                    {
                        var stuck = await runs.AlertStuckOnAwayAsync(DateTime.UtcNow, stoppingToken);   // queue #158
                        if (stuck > 0) _log.LogInformation("Told admins about {Count} step(s) waiting on people who are away", stuck);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        _log.LogWarning(ex, "Could not check for steps waiting on people who are away");
                    }
                    try
                    {
                        var (reminded, escalated) = await runs.FollowUpApprovalsAsync(DateTime.UtcNow, stoppingToken);
                        if (reminded + escalated > 0) _log.LogInformation("Approval follow-up: {Reminded} reminder(s), {Escalated} escalation(s)", reminded, escalated);
                        _beats.Ran(JobHeartbeats.FollowUp, reminded + escalated > 0 ? $"Last run: {reminded} reminder(s), {escalated} escalation(s)." : "");
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        _beats.Failed(JobHeartbeats.FollowUp, ex);
                        throw;
                    }
                }
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                _log.LogError(ex, "Follow-up pass failed");
            }
            finally { pass++; }
        }
    }
}
