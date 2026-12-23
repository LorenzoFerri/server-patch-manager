using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Principal;
using System.Threading;
using ServerPatch.Core;
using ServerPatch.Windows;

namespace ServerPatch.Tests;

internal static class FeedTests
{
    sealed class Downloader : IChocolateyRunner
    {
        public int Calls;
        public int Code;
        public CliResult Run(params string[] args)
        {
            Calls++;
            Check.Equal("download", args[0], "Use Chocolatey for package preparation");
            Check.True(args.Contains("--internalize") && args.Contains("--source=https://example.invalid/feed"),
                "Internalize from the approved source");
            Check.True(args.Contains("--version=2.0"), "Select an explicit version");
            Check.True(args.Any(a => a.StartsWith("--cache-location=", StringComparison.Ordinal)),
                "Place Chocolatey download cache on the feed volume");
            if (Code == 0)
            {
                var folder = args.Single(a => a.StartsWith("--output-directory=", StringComparison.Ordinal)).Split('=')[1];
                Package(folder, args[1], "2.0", "dep");
                Package(folder, "dep", "1.0");
            }
            return new CliResult(Code);
        }
    }

    static string Package(string path, string id, string version, string dependency = "")
    {
        string file = Path.Combine(path, $"{id}.{version}.nupkg");
        using var archive = ZipFile.Open(file, ZipArchiveMode.Create);
        using var writer = new StreamWriter(archive.CreateEntry(id + ".nuspec").Open());
        writer.Write("<package xmlns='http://schemas.microsoft.com/packaging/2015/06/nuspec.xsd'>" +
            $"<metadata><id>{id}</id><version>{version}</version>");
        if (dependency.Length > 0)
            writer.Write($"<dependencies><dependency id='{dependency}' version='[1.0]'/></dependencies>");
        writer.Write("</metadata></package>");
        return file;
    }

    public static void Run()
    {
        string work = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),
            "spm-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var source = Directory.CreateDirectory(Path.Combine(work, "Packages")).FullName;
            var original = Package(source, "tool", "1.0");
            var digest = FeedFiles.Read(source, false, default).Hash;
            Check.Equal(64, digest.Length, "Compute a SHA-256 transfer digest from reviewed packages");
            Check.Equal(64, FeedPackage.Read(original).Hash.Length, "Read package SHA-256");
            var renamed = Path.Combine(source, "other.1.0.nupkg");
            File.Move(original, renamed);
            Check.Throws<InvalidDataException>(() => FeedPackage.Read(renamed), "Reject filename/manifest disagreement");
            File.Move(renamed, original);
            var duplicate = Package(source, "tool", "1.0.0");
            Check.Throws<InvalidDataException>(() => FeedFiles.Read(source, false, default), "Reject ambiguous versions");
            File.Delete(duplicate);
            var bad = Package(source, "broken", "2.0", "all");
            Check.Throws<InvalidDataException>(() => FeedFiles.Read(source, false, default),
                "Reject invalid dependencies before publication");
            File.Delete(bad);

            var ordered = new[] { "1.0", "2.0", "3.0", "4.0", "5.0" }
                .Select(version => new PackageInfo { Id = "tool", Version = version }).ToList();
            var settings = new Settings { OnlineSource = "https://example.invalid/feed" };
            settings.Policies.Add("tool", new Policy { Good = "1.0.0.0" });
            var installed = new List<AppInfo> { new() { PackageId = "TOOL", Version = "2.0.0" } };
            var retained = FeedArchive.Keep(ordered, settings, installed, new HashSet<string>()).ToList();
            Check.True(retained.Count == 4 && retained.All(p => p.Version != "3.0"),
                "Preserve two latest releases, installed and last good using normalized versions");
            Check.Equal(5, FeedArchive.Keep(ordered, settings, installed, new HashSet<string> { "tool" }).Count(),
                "Preserve dependency versions");
            Check.Throws<InvalidOperationException>(() => FeedFiles.Describe(
                new[] { new PackageInfo { Id = "large", Version = "1.0", Size = FeedPackage.MaxBytes + 1 } }),
                "Enforce the feed capacity before copying");

