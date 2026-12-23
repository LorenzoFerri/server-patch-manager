using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ServerPatch.Core;

namespace ServerPatch.Windows;

/// <summary>Import the reviewed package archive embedded by the technician in the installer.</summary>
public static class Deployment
{
    // Exit codes shared with the bootstrapper. Only 10 authorizes a new machine install.
    public static int CheckPackages()
    {
        var issue = PackageEnvironment.Inspect(Environment.OSVersion.Version.Build, out var canInstall);
        if (canInstall) return 10;
        if (issue.Length > 0) return 11;
        new ChocolateyRunner().VerifyInstallation();
        return 0;
    }

    public static async Task ProvisionAsync(IStore store, IFeed feed, string directory, string digest)
    {
        using var admission = store.Acquire();
        Safety.Require(!store.History().Any(job => Safety.Active(job.Phase)),
            "Finish the active maintenance session before provisioning packages.");

        var bundle = new DirectoryInfo(directory);
        StoreDirectory.CheckParents(bundle);
        string source = null;
        string profile = null;
        foreach (var entry in bundle.EnumerateFileSystemInfos())
        {
            FeedPackage.RejectLink(entry.FullName);
            if (source == null && entry is DirectoryInfo && entry.Name.Equals("Feed", StringComparison.OrdinalIgnoreCase))
                source = entry.FullName;
            else if (profile == null && entry is FileInfo && entry.Name.Equals("profile.json", StringComparison.OrdinalIgnoreCase))
                profile = entry.FullName;
            else throw new InvalidDataException("Unexpected item in the deployment bundle: " + entry.Name);
        }
        if (source == null) throw new InvalidDataException("The installer must include a Feed directory.");

        // A technician bundle always includes the exported manifest. The normal import also
        // recomputes it from the packages before committing the protected generation.
        string manifest = Path.Combine(source, FeedPackage.IndexName);
        FeedPackage.RejectLink(manifest);
        using var input = File.OpenRead(manifest);
        if (input.Length > 1024 * 1024 ||
            !string.Equals(FeedPackage.Digest(input), digest, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The package manifest does not match the installer digest.");

        // The installer authenticates the optional profile separately. Repairs and upgrades
        // preserve any preferences and version approvals already saved on this machine.
        bool initialize = profile != null && !File.Exists(Path.Combine(store.Root, "Settings.json"));
        var settings = initialize ? store.ImportSettings(profile) : store.ReadSettings();
        var request = new FeedRequest
        {
            Action = FeedAction.Import, Path = source, Hash = digest, Confirmed = true
        };
        await feed.ExecuteAsync(request, settings, new List<AppInfo>(), null, CancellationToken.None)
            .ConfigureAwait(false);
        if (initialize) store.SaveSettings(settings);
    }
}
