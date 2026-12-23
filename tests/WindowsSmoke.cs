using System;
using System.Linq;
using ServerPatch.Windows;

namespace ServerPatch.Tests;

// Explicit opt-in for Windows CI. No remote search, task creation or installation.
internal static class WindowsSmoke
{
    public static void Run()
    {
        var snapshot = new WindowsHost().Inspect();
        Console.WriteLine($"Native probe build {snapshot.Build}, role {snapshot.Role}, services {snapshot.RunningServices.Count}, issues {snapshot.Issues.Count}");
        foreach (var issue in snapshot.Issues) Console.WriteLine(issue.Split('(').First());
        Check.True(snapshot.Server && snapshot.Admin && snapshot.Build > 0 && snapshot.BootId.Length > 0,
            "Read the native server identity under the Windows runner account");
        Check.True(snapshot.RunningServices.Count > 0 && snapshot.Zone.Length > 0 && snapshot.FreeBytes > 0,
            "Read service names, zone and system volume");
        var inventory = new WindowsInventory().Read();
        Check.True(inventory.Any(i => !i.PerUser), "Read native uninstall registry views");
        var history = new WindowsUpdates().History();
        Check.True(history.Count <= 2000, "The local Windows Update history query is bounded");
        Console.WriteLine("Read-only Windows probe passed.");
    }
}
