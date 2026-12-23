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
// a desktop maintenance plan. The image is seeded only with the older release.
internal static class OnlineFixture
{
    private static void VerifyPayload(string expected, string architecture)
    {
        var folder = architecture == "x86" ? Environment.SpecialFolder.ProgramFilesX86 : Environment.SpecialFolder.ProgramFiles;
        var path = Path.Combine(Environment.GetFolderPath(folder), "7-Zip", "7z.exe");
        using var image = File.OpenRead(path);
        Check.Equal(architecture, InventoryImage.Architecture(image), "7z.exe architecture");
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

        var variant = Environment.GetEnvironmentVariable("SPM_TEST_VARIANT");
        Check.True(variant is "x86.exe" or "x64.msi", "Expected a supported fixture variant.");
        string architecture = variant.Substring(0, 3);
        string package = "spm.7zip." + variant;
        var store = new FileStore(StoreDirectory.OpenMachine());
        var inventory = new WindowsInventory();
        using var online = new OnlineUpdates(inventory, store.Root);
        var catalog = new ApplicationCatalog(inventory, online);
        VerifyPayload("26.05", architecture);
        var rows = await catalog.DiscoverAsync(new Settings(), null, CancellationToken.None);
        var row = rows.Single(r => r.App.PackageId == package);
        Check.True(Versions.Same("26.05", row.App.Version), "Baseline registration is missing or inconsistent.");
        var change = row.Offer;
        Check.True(change != null && change.Target.Id == package &&
            Versions.Compare(change.Target.Version, row.App.Version) > 0, "Missing 7-Zip online offer. " + row.Status);
        await online.ValidateAsync(change, CancellationToken.None);
        int starts = 0;
        var result = await online.ApplyAsync(change, step => Console.WriteLine(step.Message),
            () => Check.Equal(1, ++starts, "Unexpected additional installer"));
        Check.Equal(1, starts, "Installer launch count");
        Check.True(result.Success && !result.RequiredReview && !result.Restart, result.Message);
        var updated = inventory.Read().Single(a => a.PackageId == package);
        Check.True(Versions.Same(change.Target.Version, updated.Version), "Unexpected installed version.");
        VerifyPayload(change.Target.Version, architecture);
        Console.WriteLine($"PASS Online 7-Zip {variant} upgrade {row.App.Version} to {updated.Version}. Registry and file verified.");
    }
}
