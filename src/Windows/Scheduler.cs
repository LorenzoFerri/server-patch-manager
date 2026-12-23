using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Principal;
using System.Threading;
using ServerPatch.Core;

namespace ServerPatch.Windows;

public sealed class WindowsScheduler : IScheduler
{
    private readonly string root;
    private long authorizedRestart;

    public WindowsScheduler(string root) => this.root = root;

    private static void CheckIdentity(Job job, bool interactive)
    {
        using var current = WindowsIdentity.GetCurrent();
        if (!job.Deferred || !string.Equals(job.Host, Environment.MachineName, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The job was not scheduled for this server.");
        if (interactive ? current.IsSystem || current.User.Value != job.OperatorSid || !Environment.UserInteractive
                        : !current.IsSystem)
            throw new UnauthorizedAccessException("Unexpected task account.");
    }

    public void Register(Job job)
    {
        CheckIdentity(job, true);
        job.EngineHash = SchedulerRuntime.Stage(root);
        var executable = SchedulerRuntime.Validate(root, job.EngineHash);
        SchedulerFolder.Open().Register(job, executable);
    }

    public void ScheduleRestart(Job job)
    {
        CheckIdentity(job, false);
        var task = new SchedulerTask(job, "restart", SchedulerRuntime.Validate(root, job.EngineHash));
        var folder = SchedulerFolder.Open();
        if (!job.RestartNeeded || job.RestartUtc <= DateTime.UtcNow.Ticks)
            throw new InvalidOperationException("No future restart is due.");
        folder.Create(task);
    }

    public void Remove(Job job, bool keepShow)
    {
        if (job.Deferred) SchedulerFolder.Open().Remove(job, keepShow);
    }

    public bool IsRunning(Job job) => job.Deferred && SchedulerFolder.Open().IsRunning(job);

    public void ValidateWorker(Job job, string mode)
    {
        SchedulerTask.NameFor(job.Id, mode);
        CheckIdentity(job, mode == "show");
        var expected = SchedulerRuntime.Validate(root, job.EngineHash);
        if (!string.Equals(Assembly.GetEntryAssembly().Location, expected, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The task is running from an unexpected location.");

        if (mode == "restart" && job.RestartNeeded && job.RestartUtc > job.StartUtc && job.RestartUtc < job.EndUtc)
            Interlocked.Exchange(ref authorizedRestart, job.RestartUtc);
    }

    // A positive shutdown timeout would implicitly force applications closed.
    internal static ProcessStartInfo RestartCommand() =>
        new(Path.Combine(Environment.SystemDirectory, "shutdown.exe"), "/r /t 0 /d p:2:17")
        { UseShellExecute = false, CreateNoWindow = true };

    public void Restart()
    {
        var command = RestartCommand();
        var start = Interlocked.Exchange(ref authorizedRestart, 0);
        var now = DateTime.UtcNow.Ticks;
        if (start == 0 || now < start || now - start >= TimeSpan.TicksPerMinute)
            throw new InvalidOperationException("No validated restart is authorized at this time.");
        using var process = Process.Start(command);
        process.WaitForExit();
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"Windows refused the restart (code {process.ExitCode}).");
    }
}

// Scope creation and cleanup to one local Task Scheduler connection.
internal sealed class SchedulerFolder
{
    // MS-TSCH Appendix B, note 78. A missing task in the root folder can
    // report ERROR_PATH_NOT_FOUND on Server 2008 and ERROR_FILE_NOT_FOUND later.
    private const int FileNotFound = unchecked((int)0x80070002);
    private const int PathNotFound = unchecked((int)0x80070003);
    private const int CreateOnly = 2;
    private const string TaskAcl = "D:P(A;;FA;;;SY)(A;;FA;;;BA)";
    private static readonly string[] Workers = { "restart", "run", "boot" };

    private readonly dynamic folder;
    internal SchedulerFolder(object folder) => this.folder = folder;

    internal static SchedulerFolder Open()
    {
        dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", true));
        service.Connect();
        return new SchedulerFolder(service.GetFolder(@"\"));
    }

    internal void Create(SchedulerTask task)
    {
        folder.RegisterTask(task.Name, task.Xml, CreateOnly, task.User, null, task.LogonType, TaskAcl);
    }

    private void Delete(IEnumerable<string> names)
    {
        var errors = new List<Exception>();
        foreach (var name in names)
        {
            try { folder.DeleteTask(name, 0); }
            catch (Exception ex) when (ex.HResult is FileNotFound or PathNotFound) { /* Expired or already removed. */ }
            catch (Exception ex) { errors.Add(new InvalidOperationException("Cannot remove " + name, ex)); }
        }
        if (errors.Count > 0) throw new AggregateException("Scheduled task cleanup incomplete.", errors);
    }

    internal void Register(Job job, string executable)
    {
        var registered = new Stack<string>();
        // Register the time trigger last, once reporting and recovery are ready.
        var modes = job.RestartUtc == 0 ? new[] { "show", "run" } : new[] { "show", "boot", "run" };
        try
        {
            foreach (var mode in modes)
            {
                var task = new SchedulerTask(job, mode, executable);
                var now = DateTime.UtcNow;
                if (job.StartUtc <= now.Ticks || job.StartUtc > now.AddDays(14).Ticks)
                    throw new InvalidOperationException("The scheduled start must be within the next 14 days.");
                Create(task);
                registered.Push(task.Name);
            }
        }
        catch (Exception failure)
        {
            try { Delete(registered); }
            catch (Exception cleanup) { throw new AggregateException(failure, cleanup); }
            throw;
        }
    }

    internal void Remove(Job job, bool keepShow)
    {
        var modes = keepShow ? Workers : Workers.Concat(new[] { "show" });
        Delete(modes.Select(mode => SchedulerTask.NameFor(job.Id, mode)));
    }

    internal bool IsRunning(Job job)
    {
        foreach (var mode in Workers)
        {
            var name = SchedulerTask.NameFor(job.Id, mode);
            try
            {
                int state = (int)folder.GetTask(name).State;
                if (state is 2 or 4) return true; // Queued or running.
                if (state is not (1 or 3)) throw new InvalidOperationException("Unknown task state for " + name);
            }
            catch (Exception ex) when (ex.HResult is FileNotFound or PathNotFound) { /* No registered worker. */ }
        }
        return false;
    }
}
