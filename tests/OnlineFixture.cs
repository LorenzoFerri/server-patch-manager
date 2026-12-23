using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using ServerPatch.Core;
using ServerPatch.Windows;

namespace ServerPatch.Tests;

// Explicit opt-in only. Exercise the adapter in isolation because Server Core cannot run
// a desktop maintenance plan. Neither a local feed nor a preinstalled package manager exists.
internal static class OnlineFixture
{
    private const string Package = "spm.7zip.x64.msi";

    private static void VerifyPayload(string expected)
    {
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "7-Zip", "7z.exe");
        var version = FileVersionInfo.GetVersionInfo(path).FileVersion;
        Check.True(Versions.Same(expected, version), $"Expected installed 7z.exe {expected}, found {version}.");
    }

    public static async Task Run()
    {
        Check.True(Environment.OSVersion.Platform == PlatformID.Win32NT && Environment.Is64BitProcess &&
            Environment.GetEnvironmentVariable("SPM_DISPOSABLE_ONLINE") == "1",
            "The online fixture requires the disposable Windows CI container.");
        using var user = WindowsIdentity.GetCurrent();
        Check.True(user.User?.Value == "S-1-5-93-2-1" &&
            Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion",
                "CurrentBuildNumber", "") as string == "20348", "Expected Server Core 2022 ContainerAdministrator.");
        Check.True(string.IsNullOrEmpty(PackageEnvironment.InstallRoot), "Expected a machine without Chocolatey.");

        var store = new FileStore(StoreDirectory.OpenMachine());
        var inventory = new WindowsInventory();
        using var online = new OnlineUpdates(inventory, store.Root);
        var runner = new ChocolateyRunner();
        var catalog = new ApplicationCatalog(inventory, new ChocolateyPackages(runner, inventory),
            new FeedArchive(store, runner), online);
        VerifyPayload("26.05");
        var rows = await catalog.DiscoverAsync(new Settings(), true, null, CancellationToken.None);
        var row = rows.Single(r => r.App.PackageId == Package);
        Check.True(Versions.Same("26.05", row.App.Version), "Baseline MSI registration is missing or inconsistent.");
        var change = row.Offer;
        Check.True(change?.Action == PackageAction.Online && change.Target.Id == Package &&
            Versions.Compare(change.Target.Version, row.App.Version) > 0, "Missing 7-Zip online offer. " + row.Status);
        await online.ValidateAsync(change, CancellationToken.None);
        int starts = 0;
        var result = await online.ApplyAsync(change, step => Console.WriteLine(step.Message),
            () => Check.Equal(1, ++starts, "Unexpected additional installer"));
        Check.Equal(1, starts, "Installer launch count");
        Check.True(result.Success && !result.RequiredReview && !result.Restart, result.Message);
        var updated = inventory.Read().Single(a => a.PackageId == Package);
        Check.True(Versions.Same(change.Target.Version, updated.Version), "Unexpected installed MSI version.");
        VerifyPayload(change.Target.Version);
        Check.True(string.IsNullOrEmpty(PackageEnvironment.InstallRoot), "Online upgrade installed Chocolatey.");
        Console.WriteLine($"PASS Online 7-Zip x64 MSI upgrade {row.App.Version} to {updated.Version}. Registry and file verified.");
    }
}
