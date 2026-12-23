using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using ServerPatch.Core;
using ServerPatch.Windows;

namespace ServerPatch.Tests;

// Invoked explicitly by FreshSetup.ps1 inside the disposable, disconnected container.
internal sealed class OfflineFixture : IInventory
{
    private const string Id = "spm-lab-fixture";
    private readonly Settings settings = new() { Mappings = { ["spm.7zip.x64.exe"] = Id } };

    // Reuse a supported profile for validation. The only installed payload is version.txt.
    public List<AppInfo> Read()
    {
        var item = Products.Catalog(settings.Mappings).Single(p => p.PackageId == Id);
        item.Key = "fixture/" + Id;
        item.Name = Id;
        item.Publisher = "Server Patch Manager";
        var file = Path.Combine(PackageEnvironment.InstallRoot, "lib", Id, "tools", "version.txt");
        item.Version = File.ReadAllText(file).Trim();
        return new() { item };
    }

    public static async Task Run()
    {
        Check.True(Environment.OSVersion.Platform == PlatformID.Win32NT &&
            Environment.GetEnvironmentVariable("SPM_DISPOSABLE_OFFLINE") == "1",
            "The offline fixture requires the isolated Windows CI container.");
        using var user = WindowsIdentity.GetCurrent();
        Check.True(user.User?.Value == "S-1-5-93-2-1" &&
            Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion",
                "CurrentBuildNumber", "") as string == "20348", "Expected Server Core 2022 ContainerAdministrator.");

        var fixture = new OfflineFixture();
        var packages = new ChocolateyPackages(new ChocolateyRunner(), fixture);
        var source = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "feed");
        var feed = FeedFiles.Read(source, false, CancellationToken.None);
        var change = new AppChange
        {
            Action = PackageAction.Update,
            Before = fixture.Read().Single(),
            Target = feed.Packages.Single(p => p.Id == Id && p.Version == "2.0.0")
        };
        Check.Equal("1.0.0", change.Before.Version, "Initial fixture payload");
        ApplicationCatalog.ValidateTarget(fixture.settings, change, feed);
        await packages.ValidateAsync(change, source, CancellationToken.None);
        var result = await packages.ApplyAsync(change, source, step => Console.WriteLine(step.Message));
        Check.True(result.Success && !result.RequiredReview && !result.Restart, result.Message);
        var installed = await packages.ListAsync("", true, Id, CancellationToken.None);
        Check.Equal("2.0.0", installed.Single().Version, "Chocolatey installed version after upgrade");
        Check.Equal("2.0.0", fixture.Read().Single().Version, "Installed payload after upgrade");
        Console.WriteLine("PASS Offline fixture upgraded from 1.0.0 to 2.0.0.");
    }
}
