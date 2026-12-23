using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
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
            Check.Equal("1.2", (string)xml.Attribute("version"), "One XML schema from Server 2008 through 2025");
            var principal = xml.Element(Ns + "Principals").Elements().Single();
            Check.Equal(task.User, (string)principal.Element(Ns + "UserId"), "XML principal agrees with COM user");
            Check.Equal(action == "show" ? "InteractiveToken" : null, (string)principal.Element(Ns + "LogonType"),
                "Service account logon is specified via COM, interactive logon via XML and COM");
            Check.Equal((string)principal.Attribute("id"), (string)xml.Element(Ns + "Actions").Attribute("Context"),
                "Action runs under its declared principal");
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
        var restartCommand = WindowsScheduler.RestartCommand();
        Check.Equal(Path.Combine(Environment.SystemDirectory, "shutdown.exe"), restartCommand.FileName, "System shutdown utility");
        Check.Equal("/r /t 0 /d p:2:17", restartCommand.Arguments, "Planned local restart with no explicit or implied force");
        Check.True(!restartCommand.UseShellExecute, "No interactive shell for SYSTEM");
        VerifyRegistrations(exe);
        VerifyRuntimeContents();
        if (Environment.OSVersion.Platform == PlatformID.Win32NT && Environment.GetCommandLineArgs().Contains("--windows"))
            ValidateWindowsXml();
    }

    private static void ValidateWindowsXml()
    {
        // TASK_VALIDATE_ONLY checks the XML without registering a task.
        // Never combine it with creation, update or execution flags.
        const int ValidateOnly = 0x1;
        using var identity = WindowsIdentity.GetCurrent();
        var start = DateTime.UtcNow.Date.AddDays(2);
        var job = new Job
        {
            Deferred = true, Id = Guid.NewGuid().ToString("N"), OperatorSid = identity.User.Value,
            StartUtc = start.Ticks, EndUtc = start.AddHours(3).Ticks, RestartUtc = start.AddHours(1).Ticks
        };
        var testPath = Path.Combine(Path.GetTempPath(), "Schema & validation " + job.Id, "NeverRun.exe");
        dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", true));
        service.Connect();
        dynamic folder = service.GetFolder(@"\");
        foreach (var action in new[] { "run", "restart", "boot", "show" })
        {
            var task = new SchedulerTask(job, action, testPath);
            Console.WriteLine($"Validating {action} XML with Windows Task Scheduler");
            folder.RegisterTask(task.Name, task.Xml, ValidateOnly, task.User, null, task.LogonType, null);
            Check.True(IsAbsent(task.Name), "Validation must leave no registered " + action + " task");
        }

        bool IsAbsent(string name)
        {
            const int FileNotFound = unchecked((int)0x80070002);
            const int PathNotFound = unchecked((int)0x80070003);
            try { return (object)folder.GetTask(name) == null; }
            catch (Exception ex) when (ex.HResult is FileNotFound or PathNotFound)
            {
                return true;
            }
        }
    }

    private static void VerifyRegistrations(string exe)
    {
        var start = DateTime.UtcNow.Date.AddDays(2);
        var job = new Job
        {
            Deferred = true, Id = Guid.NewGuid().ToString("N"), OperatorSid = "S-1-5-21-1-2-3-1001",
            StartUtc = start.Ticks, EndUtc = start.AddHours(3).Ticks, RestartUtc = start.AddHours(1).Ticks
        };

        var service = new SchedulerFolderDouble();
        var folder = new SchedulerFolder(service);
        string Name(string mode) => SchedulerTask.NameFor(job.Id, mode);
        folder.Register(job, exe);
        Check.True(service.Names.SetEquals(new[] { Name("run"), Name("show"), Name("boot") }),
            "Register boot checks before any restart can be requested");
        Check.True(!folder.IsRunning(job), "A missing restart task and idle workers allow review");
        folder.Create(new SchedulerTask(job, "restart", exe));
        service.State = 4;
        Check.True(folder.IsRunning(job), "A running task blocks review");
        service.State = 2;
        Check.True(folder.IsRunning(job), "A queued task blocks review");
        folder.Remove(job, true);
        Check.True(service.Names.SetEquals(new[] { Name("show") }), "Preserve the logon task until acknowledged");
        folder.Remove(job, false);
        Check.Equal(0, service.Names.Count, "Server 2008 missing task paths are safe to remove again");

        service.Missing = unchecked((int)0x80070002);
        job.RestartUtc = 0;
        folder.Register(job, exe);
        Check.True(service.Names.SetEquals(new[] { Name("run"), Name("show") }), "No reboot task on a no-restart plan");
        folder.Remove(job, false);
        Check.True(!folder.IsRunning(job), "Missing task files are handled on newer systems");
        service.Names.Add(Name("run"));
        Check.Throws<ArgumentException>(() => folder.Register(job, exe), "Refuse duplicate task creation");
        Check.True(service.Names.SetEquals(new[] { Name("run") }), "Roll back only tasks created by this registration");
        service.Missing = unchecked((int)0x80070005);
        Check.Throws<COMException>(() => folder.IsRunning(job), "An inaccessible task is not known to be idle");
        Check.Throws<AggregateException>(() => folder.Remove(job, false), "Cleanup reports access failures");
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

// Exposes the late-bound Task Scheduler members used by SchedulerFolder.
// This double never uses COM, registers tasks or launches processes.
public sealed class SchedulerFolderDouble
{
    public HashSet<string> Names { get; } = new();
    public int State { get; set; } = 3;
    public int Missing { get; set; } = unchecked((int)0x80070003);

    public void RegisterTask(string name, string xml, int flags, string user, object password, int logon, string acl)
    {
        Check.True(flags == 2 && password == null, "Create-only registration with no password");
        Check.True(logon == (user == "S-1-5-18" ? 5 : 3), "Service or interactive token matching the task account");
        if (!Names.Add(name)) throw new ArgumentException("Task already exists.");
    }

    public void DeleteTask(string name, int flags)
    {
        if (!Names.Remove(name)) throw new COMException("Task unavailable.", Missing);
    }

    public SchedulerFolderDouble GetTask(string name) =>
        Names.Contains(name) ? this : throw new COMException("Task unavailable.", Missing);
}