            if (Environment.OSVersion.Platform == PlatformID.Win32NT)
            {
                using var identity = WindowsIdentity.GetCurrent();
                if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
                {
                    Console.WriteLine("Protected feed integration checks require elevation on Windows.");
                    return;
                }
            }
            RoundTrip(work, settings, installed, source, digest);
        }
        finally { Directory.Delete(work, true); }
    }

    static void RoundTrip(string work, Settings settings, List<AppInfo> installed, string source, string digest)
    {
        var store = new FileStore(Path.Combine(work, "Machine"));
        var runner = new Downloader();
        var feed = new FeedArchive(store, runner);
        FeedSnapshot Run(FeedRequest request, Action<ProgressEvent> progress = null, CancellationToken token = default) =>
            feed.ExecuteAsync(request, settings, installed, progress, token).GetAwaiter().GetResult();

        Check.Equal("", feed.Current("").Hash, "The new feed starts empty");
        var import = new FeedRequest { Action = FeedAction.Import, Path = source, Hash = new string('A', 64) };
        Check.Throws<InvalidOperationException>(() => Run(import), "Require explicit import approval");
        import.Confirmed = true;
        Check.Throws<InvalidDataException>(() => Run(import), "Require separately approved digest");
        import.Hash = digest;
        var active = Run(import);
        Check.Equal(digest, active.Hash, "Imported feed equals the source");
        Check.Equal(digest, Run(import).Hash, "Importing the same content again is idempotent");
        Check.Equal(0, runner.Calls, "Open source import never calls a licensed command");
        Check.Throws<InvalidOperationException>(() => Run(new FeedRequest { Action = FeedAction.Export, Path = active.Path }),
            "Cannot export into the active package folder");
        Check.Throws<ArgumentException>(() => Run(new FeedRequest { Action = FeedAction.ChangeVolume, Path = "relative", Confirmed = true }),
            "Changing volume requires a drive root");

        var export = Run(new FeedRequest { Action = FeedAction.Export, Path = work });
        Check.Equal(2, Directory.GetFileSystemEntries(export.Path).Length, "Export contains only packages and manifest");
        Check.Equal(digest, Run(new FeedRequest { Action = FeedAction.InspectFolder, Path = export.Path }).Hash,
            "Inspect a transferred archive");
        File.AppendAllText(Path.Combine(export.Path, FeedPackage.IndexName), "changed");
        Check.Throws<InvalidDataException>(() => Run(new FeedRequest { Action = FeedAction.InspectFolder, Path = export.Path }),
            "A modified transfer index is rejected");
        Check.Equal(digest, feed.Current("").Hash, "The exported folder is independent");

        var download = new FeedRequest
        {
            Action = FeedAction.Collect, Confirmed = true,
            Packages = { new PackageInfo { Id = "7zip.install", Version = "2.0" } }
        };
        download.Packages[0].Source = "https://example.invalid/other";
        Check.Throws<InvalidOperationException>(() => Run(download), "Do not switch sources after selection");
        download.Packages[0].Source = settings.OnlineSource;
        runner.Code = 1;
        Check.Throws<InvalidOperationException>(() => Run(download), "Do not publish failed downloads");
        runner.Code = 0;
        using var cancel = new CancellationTokenSource();
        Check.Throws<OperationCanceledException>(() => Run(download, p =>
        {
            if (p.Stage == "Copia") cancel.Cancel();
        }, cancel.Token), "Cancellation before publication leaves the live feed unchanged");
        Check.Equal(digest, feed.Current("").Hash, "Keep the previous feed after cancellation");
        var collected = Run(download);
        Check.Equal(3, collected.Packages.Count, "Publish a complete collection with its dependencies");
        Check.True(!Directory.Exists(active.Path), "Reclaim the previous generation after a successful commit");
        Check.Equal(collected.Hash, feed.Current("").Hash, "Reopen and verify the collection");
        foreach (var version in new[] { "2.0", "3.0", "4.0", "5.0" })
            Package(source, "tool", version);
        import.Hash = Run(new FeedRequest { Action = FeedAction.InspectFolder, Path = source }).Hash;
        Check.Equal(7, Run(import).Packages.Count, "Import merges old releases with new packages");
        var pruned = Run(new FeedRequest { Action = FeedAction.Prune, Confirmed = true });
        Check.True(pruned.Packages.Count == 6 && pruned.Packages.All(p => p.Version != "3.0"),
            "Pruning only removes unneeded releases");
        Check.Equal(pruned.Hash, feed.Current("").Hash, "Publish the pruned archive");
        File.AppendAllText(Path.Combine(pruned.Path, pruned.Packages.First().FileName), "changed");
        Check.Throws<InvalidDataException>(() => feed.Current(""), "Detect package content changes");
    }
}
