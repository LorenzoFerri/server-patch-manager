using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using ServerPatch.Core;
using ServerPatch.Windows;

namespace ServerPatch.Tests;

internal static class ArchiveTests
{
    private const string Variant = "spm.7zip.x64.exe";
    private const string Publisher = "https://www.7-zip.org/a/7z2606-x64.exe";
    private const string Version = "26.06";

    private static string Hash(byte[] bytes)
    {
        using var sha = SHA256.Create();
        return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "");
    }

    // Supply PE data to the verifier. This suite never starts a process.
    private sealed class Machine : HttpMessageHandler, IInventory
    {
        public readonly byte[] Image = File.ReadAllBytes(typeof(ArchiveTests).Assembly.Location);
        public readonly List<string> Requests = new();
        public AppInfo Installed;
        public bool Offline;
        public string Release = Version;
        public string ManifestHash;
        public List<AppInfo> Read() => Installed == null ? new() : new() { Installed };

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var url = request.RequestUri.AbsoluteUri;
            Requests.Add(url);
            if (Offline) throw new Exception("Unexpected network request during archive use " + url);
            var source = Publisher.Replace("2606", Release.Replace(".", ""));
            HttpContent content = url switch
            {
                "https://api.github.com/repos/microsoft/winget-pkgs/contents/manifests/7/7zip/7zip?ref=master" =>
                    new StringContent("[{\"type\":\"dir\",\"name\":\"" + Release + "\"}]"),
                _ when url == "https://raw.githubusercontent.com/microsoft/winget-pkgs/master/manifests/7/7zip/7zip/" +
                    Release + "/7zip.7zip.installer.yaml" =>
                    new StringContent($"PackageIdentifier: 7zip.7zip\nPackageVersion: '{Release}'\n" +
                        "ManifestType: installer\nManifestVersion: 1.28.0\nInstallerType: exe\nScope: machine\n" +
                        $"Installers:\n- Architecture: x64\n  InstallerUrl: {source}\n  InstallerSha256: {ManifestHash ?? Hash(Image)}\n"),
                _ when url == source => new ByteArrayContent(Image),
                _ => throw new Exception("Unexpected archive download " + url)
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }

    private static SoftwareLibrary Library(FileStore store, Machine machine, OnlineUpdates online) =>
        new(store, machine, online, online.Archive, new JobJournal(store, null, null));

    public static async Task Run()
    {
        if (Environment.OSVersion.Platform == PlatformID.Win32NT)
        {
            using var identity = WindowsIdentity.GetCurrent();
            if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
            {
                Console.WriteLine("Archive integration checks require an elevated Windows runner.");
                return;
            }
        }
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "Archive " + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var path = Path.Combine(root, "Pacchetti.zip");
            var digest = await Export(new FileStore(Path.Combine(root, "Source")), path);
            var x86 = new Machine { Offline = true };
            var legacy = new FileStore(Path.Combine(root, "Server2008x86"));
            using var client = new OnlineUpdates(x86, legacy.Root, x86, 6002, false);
            Check.Throws<NotSupportedException>(() => Library(legacy, x86, client)
                .ImportArchiveAsync(path, digest, null, default).GetAwaiter().GetResult(),
                "A 32-bit server cannot import an archive containing only an x64 package");
            Check.Equal(0, client.Archive.VersionsByVariant().Count, "An incompatible archive leaves the index untouched");
            await Import(new FileStore(Path.Combine(root, "Destination")), path, digest);
        }
        finally { Directory.Delete(root, true); }
    }

    private static async Task<string> Export(FileStore store, string path)
    {
        var machine = new Machine();
        using var online = new OnlineUpdates(machine, store.Root, machine, 20348, true);
        var library = Library(store, machine, online);
        var variants = await library.ArchiveAsync();
        Check.True(variants.Single(row => row.App.PackageId == Variant).Version == "" &&
            variants.All(row => row.CanDownload && !row.App.LocalOnly && row.App.ProductId != "jre8"),
            "Only downloadable variants appear in a fresh archive");
        foreach (var ids in new[] { new[] { Variant, Variant }, new[] { "spm.jre8.x64.exe" }, new[] { "spm.pdfcreator.x64.msi" } })
            Check.Throws<InvalidOperationException>(() => library.DownloadArchiveAsync(ids, null, default).GetAwaiter().GetResult(),
                "Reject duplicate and manual-only requests before contacting WinGet");
        Check.Equal(0, machine.Requests.Count, "Listing an archive never contacts WinGet");

        var results = await library.DownloadArchiveAsync(new[] { Variant }, null, default);
        Check.True(results.Single().Contains(Version) && machine.Requests.LastOrDefault() == Publisher,
            "Download through WinGet and the publisher. " + string.Join(" ", results));
        var app = variants.Single(row => row.App.PackageId == Variant).App;
        void RefuseReplacement(string reason) => Check.Throws<InvalidDataException>(
            () => online.Archive.DownloadAsync(app, 10, default).GetAwaiter().GetResult(), reason);
        machine.ManifestHash = new string('F', 64);
        RefuseReplacement("Reject a different digest for the same archived release");
        machine.ManifestHash = null;
        machine.Release = "26.05";
        RefuseReplacement("Reject a catalog downgrade");
        Check.Equal(1, machine.Requests.Count(url => url.EndsWith(".exe", StringComparison.Ordinal)),
            "Reject unsafe replacements before requesting installer bytes");
        machine.Offline = true;
        Check.Equal(Version, (await library.ArchiveAsync()).Single(row => row.App.PackageId == Variant).Version,
            "Show the downloaded version without an installed copy");
        var digest = await library.ExportArchiveAsync(path, null, default);
        Check.Equal(Hash(File.ReadAllBytes(path)), digest.ToUpperInvariant(), "The operator receives the SHA-256 of the entire ZIP");
        using var zip = ZipFile.OpenRead(path);
        Check.True(zip.Entries.Count == 2 && zip.GetEntry("Indice.json") != null &&
            zip.GetEntry(Hash(machine.Image) + ".bin")?.Length == machine.Image.Length,
            "One index and one payload named by its hash");
        return digest;
    }

    private static async Task Import(FileStore store, string path, string digest)
    {
        var machine = new Machine { Offline = true };
        using var online = new OnlineUpdates(machine, store.Root, machine, 20348, true);
        var library = Library(store, machine, online);
        int Load(string file, string hash) => library.ImportArchiveAsync(file, hash, null, default).GetAwaiter().GetResult();

        void RejectCopy(string reason, Action<ZipArchive> alter)
        {
            var copy = path + "." + Guid.NewGuid().ToString("N") + ".zip";
            File.Copy(path, copy);
            using (var zip = ZipFile.Open(copy, ZipArchiveMode.Update)) alter(zip);
            // Give the changed ZIP its real digest so the inner validation must reject it.
            Check.Throws<InvalidDataException>(() => Load(copy, Hash(File.ReadAllBytes(copy))), reason);
        }
        Check.Throws<InvalidDataException>(() => Load(path, new string('0', 64)), "Require the approved ZIP digest");
        RejectCopy("Reject undeclared ZIP entries", zip => zip.CreateEntry("Unexpected.bin"));
        RejectCopy("Reject a duplicate payload name", zip => zip.CreateEntry(Hash(machine.Image) + ".bin"));
        RejectCopy("Reject modified payloads of the same length", zip =>
        {
            using var payload = zip.GetEntry(Hash(machine.Image) + ".bin").Open();
            payload.Position = machine.Image.Length - 1;
            payload.WriteByte((byte)(machine.Image.Last() ^ 1));
        });
        RejectCopy("Apply the destination's publisher rules to the included manifest", zip =>
        {
            var index = zip.GetEntry("Indice.json");
            string json;
            using (var reader = new StreamReader(index.Open())) json = reader.ReadToEnd();
            index.Delete();
            using var writer = new StreamWriter(zip.CreateEntry("Indice.json").Open());
            writer.Write(json.Replace("www.7-zip.org", "example.org"));
        });
        Check.Equal(0, (await library.InstallableAsync(true)).Count, "No failed import publishes an offer");
        Check.Equal(1, Load(path, digest), "Import one validated variant");
        File.Delete(path);
        Check.Equal(Variant, (await library.InstallableAsync(true)).Single().PackageId, "Offer only the imported variant");
        await library.SaveSettingsAsync(new Settings { Exclusions = { "7zip" } });
        Check.Throws<InvalidOperationException>(() => library.FindInstallAsync(Variant, default, true).GetAwaiter().GetResult(),
            "A first install from the archive must respect product exclusions");
        await library.SaveSettingsAsync(new Settings());
        var install = await library.FindInstallAsync(Variant, default, true);
        Check.True(install.IsInstall && install.Target.FromArchive && install.Target.Version == Version &&
            install.Target.Source == Publisher && install.Target.Hash == Hash(machine.Image), "Keep the approved origin and digest");
        await online.ValidateAsync(install, default);
        install.Target.Hash = new string('A', 64);
        Check.Throws<InvalidDataException>(() => online.ValidateAsync(install, default).GetAwaiter().GetResult(),
            "Reject a modified approval before staging");

        machine.Installed = Products.Catalog().Single(a => a.PackageId == Variant);
        machine.Installed.Key = "HKLM:x64:7zip";
        machine.Installed.Version = "26.05";
        var row = (await library.AppsAsync(null, default, true)).Single();
        Check.True(!row.LookupFailed && row.Offer?.IsInstall == false && row.Offer.Target.FromArchive &&
            row.Available == Version && row.Offer.Target.Hash == Hash(machine.Image), "Discover the offline upgrade");
        var job = new Job { Id = Guid.NewGuid().ToString("N"), Apps = { row.Offer }, Phase = Phase.Scheduled };
        store.Save(job);
        var approved = store.Load(job.Id).Apps.Single();
        Check.True(approved.Target.FromArchive, "The worker must retain the explicitly selected archive source");
        await online.ValidateAsync(approved, default);
        Check.Throws<InvalidOperationException>(() => library.DownloadArchiveAsync(new[] { Variant }, null, default)
            .GetAwaiter().GetResult(), "A scheduled job blocks archive downloads");
        Check.Throws<InvalidOperationException>(() => Load(path, digest), "Check active jobs before opening an import");
        job.Phase = Phase.Cancelled;
        store.Save(job);

        await library.SetPolicyAsync(machine.Installed, RuleAction.Suspend);
        Check.True((await library.AppsAsync(null, default, true)).Single().Offer == null, "Respect suspended variants");
        await library.SetPolicyAsync(machine.Installed, RuleAction.Resume);
        Check.True((await library.AppsAsync(null, default, true)).Single().Offer != null, "Resume archived offers");
        foreach (var version in new[] { Version, "27.00" })
        {
            machine.Installed.Version = version;
            row = (await library.AppsAsync(null, default, true)).Single();
            Check.True(!row.LookupFailed && row.Available == Version && row.Offer == null,
                "Do not reinstall or downgrade an existing application");
        }
        machine.Installed.Version = approved.Before.Version;
        var file = Path.Combine(store.Root, "Archive", approved.Target.Hash + ".bin");
        StoreDirectory.VerifyFile(file);
        using (var payload = File.OpenWrite(file))
        {
            payload.Position = machine.Image.Length - 1;
            payload.WriteByte((byte)(machine.Image.Last() ^ 1));
        }
        Check.Throws<InvalidDataException>(() => online.ApplyAsync(approved, null,
            () => throw new Exception("Tampered data reached installer admission")).GetAwaiter().GetResult(),
            "Recheck protected content after approval and before starting any installer");
        Check.Equal(0, machine.Requests.Count, "Import, search, validation and staging are entirely offline");
    }
}
