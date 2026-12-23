using System;
using System.Globalization;
using System.IO;
using System.Xml.Linq;
using ServerPatch.Core;

namespace ServerPatch.Windows;

// Task Scheduler uses a local wall clock for unqualified timestamps. The
// explicit UTC offset keeps both boundaries fixed across clock changes.
internal sealed class SchedulerTask
{
    internal const string SystemSid = "S-1-5-18";
    private const int InteractiveToken = 3;
    private const int ServiceAccount = 5;
    private static readonly XNamespace Ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";

    internal string Name { get; }
    internal string User { get; }
    internal int LogonType { get; }
    internal string Xml { get; }

    internal static string NameFor(string id, string mode)
    {
        if (mode is not ("run" or "restart" or "boot" or "show"))
            throw new ArgumentException("Unknown scheduled operation.");
        return $"ServerPatch-{FileStore.JobKey(id)}-{mode}";
    }

    private static string Boundary(long ticks)
    {
        var time = new DateTime(ticks, DateTimeKind.Utc);
        if (ticks % TimeSpan.TicksPerSecond != 0)
            throw new ArgumentException("A trigger time must resolve to a whole second.");
        return time.ToString("yyyy-MM-dd'T'HH:mm:ss'+00:00'", CultureInfo.InvariantCulture);
    }

    internal SchedulerTask(Job job, string mode, string executable)
    {
        Name = NameFor(job.Id, mode);
        var show = mode == "show";
        if (!job.Deferred || job.StartUtc <= 0 || job.EndUtc <= job.StartUtc || job.GraceMinutes is < 1 or > 15)
            throw new InvalidOperationException("Invalid maintenance window.");
        if ((mode is "restart" or "boot") && (job.RestartUtc <= job.StartUtc || job.RestartUtc >= job.EndUtc))
            throw new InvalidOperationException("No restart was approved within this maintenance window.");
        if (show && (string.IsNullOrEmpty(job.OperatorSid) || job.OperatorSid == SystemSid))
            throw new InvalidOperationException("The report requires an interactive operator.");

        User = show ? job.OperatorSid : SystemSid;
        LogonType = show ? InteractiveToken : ServiceAccount;
        var start = mode == "restart" ? job.RestartUtc : job.StartUtc;
        var end = mode switch
        {
            "run" => Math.Min(job.EndUtc, checked(start + job.GraceMinutes * TimeSpan.TicksPerMinute)),
            "restart" => Math.Min(job.EndUtc, checked(start + TimeSpan.TicksPerMinute)),
            _ => checked(job.EndUtc + 7 * TimeSpan.TicksPerDay)
        };
        var trigger = mode switch { "show" => "LogonTrigger", "boot" => "BootTrigger", _ => "TimeTrigger" };

        // MS-TSCH Appendix B, note 65. Server 2008 supports task schema 1.2.
        // All four operations use that same schema on newer Windows releases.
        Xml = new XElement(Ns + "Task", new XAttribute("version", "1.2"),
            new XElement(Ns + "RegistrationInfo",
                new XElement(Ns + "Description", $"Server Patch Manager {mode} for {job.Id}")),
            new XElement(Ns + "Triggers", new XElement(Ns + trigger,
                new XElement(Ns + "StartBoundary", Boundary(start)),
                new XElement(Ns + "EndBoundary", Boundary(end)),
                show ? new XElement(Ns + "UserId", User) : null)),
            new XElement(Ns + "Principals", new XElement(Ns + "Principal", new XAttribute("id", "Operator"),
                new XElement(Ns + "UserId", User),
                show ? new XElement(Ns + "LogonType", "InteractiveToken") : null,
                new XElement(Ns + "RunLevel", "HighestAvailable"))),
            new XElement(Ns + "Settings",
                new XElement(Ns + "MultipleInstancesPolicy", "IgnoreNew"),
                new XElement(Ns + "DisallowStartIfOnBatteries", true),
                new XElement(Ns + "StopIfGoingOnBatteries", false),
                new XElement(Ns + "StartWhenAvailable", mode == "run" && job.GraceMinutes > 1),
                new XElement(Ns + "AllowStartOnDemand", false),
                new XElement(Ns + "ExecutionTimeLimit", show ? "PT2H" : "PT0S"),
                new XElement(Ns + "DeleteExpiredTaskAfter", "P1D")),
            new XElement(Ns + "Actions", new XAttribute("Context", "Operator"),
                new XElement(Ns + "Exec",
                    new XElement(Ns + "Command", executable),
                    new XElement(Ns + "Arguments", mode + " " + job.Id),
                    new XElement(Ns + "WorkingDirectory", Path.GetDirectoryName(executable)))))
            .ToString(SaveOptions.DisableFormatting);
    }
}
