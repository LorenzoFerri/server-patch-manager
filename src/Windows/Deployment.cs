using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ServerPatch.Core;

namespace ServerPatch.Windows;

/// <summary>Import an optional local package archive and profile.</summary>
public static class Deployment
{
    public static async Task ProvisionAsync(IStore store, IFeed feed, string directory, string digest)
    {
        using var admission = store.Acquire();
        Safety.Require(!store.History().Any(job => Safety.Active(job.Phase)),
            "Termina la sessione di manutenzione in corso prima di importare i pacchetti.");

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
            else throw new InvalidDataException("Elemento imprevisto nel pacchetto di distribuzione · " + entry.Name);
        }
        if (source == null) throw new InvalidDataException("Il programma di installazione deve includere una cartella Feed.");

        // A technician bundle always includes the exported manifest. The normal import also
        // recomputes it from the packages before committing the protected generation.
        string manifest = Path.Combine(source, FeedPackage.IndexName);
        FeedPackage.RejectLink(manifest);
        using var input = File.OpenRead(manifest);
        if (input.Length > 1024 * 1024 ||
            !string.Equals(FeedPackage.Digest(input), digest, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("L’impronta dell’indice dei pacchetti non corrisponde a quella del programma di installazione.");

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
