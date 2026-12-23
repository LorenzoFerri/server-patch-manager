using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using ServerPatch.Core;
using ServerPatch.Windows;

namespace ServerPatch.Tests;

internal static class SessionLogsTests
{
    private sealed class Clock : IClock
    {
        public long UtcNow => new DateTime(2025, 1, 1, 1, 2, 3, DateTimeKind.Utc).Ticks;
    }

    public static void Run()
    {
        var previous = CultureInfo.CurrentCulture;
        var path = Path.GetTempFileName();
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("ar-SA");
            var clock = new Clock();
            var zone = TimeZoneInfo.CreateCustomTimeZone("Example", TimeSpan.FromHours(2), "Example", "Example");
            var logs = new SessionLogs(clock, path, zone);
            CheckSession(logs);
            CheckCbs(path, logs, clock);
            CheckIncident(clock);
            File.Delete(path);
            Check.True(logs.Read(new Job { StartedUtc = clock.UtcNow }, true, true).Contains("non disponibile"),
                "CBS file may be missing");
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
            File.Delete(path);
        }
    }

    private static void CheckSession(SessionLogs logs)
    {
        var job = new Job { Phase = Phase.Failed, Status = "Interrupted" };
        job.Log.Add("first\nsecond");
        job.Results.Add(new ItemResult { Name = "Good", Success = true, Restart = true });
        job.Results.Add(new ItemResult { Name = "Inspect", Success = true, RequiredReview = true });
        job.Results.Add(new ItemResult { Name = "Broken", Code = "0x80070070", Message = "Disk full" });
        job.Warnings.Add("Warning details");
        string all = logs.Read(job, false, false);
        Check.True(all.Contains("first second") && all.Contains("Good") && all.Contains("Riavvio necessario"), "Job log");
        string failures = logs.Read(job, false, true);
        Check.True(!failures.Contains("Good") && !failures.Contains("first"), "Structured error filter");
        Check.True(failures.Contains("Inspect") && failures.Contains("Warning details"), "Review and warning details");
        Check.True(failures.Contains("Broken") && failures.Contains("0x80070070") && failures.Contains("Interrupted"),
            "Job failure details");
        job.Log.AddRange(Enumerable.Repeat("entry", 1000));
        var tail = logs.Read(job, false, false);
        Check.Equal(600, tail.Split('\n').Length, "Bounded log output");
        Check.True(!tail.Contains("first") && tail.Contains("Broken"), "Tail keeps recent outcomes");
    }

    private static void CheckCbs(string path, SessionLogs logs, Clock clock)
    {
        var job = new Job();
        Check.True(logs.Read(job, true, false).Contains("Intervallo della sessione"), "No CBS attribution before start");
        job.StartedUtc = clock.UtcNow - TimeSpan.FromSeconds(2).Ticks + 1;
        job.EndedUtc = clock.UtcNow - TimeSpan.FromSeconds(1).Ticks;
        File.WriteAllLines(path, new[]
        {
            "2025-01-01 03:02:01, Error     CBS  outside tail",
            new string('x', 300000),
            "2025-01-01 03:02:00, Error     CBS  before",
            "2025-01-01 03:02:01, Info      CBS  Error count zero",
            "2025-01-01 03:02:01, Warning   CBS  alert",
            "2025-01-01 03:02:02, Error     CBS  failure",
            "2025-01-01 03:02:03, Error     CBS  current",
            "2025-01-01 03:02:04, Error     CBS  future",
            "2025-31-12 03:02:02, Error     CBS  malformed"
        }, Encoding.UTF8);
        using var writer = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
        string all = logs.Read(job, true, false);
        Check.True(all.Contains("Error count zero") && all.Contains("alert") && all.Contains("failure"),
            "CBS local offset and inclusive second precision");
        Check.Equal(3, all.Split('\n').Length, "CBS byte limit and timestamp filter");
        string errors = logs.Read(job, true, true);
        Check.True(!errors.Contains("Error count zero") && errors.Contains("failure") && errors.Contains("alert"),
            "CBS filters by severity");
        job.EndedUtc = 0;
        string live = logs.Read(job, true, true);
        Check.True(live.Contains("current") && !live.Contains("future"), "Clock bounds an open window");
        job.Baseline.Zone = "Other";
        Check.True(logs.Read(job, true, false).Contains("fuso orario è cambiato"), "Reject changed CBS time zone");
    }

    private static void CheckIncident(Clock clock)
    {
        var evt = new UpdateEvent { Operation = "Install", Result = "Failed", Code = "0x800f081f", Utc = clock.UtcNow, Revision = 6 };
        string query = "";
        var explanation = SessionLogs.Explain(evt, filter => { query = filter; return "sample event"; });
        Check.True(explanation.Contains("Installazione  Non riuscita") && evt.Result == "Failed" && evt.Operation == "Install",
            "Translate operation and result only for display");
        Check.True(explanation.Contains("file di origine") && explanation.Contains("sample event"), "HRESULT and event details");
        Check.True(query.Contains("2025-01-01T00:57:03.0000000Z") && query.Contains("2025-01-01T01:07:03.0000000Z"),
            "Invariant System event interval");
        evt.Result = "Succeeded";
        string success = SessionLogs.Explain(evt, _ => throw new Exception("Unexpected event lookup"));
        Check.True(success.Contains("revisione 6") && !success.Contains("file di origine"), "No failure analysis after success");
        evt.Result = "Succeeded with errors";
        evt.Code = "0xFFFFFFFF";
        var partial = SessionLogs.Explain(evt, _ => "sample event");
        Check.True(partial.Contains("Nessuna diagnosi specifica") && partial.Contains("sample event"), "Partial update result");
        evt.Utc = 0;
        Check.True(SessionLogs.Explain(evt, _ => throw new Exception("No timestamp")).Contains("Data e ora dell'aggiornamento non disponibili"),
            "Unknown time skips event query");
    }
}
