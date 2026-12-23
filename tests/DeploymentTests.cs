using System;
using System.IO;
using System.IO.Compression;
using System.Security.Principal;
using ServerPatch.Core;
using ServerPatch.Windows;

namespace ServerPatch.Tests;

internal static class DeploymentTests
{
    sealed class Offline : IChocolateyRunner
    {
        public CliResult Run(params string[] args) =>
            throw new Exception("Provisioning must never install or download packages.");
    }

    public static void Run()
    {
        if (Environment.OSVersion.Platform == PlatformID.Win32NT)
        {
            using var user = WindowsIdentity.GetCurrent();
            if (!new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator))
            {
                Console.WriteLine("Installer provisioning checks require elevation on Windows.");
                return;
            }
        }

        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
        try { Verify(root.FullName); }
        finally { root.Delete(true); }
    }

    static void Verify(string root)
    {
        var store = new FileStore(Path.Combine(root, "Machine"));
        var feed = new FeedArchive(store, new Offline());
        var bundle = Directory.CreateDirectory(Path.Combine(root, "Bundle")).FullName;
        var profile = Path.Combine(bundle, "profile.json");
        var preferences = Path.Combine(store.Root, "Settings.json");
        var source = Directory.CreateDirectory(Path.Combine(bundle, "Feed")).FullName;
        using (var package = ZipFile.Open(Path.Combine(source, "example.1.0.nupkg"), ZipArchiveMode.Create))
        using (var writer = new StreamWriter(package.CreateEntry("example.nuspec").Open()))
            writer.Write("<package><metadata><id>example</id><version>1.0</version></metadata></package>");
        var snapshot = FeedFiles.Read(source, false, default);
        var index = Path.Combine(source, FeedPackage.IndexName);
        void Provision(string digest) => Deployment.ProvisionAsync(store, feed, bundle, digest).GetAwaiter().GetResult();

        Check.Throws<FileNotFoundException>(() => Provision(snapshot.Hash), "Require the embedded manifest");
        File.WriteAllBytes(index, FeedPackage.Manifest(snapshot.Packages));
        using (store.Acquire())
            Check.Throws<IOException>(() => Provision(snapshot.Hash), "Use the coordinator lock for installer imports");
        var job = new Job { Id = Guid.NewGuid().ToString("N"), Phase = Phase.Scheduled };
        store.Save(job);
        Check.Throws<InvalidOperationException>(() => Provision(snapshot.Hash), "Preserve scheduled jobs during repair");
        job.Phase = Phase.Completed;
        store.Save(job);

        File.WriteAllText(profile, "");
        Check.Throws<InvalidDataException>(() => Provision(snapshot.Hash), "Validate the profile before importing");
        File.Delete(profile);
        store.ExportSettings(new Settings { StartHour = 17 }, profile);
        Check.Throws<InvalidDataException>(() => Provision(new string('0', 64)), "Require the installer digest");
        File.AppendAllText(index, "changed");
        using (var changed = File.OpenRead(index))
            Check.Throws<InvalidDataException>(() => Provision(FeedPackage.Digest(changed)),
                "Verify even a pinned manifest against actual package bytes");
        Check.True(!File.Exists(preferences) && feed.Current("").Packages.Count == 0,
            "Failed provisioning leaves settings and feed untouched");

        File.WriteAllBytes(index, FeedPackage.Manifest(snapshot.Packages));
        Provision(snapshot.Hash.ToLowerInvariant());
        Check.Equal(snapshot.Hash, feed.Current("").Hash, "Provision the approved archive offline");
        Check.Equal(17, store.ReadSettings().StartHour, "Initialize portable preferences");
        store.SaveSettings(new Settings { StartHour = 13 });
        Provision(snapshot.Hash);
        Check.Equal(13, store.ReadSettings().StartHour, "Repairs preserve machine preferences");

        File.Delete(profile);
        var plain = new FileStore(Path.Combine(root, "Unconfigured"));
        var archive = new FeedArchive(plain, new Offline());
        Deployment.ProvisionAsync(plain, archive, bundle, snapshot.Hash).GetAwaiter().GetResult();
        Check.Equal(snapshot.Hash, archive.Current("").Hash, "Profile is optional");
        Check.True(!File.Exists(Path.Combine(plain.Root, "Settings.json")), "Leave unsaved defaults alone");
    }
}
