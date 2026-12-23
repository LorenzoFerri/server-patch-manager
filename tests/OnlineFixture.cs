using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using ServerPatch.Core;
using ServerPatch.Windows;

namespace ServerPatch.Tests;

// No installers, versions, URLs, digests or switches are supplied by this test.
// Only a disposable lab may prefer the previous stable release for an empty machine.
internal static partial class OnlineFixture
{
    private static string SelectFirstInstall(AppInfo app, IReadOnlyList<string> versions)
    {
        Check.True(app.Version == "", "Only first installations may request a previous release.");
        var prior = versions.FirstOrDefault(v => Versions.Compare(v, versions[0]) < 0)
            ?? throw new NotSupportedException("Two different stable releases are required.");
        Console.WriteLine($"WinGet {app.PackageId} · {prior} -> {versions[0]}");
        return prior;
    }

    private static void AssertDisposable(bool desktop, bool legacyVm, string variant)
    {
        Check.True(Environment.OSVersion.Platform == PlatformID.Win32NT &&
            Environment.Is64BitOperatingSystem == Environment.Is64BitProcess, "Native Windows lab required.");
        using var user = WindowsIdentity.GetCurrent();
        var build = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion",
            "CurrentBuildNumber", "") as string;
        Check.True(new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator),
            "Expected an elevated disposable server.");
        if (legacyVm)
        {
            // Explicit opt-in on the dedicated, disposable x86 guest. No preinstalled upgrades.
            var manufacturer = Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\BIOS",
                "SystemManufacturer", "") as string;
            Check.True(desktop && build is "6002" or "6003" && !Environment.Is64BitOperatingSystem &&
                manufacturer == "QEMU" && Environment.MachineName.Equals("SPMLAB08", StringComparison.OrdinalIgnoreCase) &&
                Environment.GetEnvironmentVariable("SPM_DISPOSABLE_DESKTOP") == "qemu-2008-x86" &&
                variant is "spm.7zip.x86.exe" or "spm.winmerge.x86.exe",
                "Only the isolated Server 2008 SP2 x86 lab may run this scenario.");
        }
        else if (desktop)
        {
            Check.True((build is "20348" or "26100") &&
                Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true" &&
                Environment.GetEnvironmentVariable("SPM_DISPOSABLE_DESKTOP") == "github-hosted" &&
                Environment.GetEnvironmentVariable("RUNNER_OS") == "Windows",
                "Desktop installation requires a disposable GitHub-hosted runner.");
        }
        else
        {
            Check.True((build is "14393" or "17763" or "20348" or "26100") &&
                build == Environment.GetEnvironmentVariable("SPM_EXPECTED_BUILD") &&
                Environment.GetEnvironmentVariable("SPM_DISPOSABLE_ONLINE") == "1" &&
                user.User?.Value == "S-1-5-93-2-1", "Only ContainerAdministrator in a disposable Windows image.");
        }
        Console.WriteLine($"Windows Server build {build}. Test mode {(desktop ? "WinForms" : "clean container")}.");
    }

    public static void Candidates(string path)
    {
        var inventory = new WindowsInventory();
        using var online = new OnlineUpdates(inventory, "");
        var installed = inventory.Read();
        var catalog = Products.Catalog();
        var variants = File.ReadAllLines(path).Select(id => catalog.Single(a => a.PackageId == id)).ToList();
        Check.True(variants.Select(v => v.ProductId).Distinct().Count() == variants.Count &&
            catalog.All(a => variants.Any(v => v.ProductId == a.ProductId)), "Matrix must cover each profile once.");
        foreach (var app in variants)
        {
            string status = !online.Supports(app) ? "Unsupported" :
                installed.Any(item => Products.Conflicts(app, item)) ? "Already installed or conflicting" : "Ready";
            Console.WriteLine($"{app.PackageId}|{status}");
        }
    }

    public static void Run(string variant, string mode)
    {
        bool upgradeExisting = mode == "--desktop-upgrade-existing";
        bool legacyVm = mode == "--desktop-lab-2008";
        bool archive = mode == "--desktop-archive";
        bool desktop = upgradeExisting || legacyVm || archive || mode == "--desktop-install";
        bool currentOnly = mode == "--online-current";
        AssertDisposable(desktop, legacyVm, variant);
        if (upgradeExisting)
            Check.Equal("spm.googlechrome.x64.msi", variant, "Only the lab image's Chrome installation may be upgraded");
        if (archive)
            Check.Equal("spm.winmerge.x64.exe", variant, "Only WinMerge x64 may run the archive lab.");
        AppSession.ConfigureTransport();
        var item = Products.Catalog().Single(app => app.PackageId == variant);
        var store = new FileStore(StoreDirectory.OpenMachine());
        Check.True(!store.History().Any(), "The machine already has maintenance history.");
        var inventory = new WindowsInventory();
        using var online = currentOnly || upgradeExisting ? new OnlineUpdates(inventory, store.Root) :
            new OnlineUpdates(inventory, store.Root, SelectFirstInstall);
        using var session = new AppSession(store, inventory, online);
        var service = session.Service;
        try
        {
            RunCase();
        }
        catch
        {
            // Report only the relevant registrations from these disposable machines.
            foreach (var app in inventory.Read().Where(a => Products.Conflicts(item, a) ||
                item.ProductId.StartsWith("reader-") && a.Name.StartsWith("Adobe Acrobat") ||
                item.ProductId == "winrar" && (a.Name.StartsWith("WinRAR", StringComparison.OrdinalIgnoreCase) ||
                    a.Key.EndsWith(":WinRAR archiver", StringComparison.OrdinalIgnoreCase))))
                Console.WriteLine($"Inventory {app.Name} · {app.Publisher} · {app.Version} · {app.Architecture} · {app.Installer} · {app.PackageId} · {app.Note}");
            if (item.ProductId == "winrar")
            {
                using var rar = Registry.LocalMachine.OpenSubKey(
                    @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\WinRAR archiver");
                Console.WriteLine($"WinRAR HKLM entry {rar != null}, icon {rar?.GetValue("DisplayIcon")}, folder {rar?.GetValue("InstallLocation")}");
            }
            throw;
        }

        void RunCase()
        {
            var installed = inventory.Read();
            AppInfo baseline = null;
            if (upgradeExisting)
            {
                var matches = installed.Where(a => Products.Conflicts(item, a)).ToArray();
                Check.True(matches.Length == 1 && matches[0].PackageId == variant && !matches[0].PerUser &&
                    Versions.Valid(matches[0].Version), "Expected one recognized machine-wide Chrome installation.");
                baseline = matches[0];
                Console.WriteLine($"Preinstalled {baseline.Name} · {baseline.Version} · {baseline.Architecture}");
            }
            else ApplicationCatalog.RequireAbsent(item, installed);

            string approved = null;
            if (desktop)
            {
                if (!upgradeExisting)
                    Check.True(service.InstallableAsync().GetAwaiter().GetResult().Any(a => a.PackageId == variant),
                        "This variant is unavailable for fresh installation.");
                approved = DesktopRun.Run(() => archive ? ArchiveAsync(session, inventory, variant) :
                    DesktopRun.ExerciseAsync(service, variant, () => session.Maintenance.Completion, baseline));
            }
            else
            {
                // Server Core has no desktop and cannot authorize desktop maintenance.
                // Exercise the real discovery and install components independently.
                CheckContainerAsync(service, inventory, online, variant, currentOnly).GetAwaiter().GetResult();
            }
            var verified = inventory.Read().Single(a => a.PackageId == variant && !a.PerUser);
            if (desktop) Check.True(Versions.Same(approved, verified.Version), "The approved update is missing from inventory.");
            string result = upgradeExisting ? $"upgraded preinstalled {baseline.Version} to" :
                currentOnly ? "installed current version" : "installed and upgraded to";
            Console.WriteLine($"PASS {(archive ? "Archive" : "Online")} {variant} · {result} {verified.Version}");
        }
    }

    private sealed class DenyHttp : HttpMessageHandler
    {
        internal int Attempts;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Interlocked.Increment(ref Attempts);
            throw new InvalidOperationException("Unexpected catalog or publisher request during the archive test.");
        }
    }

    private static async Task<string> ArchiveAsync(AppSession source, WindowsInventory inventory, string variant)
    {
        IConsoleService service = source.Service;
        var previous = await DesktopRun.ExerciseAsync(service, variant, () => source.Maintenance.Completion,
            null, DesktopRun.Scenario.PrepareArchive);
        var baseline = inventory.Read().Single(a => !a.PerUser && a.PackageId == variant);
        Check.True(Versions.Same(previous, baseline.Version), "Archive preparation must not change the installed version.");

        var lab = StoreDirectory.Create(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "SPMLab-" + Guid.NewGuid().ToString("N")));
        var free = new DriveInfo(Path.GetPathRoot(lab)).AvailableFreeSpace;
        int reserve = (await service.SettingsAsync()).ReserveGb;
        Console.WriteLine($"Archive drive available GiB {free >> 30}, reserve GiB {reserve}.");
        Check.True(free > ((long)reserve << 30), "Insufficient space for the archive lab.");
        var token = CancellationToken.None;
        var downloaded = (await service.ArchiveAsync()).Single(r => r.Version != "");
        Check.True(downloaded.App.PackageId == variant && Versions.Compare(downloaded.Version, previous) > 0,
            "Expected only the selected variant and a newer package.");
        var zip = Path.Combine(lab, "Applications.zip");
        var digest = await service.ExportArchiveAsync(zip, null, token);
        using (var sha = SHA256.Create())
        using (var stream = File.OpenRead(zip))
            Check.True(string.Equals(digest, BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", ""),
                StringComparison.OrdinalIgnoreCase), "Exported ZIP digest does not match its contents.");
        Console.WriteLine($"Archive export  {variant} {downloaded.Version} · ZIP SHA-256 {digest}");

        // Start with separate protected storage and refuse even attempted package HTTP requests.
        var destination = new FileStore(Path.Combine(lab, "Target"));
        var offline = new DenyHttp();
        using var packages = new OnlineUpdates(inventory, destination.Root, offline, Environment.OSVersion.Version.Build,
            Environment.Is64BitOperatingSystem);
        using var target = new AppSession(destination, inventory, packages);
        Check.True(!(await target.Service.ArchiveAsync()).Any(r => r.Version != "") && !destination.History().Any(),
            "The receiving store must be empty before import.");
        Check.Equal(1, await target.Service.ImportArchiveAsync(zip, digest, null, token), "Expected one imported package");
        File.Delete(zip);
        var imported = (await target.Service.ArchiveAsync()).Single(r => r.Version != "");
        Check.True(imported.App.PackageId == variant && imported.Version == downloaded.Version &&
            Versions.Same(imported.Installed, previous), "Import changed the selection or the installed version.");
        var approved = await DesktopRun.ExerciseAsync(target.Service, variant, () => target.Maintenance.Completion,
            baseline, DesktopRun.Scenario.ArchiveUpgrade);
        Check.Equal(imported.Version, approved, "The UI applied a different version from the imported package");
        Check.Equal(0, offline.Attempts, "Archive import, search and upgrade must not contact package servers");
        Console.WriteLine("Archive import, UI search and verified upgrade completed with zero package HTTP requests.");
        return approved;
    }

    private static async Task CheckContainerAsync(IConsoleService service, IInventory inventory, IOnlineUpdates online, string variant, bool currentOnly)
    {
        var first = await service.FindInstallAsync(variant, CancellationToken.None);
        Check.True(first.IsInstall && first.Target.Id == variant, "Expected the selected new installation.");
        if (currentOnly) Console.WriteLine($"WinGet {variant} · current version {first.Target.Version}");
        await Apply(first);
        var rows = await service.AppsAsync(null, CancellationToken.None);
        var row = rows.Single(r => r.App.PackageId == variant);
        if (currentOnly)
        {
            Check.True(!row.LookupFailed && row.Offer == null && Versions.Same(row.App.Version, first.Target.Version) &&
                Versions.Same(row.Available, first.Target.Version), "The installed version was not confirmed by a new lookup. " + row.Status);
            return;
        }
        var upgrade = row.Offer;
        Check.True(upgrade != null && !upgrade.IsInstall && upgrade.Target.Id == variant &&
            Versions.Same(row.App.Version, first.Target.Version) &&
            Versions.Compare(upgrade.Target.Version, first.Target.Version) > 0 &&
            upgrade.Target.Hash != first.Target.Hash, "Expected a newer WinGet offer. " + row.Status);
        await Apply(upgrade);

        async Task Apply(AppChange change)
        {
            int starts = 0;
            var outcome = await online.ApplyAsync(change, update => Console.WriteLine(update.Message),
                () => Check.Equal(1, ++starts, "Unexpected extra installer"));
            Check.Equal(1, starts, "Installer not started");
            Check.True(outcome.Success && !outcome.RequiredReview && !outcome.Restart, outcome.Message);
            var registered = inventory.Read().Single(a => !a.PerUser && a.PackageId == variant);
            Check.True(Versions.Same(change.Target.Version, registered.Version), "Unexpected installed version.");
            if (registered.ProductId == "7zip")
            {
                var root = registered.Architecture == "x86" ? Environment.SpecialFolder.ProgramFilesX86 : Environment.SpecialFolder.ProgramFiles;
                var file = Path.Combine(Environment.GetFolderPath(root), "7-Zip", "7z.exe");
                using var image = File.OpenRead(file);
                Check.Equal(registered.Architecture, InventoryImage.Architecture(image), "7z.exe architecture");
                Check.True(Versions.Same(registered.Version, FileVersionInfo.GetVersionInfo(file).FileVersion),
                    "7z.exe file version disagrees with inventory.");
            }
            Console.WriteLine($"Verified {registered.Name} · {registered.Version} · {registered.Architecture}");
        }
    }
}
