using Microsoft.Data.SqlClient;
using SchoolFlow.Core.Freshservice;

namespace SchoolFlow.Web.Services;

/// <summary>
/// Queue #126: connection checks say what went wrong in plain words, without server, database, table, host or
/// folder names. The full error goes to the server's event log, where whoever fixes it can read it.
/// </summary>
public static class ConnectionProblem
{
    public const string SeeLog = "Details are in the server's event log.";

    /// <summary>A short reason for an admin page; never the exception's own text (it often names the server).</summary>
    public static string Plain(Exception ex) => ex switch
    {
        SqlException sql => sql.Number switch
        {
            18456 or 18452 => "The database server refused the sign-in.",
            4060 => "The database could not be opened, or the sign-in has no access to it.",
            208 => "The table or view named in the settings was not found.",
            207 => "A column named in the settings was not found.",
            229 or 230 or 262 => "The sign-in has no permission to read it.",
            -2 => "The database server took too long to answer.",
            _ when sql.Class >= 20 || sql.Number is 53 or -1 or 2 or 40 or 10060 or 10061 or 11001 or 11004
                => "Could not reach the database server.",
            _ => "The database server reported an error.",
        },
        InvalidOperationException or ArgumentException => "The connection setting is not valid.",
        // These messages are written by Greenlight itself and do not name the server.
        FreshserviceException or EmailException => ex.Message,
        HttpRequestException => "Could not reach the service.",
        OperationCanceledException or TimeoutException => "No answer in time.",
        UnauthorizedAccessException => "No permission.",
        IOException => "Could not write a test file there.",
        _ => "Something went wrong.",
    };

    /// <summary>Writes the full error to the log and returns the plain reason plus where to find the rest.</summary>
    public static string LogAndDescribe(ILogger log, string what, Exception ex)
    {
        log.LogWarning(new EventId(2301, "ConnectionCheckFailed"), ex, "Connection check failed: {What}", what);
        return Plain(ex) + " " + SeeLog;
    }
}
