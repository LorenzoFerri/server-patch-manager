using System;
using System.Linq;
using System.Threading;
using ServerPatch.Core;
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
        Console.WriteLine($"Restart checks: interactive {snapshot.ActiveSessions}, disconnected RDP {snapshot.DisconnectedRdp}, SMB files {snapshot.OpenFiles}");
        Check.True(snapshot.ActiveSessions >= 0 && snapshot.DisconnectedRdp >= 0 && snapshot.OpenFiles >= 0,
            "Read native WTS sessions and open SMB files on the Windows runner. " + string.Join(" ", snapshot.Notes));
        var inventory = new WindowsInventory().Read();
        Check.True(inventory.Any(i => !i.PerUser), "Read native uninstall registry views");
        var history = new WindowsUpdates().History();
        Check.True(history.Count <= 2000, "The local Windows Update history query is bounded");
        // A non-existent fixture ID exercises the local WUA search callbacks without
        // requiring a particular KB, web access or any changes to the machine.
        var local = new WindowsUpdates().Verify(new() { new Patch { Id = Guid.Empty.ToString("D"), Revision = 1 } });
        Check.True(local.Count == 1 && !local[0].Success && local[0].RequiredReview,
            "An absent update must never be verified");
        Console.WriteLine("Offline WUA fixture result: " + local[0].Message);
        var runner = new ChocolateyRunner();
        var chocolatey = new ChocolateyPackages(runner, new WindowsInventory());
        var installed = chocolatey.ListAsync("", true, "", CancellationToken.None).GetAwaiter().GetResult();
        Check.True(installed.Count > 0, "Read machine packages from the runner's Chocolatey CLI");
        Console.WriteLine($"Chocolatey {runner.Run("--version").Output.Trim()} inventory passed.");
        Console.WriteLine("Read-only Windows probe passed.");
    }
}
