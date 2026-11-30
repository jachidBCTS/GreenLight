using Microsoft.Data.Sqlite;
using SchoolFlow.Web.Services;

namespace SchoolFlow.Tests;

/// <summary>Nov 29 batch: database outage detection (queue #22) and background-job lights (#24).</summary>
public sealed class BatchNov29Tests
{
    [Fact]
    public void DatabaseErrors_AreRecognised_ThroughWrappers()
    {
        Assert.True(DatabaseHealth.LooksLikeDatabase(new SqliteException("unable to open database file", 14)));
        Assert.True(DatabaseHealth.LooksLikeDatabase(new InvalidOperationException("wrapper", new SqliteException("busy", 5))));
        Assert.True(DatabaseHealth.LooksLikeDatabase(new TimeoutException()));
        Assert.False(DatabaseHealth.LooksLikeDatabase(new InvalidOperationException("a bug")));
        Assert.False(DatabaseHealth.LooksLikeDatabase(null));
    }

    [Fact]
    public void JobLights_GoLate_WhenAJobStopsRunning()
    {
        var beats = new JobHeartbeats();
        var job = JobHeartbeats.Jobs.Single(j => j.Key == JobHeartbeats.Tickets);   // every 15 minutes, first after 2
        var start = beats.StartedUtc;

        Assert.Equal(JobHeartbeats.State.Waiting, beats.Status(job, start.AddMinutes(5), databaseDown: false).State);
        Assert.Equal(JobHeartbeats.State.Late, beats.Status(job, start.AddHours(2), databaseDown: false).State);

        beats.Ran(job.Key);
        var ran = beats.Last(job.Key)!.AtUtc;
        Assert.Equal(JobHeartbeats.State.Ok, beats.Status(job, ran.AddMinutes(20), false).State);
        Assert.Equal(JobHeartbeats.State.Late, beats.Status(job, ran.AddMinutes(45), false).State);
        Assert.Equal(JobHeartbeats.State.Failed, beats.Status(job, ran.AddMinutes(1), databaseDown: true).State);

        beats.Failed(job.Key, new Exception("Freshservice said no"));
        var (state, text) = beats.Status(job, DateTime.UtcNow, false);
        Assert.Equal(JobHeartbeats.State.Failed, state);
        Assert.Contains("Freshservice said no", text);

        beats.Off(JobHeartbeats.Email, "Off on purpose");
        Assert.Equal(JobHeartbeats.State.Off, beats.Status(JobHeartbeats.Jobs.Single(j => j.Key == JobHeartbeats.Email), DateTime.UtcNow, false).State);
    }

    [Fact]
    public void FreshserviceSearches_ShareOneSiteWideAllowance()
    {
        using var gate = new FreshserviceSearchGate();
        var allowed = Enumerable.Range(0, 100).Count(_ => gate.TryTake());
        Assert.Equal(FreshserviceSearchGate.Burst, allowed);   // a burst, then one a second for everyone together
    }
}
