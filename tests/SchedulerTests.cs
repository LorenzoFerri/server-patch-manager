using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using ServerPatch.Core;
using ServerPatch.Windows;

namespace ServerPatch.Tests;

internal static class SchedulerTests
{
    private static readonly XNamespace Ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";

    public static void Run()
    {
        var start = new DateTime(2030, 10, 27, 0, 30, 0, DateTimeKind.Utc);
        var job = new Job
        {
            Deferred = true, Id = Guid.NewGuid().ToString("N"), OperatorSid = "S-1-5-21-1-2-3-1001",
            StartUtc = start.Ticks, EndUtc = start.AddHours(3).Ticks, RestartUtc = start.AddHours(1).Ticks
        };
        var exe = Path.Combine(Path.GetTempPath(), "Build & test", "ServerPatch.exe");
        foreach (string action in new[] { "run", "restart", "boot", "show" })
        {
            var task = new SchedulerTask(job, action, exe);
            var xml = XElement.Parse(task.Xml);
            var trigger = xml.Element(Ns + "Triggers").Elements().Single();
            var settings = xml.Element(Ns + "Settings");
            var command = xml.Element(Ns + "Actions").Elements().Single();
            Check.Equal(action + " " + job.Id, (string)command.Element(Ns + "Arguments"), "Only mode and job ID on task command line");
            Check.Equal(exe, (string)command.Element(Ns + "Command"), "Executable path survives XML escaping");
            Check.Equal("IgnoreNew", (string)settings.Element(Ns + "MultipleInstancesPolicy"), "No concurrent task instances");
            Check.True(!(bool)settings.Element(Ns + "AllowStartOnDemand"), "No manual launch");
            Check.Equal(action == "run", (bool)settings.Element(Ns + "StartWhenAvailable"), "Late starts only for run");
            Check.Equal(action == "show" ? job.OperatorSid : "S-1-5-18", task.User, "Task identity");
            Check.Equal(action == "show" ? 3 : 5, task.LogonType, "No stored credentials");
            Check.Equal(action == "restart" ? "2030-10-27T01:30:00+00:00" : "2030-10-27T00:30:00+00:00",
                (string)trigger.Element(Ns + "StartBoundary"), "Absolute UTC trigger across daylight saving time");
            var expected = action switch
            {
                "run" => "2030-10-27T00:35:00+00:00",
                "restart" => "2030-10-27T01:31:00+00:00",
                _ => "2030-11-03T03:30:00+00:00"
            };
            Check.Equal(expected, (string)trigger.Element(Ns + "EndBoundary"), "Bounded trigger lifetime");
            Check.Equal(action switch { "show" => "LogonTrigger", "boot" => "BootTrigger", _ => "TimeTrigger" },
                trigger.Name.LocalName, "Trigger type");
            if (action == "show") Check.Equal(job.OperatorSid, (string)trigger.Element(Ns + "UserId"), "Operator logon only");
        }
        job.RestartUtc = 0;
        Check.Throws<InvalidOperationException>(() => new SchedulerTask(job, "restart", exe), "No restart without consent");
        Check.Throws<InvalidOperationException>(() => new SchedulerTask(job, "boot", exe), "No boot check without consent");
        Check.Throws<ArgumentException>(() => new SchedulerTask(job, "other", exe), "Unsupported operation");
        Check.Throws<InvalidDataException>(() => SchedulerTask.NameFor("../path", "show"), "Non-canonical ID");
        Check.Throws<InvalidDataException>(() => SchedulerRuntime.Validate("", "../engine"), "Non-canonical runtime hash");
        job.Deferred = false;
        Check.Throws<InvalidOperationException>(() => new SchedulerTask(job, "run", exe), "No task for immediate work");
        VerifyRuntimeContents();
    }

    private static void VerifyRuntimeContents()
    {
        var directory = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            foreach (var file in new[] { "ServerPatch.exe", "ServerPatch.Windows.dll", "ServerPatch.Core.dll", "ServerPatch.Desktop.dll" })
                File.WriteAllText(Path.Combine(directory, file), file);
            var initial = SchedulerRuntime.Fingerprint(directory);
            File.AppendAllText(Path.Combine(directory, "ServerPatch.Core.dll"), "changed");
            var modified = SchedulerRuntime.Fingerprint(directory);
            Check.True(initial != modified, "Every assembly participates in runtime identity");
            File.WriteAllText(Path.Combine(directory, "ServerPatch.exe.config"), "<configuration/>");
            Check.True(modified != SchedulerRuntime.Fingerprint(directory), "Configuration is bound to the build");
            File.WriteAllText(Path.Combine(directory, "Other.dll"), "unexpected");
            Check.Throws<InvalidDataException>(() => SchedulerRuntime.Fingerprint(directory), "Unexpected runtime files");
            File.Delete(Path.Combine(directory, "Other.dll"));
            File.Delete(Path.Combine(directory, "ServerPatch.Desktop.dll"));
            Check.Throws<InvalidDataException>(() => SchedulerRuntime.Fingerprint(directory), "Missing runtime files");
        }
        finally { Directory.Delete(directory, true); }
    }
}
