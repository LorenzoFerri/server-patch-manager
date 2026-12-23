using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.InteropServices;
using ServerPatch.Core;
using ServerPatch.Windows;

namespace ServerPatch.Tests;

internal static class ReadinessTests
{
    public static void Run()
    {
        ServiceNames();
        RecheckAll();
        Deadline();
        NativeLayout();
        if (Environment.GetCommandLineArgs().Contains("--windows")) NativeReadOnly();
    }

    private static void ServiceNames()
    {
        var names = HostReadiness.CriticalServices(new[]
        {
            "vmms", "VMMS", "Spooler", "SQLAgent$LAB", "Acronis Scheduler", "MSSQL$東京"
        });
        Check.Equal(4, names.Length, "Only unique critical service names");
        Check.True(names.Contains("SQLAgent$LAB") && names.Contains("Acronis Scheduler") && names.Contains("MSSQL$東京"),
            "Instance names, spaces and Unicode are preserved");
        foreach (string value in new[] { null, "", "  ", "MSSQL\0Server", "Acronis\rtest", "MSSQL/child",
                     "MSSQL\\child", new string('A', 257) })
            Check.Throws<InvalidOperationException>(() => HostReadiness.CriticalServices(new[] { value }),
                "Invalid service name rejected before SCM access");

        var job = new Job();
        job.Baseline.RunningServices.Add("Spooler");
        new HostReadiness().WaitForServices(job); // No SCM access on a host with no monitored services.
    }

    private static void RecheckAll()
    {
        var snapshots = new Queue<string[]>(new[]
        {
            new[] { "DNS", "Netlogon" }, new[] { "Netlogon" }, new[] { "DNS" }, Array.Empty<string>()
        });
        var events = new List<string>();
        var budget = TimeSpan.FromMinutes(1);
        HostReadiness.WaitUntilRunning(snapshots.Dequeue, (name, remaining) =>
        {
            Check.True(remaining > TimeSpan.Zero && remaining <= budget, "One shared service deadline");
            budget = remaining;
            events.Add(name);
            return true;
        }, budget);
        Check.True(events.SequenceEqual(new[] { "DNS", "Netlogon", "DNS" }),
            "Recheck a service that stopped again before the last one started");
        Check.Equal(0, snapshots.Count, "Confirm the whole baseline after the final event");

        HostReadiness.WaitUntilRunning(Array.Empty<string>, (_, _) =>
            throw new Exception("Unexpected notification registration"), TimeSpan.Zero);
        Check.Throws<Win32Exception>(() => HostReadiness.WaitUntilRunning(() => new[] { "DNS" },
            (_, _) => throw new Win32Exception(5), TimeSpan.FromMinutes(1)), "SCM error stops verification");
    }

    private static void Deadline()
    {
        int reads = 0;
        var failure = Check.Throws<TimeoutException>(() => HostReadiness.WaitUntilRunning(
            () => ++reads == 1 ? new[] { "DNS" } : new[] { "vmms", "W3SVC" },
            (_, _) => false, TimeSpan.FromMinutes(1)), "Deadline reached");
        Check.True(failure.Message.Contains("vmms") && failure.Message.Contains("W3SVC") && !failure.Message.Contains("DNS"),
            "Timeout reports the current missing set");
        reads = 0;
        HostReadiness.WaitUntilRunning(() => ++reads == 1 ? new[] { "DNS" } : Array.Empty<string>(),
            (_, _) => false, TimeSpan.FromMinutes(1));
        Check.Equal(2, reads, "Account for a final transition racing the timeout");
    }

    private static void NativeLayout()
    {
        bool x64 = IntPtr.Size == 8;
        Type record = typeof(HostReadiness.Notification);
        Check.Equal(x64 ? 80 : 60, Marshal.SizeOf(record), "SERVICE_NOTIFY_2W size");
        Check.Equal(x64 ? 24 : 12, Marshal.OffsetOf(record, "Error").ToInt32(), "Notification status offset");
        Check.Equal(x64 ? 64 : 52, Marshal.OffsetOf(record, "Triggered").ToInt32(), "Triggered event offset");
    }

    private static void NativeReadOnly()
    {
        using var reader = new HostReadiness.ServiceReader();
        Check.True(reader.IsRunning("RpcSs"), "Local RPC service available");
        Check.True(reader.AwaitRunning("RpcSs", TimeSpan.FromSeconds(10)),
            "SCM delivers an APC for an already running service");
        // Exercise cancellation and drain on another fresh handle without stopping a service.
        reader.AwaitRunning("DcomLaunch", TimeSpan.Zero);
        Check.True(reader.IsRunning("DcomLaunch"), "SCM query after notification cancellation");
        Console.WriteLine("Read-only SCM notification and cancellation passed.");
    }
}
