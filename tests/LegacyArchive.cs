using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using ServerPatch.Core;
using ServerPatch.Windows;

namespace ServerPatch.Tests;

internal static partial class OnlineFixture
{
    // Separate transport test. Never use these archives in an online discovery test.
    public static void LegacyArchive(string[] args)
    {
        const string variant = "spm.7zip.x86.exe";
        var directory = Path.GetFullPath(args[1]);
        var token = CancellationToken.None;
        if (args[0] == "--export-archive-2008")
        {
            AppSession.ConfigureTransport();
            var root = new FileStore(Path.Combine(directory, "Preparation"));
            var inventory = new WindowsInventory();
            using var online = new OnlineUpdates(inventory, root.Root, new HttpClientHandler
                { AllowAutoRedirect = false, UseCookies = false, UseDefaultCredentials = false }, 6003, false);
            void Prepare(string name, IApplicationArchive archive)
            {
                var library = new SoftwareLibrary(root, inventory, online, archive, new JobJournal(root, null, null));
                foreach (var message in library.DownloadArchiveAsync(new[] { variant }, null, token).GetAwaiter().GetResult())
                    Console.WriteLine(message);
                string digest = library.ExportArchiveAsync(Path.Combine(directory, name), null, token).GetAwaiter().GetResult();
                Console.WriteLine($"{name} {digest}");
            }
            Check.Equal(0, online.Archive.VersionsByVariant().Count, "Use an empty output directory.");
            Prepare("prior.zip", online.CreateArchive(root.Root, SelectFirstInstall));
            string previous = online.Archive.VersionsByVariant()[variant];
            Prepare("current.zip", online.Archive);
            Check.True(Versions.Compare(online.Archive.VersionsByVariant()[variant], previous) > 0,
                "Two different releases must have been downloaded.");
            return;
        }

        AssertDisposable(true, true, variant);
        var store = new FileStore(StoreDirectory.OpenMachine());
        var local = new WindowsInventory();
        var denied = new DenyHttp();
        using var packages = new OnlineUpdates(local, store.Root, denied, Environment.OSVersion.Version.Build, false);
        using var session = new AppSession(store, local, packages);
        Check.True(!store.History().Any() && !packages.Archive.VersionsByVariant().Any(), "Use a clean test VM.");
        ApplicationCatalog.RequireAbsent(Products.Catalog().Single(a => a.PackageId == variant), local.Read());
        DesktopRun.Run(async () =>
        {
            var service = session.Service;
            Check.Equal(1, await service.ImportArchiveAsync(Path.Combine(directory, "prior.zip"), args[2], null, token),
                "Import previous release");
            var previous = await DesktopRun.ExerciseAsync(service, variant, () => session.Maintenance.Completion,
                null, DesktopRun.Scenario.ArchiveInstall);
            var baseline = local.Read().Single(a => a.PackageId == variant && !a.PerUser);
            Check.True(Versions.Same(previous, baseline.Version), "Verify first installation");
            Check.Equal(1, await service.ImportArchiveAsync(Path.Combine(directory, "current.zip"), args[3], null, token),
                "Import current release");
            var current = await DesktopRun.ExerciseAsync(service, variant, () => session.Maintenance.Completion,
                baseline, DesktopRun.Scenario.ArchiveUpgrade);
            Check.Equal(0, denied.Attempts, "Archive must never request package HTTP");
            Check.True(Versions.Compare(current, previous) > 0 && local.Read().Single(a => a.PackageId == variant &&
                !a.PerUser).Architecture == "x86", "Verify the upgrade and installed architecture");
            Console.WriteLine($"PASS Archive {variant} {previous} -> {current}, zero package HTTP requests");
            return current;
        });
    }
}
