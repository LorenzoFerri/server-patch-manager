using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ServerPatch.Core;

namespace ServerPatch.Windows;

/// <summary>
/// Flat Chocolatey source, published as a verified generation under private machine storage.
/// The coordinator serializes writes with job creation. Reading never occupies its lease.
/// </summary>
public sealed class FeedArchive : IFeed
{
    const string Pointer = "Active.json";
    readonly IStore store;
    readonly IChocolateyRunner runner;

    public FeedArchive(IStore store, IChocolateyRunner runner)
    {
        this.store = store;
        this.runner = runner;
    }

    string OpenRoot(string cachePath)
    {
        string root = string.IsNullOrEmpty(cachePath) ? Path.Combine(store.Root, "Feed") : cachePath;
        if (!Path.IsPathRooted(root) || root.Contains(";"))
            throw new ArgumentException("Seleziona un solo percorso locale per l’archivio.");
        return StoreDirectory.Create(root);
    }

    public FeedSnapshot Current(string cachePath) =>
        Open(OpenRoot(cachePath), CancellationToken.None, null, null);

    static FeedSnapshot Open(string root, CancellationToken token, Action<ProgressEvent> report,
        ISet<string> dependencies)
    {
        string digest;
        try { digest = StoreJson.Read<string>(Path.Combine(root, Pointer), true, 512); }
        catch (FileNotFoundException)
        {
            return new FeedSnapshot { Message = "L’archivio locale è vuoto. Importa i pacchetti approvati per iniziare." };
        }
        if (!Regex.IsMatch(digest, @"\A[0-9A-F]{64}\z"))
            throw new InvalidDataException("Identificativo dell’archivio non valido.");
        var active = FeedFiles.Read(Path.Combine(root, digest), true, token, report, dependencies);
        if (active.Hash != digest)
            throw new InvalidDataException("Il contenuto dell’archivio protetto non corrisponde all’indice approvato.");
        return active;
    }

    public Task<FeedSnapshot> ExecuteAsync(FeedRequest request, Settings settings, List<AppInfo> inventory,
        Action<ProgressEvent> progress, CancellationToken token) =>
        Task.Run(() => Execute(request, settings, inventory, progress, token), token);

    FeedSnapshot Execute(FeedRequest request, Settings settings, List<AppInfo> inventory,
        Action<ProgressEvent> progress, CancellationToken token)
    {
        if (request.Action == FeedAction.InspectFolder)
            return FeedFiles.Read(request.Path, false, token, progress);

        if (!request.Confirmed && request.Action is FeedAction.Import or FeedAction.Collect
            or FeedAction.Prune or FeedAction.ChangeVolume)
            throw new InvalidOperationException("Prima di continuare, conferma la modifica all’archivio.");

        if (request.Action == FeedAction.ChangeVolume)
        {
            if (request.Path.Length > 0 && (request.Path.Length != 3 || request.Path[1] != ':' ||
                request.Path[2] != Path.DirectorySeparatorChar || !char.IsLetter(request.Path[0])))
                throw new ArgumentException(@"Seleziona la radice di un’unità locale, ad esempio D:\.");
            string cachePath = request.Path.Length == 0 ? "" :
                Path.Combine(request.Path, "ServerPatchFeed");
            var selected = Open(OpenRoot(cachePath), token, progress, null);
            settings.CachePath = cachePath;
            store.SaveSettings(settings);
            selected.Message = "Percorso dell’archivio modificato. I pacchetti restano sull’unità di origine.";
            return selected;
        }

        var root = OpenRoot(settings.CachePath);
        var dependencies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var current = Open(root, token, progress, dependencies);
        switch (request.Action)
        {
            case FeedAction.Verify:
                return current;
            case FeedAction.Export:
                return Export(current, settings.ReserveGb, request.Path, progress, token);
            case FeedAction.Import:
                var incoming = FeedFiles.Read(request.Path, false, token, progress);
                if (!string.Equals(incoming.Hash, request.Hash?.Trim(), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Inserisci l’impronta SHA-256 del file SHA256SUMS ricevuta tramite un canale affidabile.");
                return Publish(root, current, current.Packages.Concat(incoming.Packages), settings.ReserveGb, progress, token);
            case FeedAction.Collect:
                return Collect(root, current, request, settings, progress, token);
            case FeedAction.Prune:
                var retained = Keep(current.Packages, settings, inventory, dependencies);
                return Publish(root, current, retained, settings.ReserveGb, progress, token);
            default:
                throw new ArgumentOutOfRangeException(nameof(request.Action));
        }
    }

    static FeedSnapshot Export(FeedSnapshot current, int reserveGb, string path,
        Action<ProgressEvent> progress, CancellationToken token)
    {
        if (current.Packages.Count == 0)
            throw new InvalidOperationException("Nessun pacchetto da esportare.");
        var parent = new DirectoryInfo(path);
        StoreDirectory.CheckParents(parent);
        if (string.Equals(parent.FullName.TrimEnd(Path.DirectorySeparatorChar), current.Path, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Scegli una cartella di esportazione esterna all’archivio attivo.");
        var destination = Path.Combine(parent.FullName, "Feed-" + Guid.NewGuid().ToString("N"));
        var staging = destination + ".partial";
        Directory.CreateDirectory(staging);
        try
        {
            FeedFiles.Copy(current, staging, reserveGb, false, progress, token);
            Directory.Move(staging, destination);
        }
        finally
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, true);
        }

        current.Path = destination;
        foreach (var package in current.Packages) package.Source = destination;
        current.Message = "Sono stati esportati solo i pacchetti. Invia separatamente l’impronta SHA-256 del file SHA256SUMS.";
        return current;
    }

    FeedSnapshot Collect(string root, FeedSnapshot current, FeedRequest request, Settings settings,
        Action<ProgressEvent> progress, CancellationToken token)
    {
        var source = settings.OnlineSource;
        if (!Input.Source(source) || (!string.IsNullOrEmpty(request.Source) && request.Source != source))
            throw new InvalidOperationException("Seleziona l’origine HTTPS configurata per Chocolatey.");
        var allowed = new HashSet<string>(Products.Catalog(settings.Mappings).Where(p => !p.LocalOnly)
            .SelectMany(p => new[] { p.PackageId, p.UpstreamId }), StringComparer.OrdinalIgnoreCase);
        if (request.Packages.Count == 0 || request.Packages.Count > FeedPackage.MaxCount ||
            request.Packages.Any(p => !Input.PackageId(p.Id) || !allowed.Contains(p.Id) || !Versions.Valid(p.Version)
                || !string.IsNullOrEmpty(p.Source) && p.Source != source))
            throw new InvalidOperationException("Indica la versione stabile da scaricare per ciascun prodotto supportato.");

        string staging = StoreDirectory.Create(Path.Combine(root, Guid.NewGuid().ToString("N")));
        try
        {
            var cache = StoreDirectory.Create(Path.Combine(staging, "cache"));
            var packages = new List<PackageInfo>(current.Packages);
            int done = 0;
            foreach (var item in request.Packages)
            {
                token.ThrowIfCancellationRequested();
                FeedFiles.Notify(progress, "Preparazione dei pacchetti offline", item.Id, done++, request.Packages.Count);
                if (packages.Any(p => SameId(p.Id, item.Id) && Versions.Same(p.Version, item.Version)))
                    continue;

                FeedFiles.CheckSpace(root, 0, settings.ReserveGb);
                var output = StoreDirectory.Create(Path.Combine(staging, Guid.NewGuid().ToString("N")));
                var result = runner.Run("download", item.Id, "--version=" + item.Version,
                    "--source=" + source, "--output-directory=" + output, "--internalize",
                    "--cache-location=" + cache, "--limit-output", "--no-progress", "--yes");
                if (result.ExitCode != 0)
                    throw new InvalidOperationException($"Chocolatey non ha potuto scaricare {item.Id} (codice {result.ExitCode}). " +
                        "Package Internalizer richiede Chocolatey for Business o MSP.");
                var batch = FeedFiles.Read(output, false, token);
                if (!batch.Packages.Any(p => SameId(p.Id, item.Id) && Versions.Same(p.Version, item.Version)))
                    throw new InvalidDataException("Chocolatey non ha fornito la versione richiesta del pacchetto.");
                packages.AddRange(batch.Packages);
            }
            return Publish(root, current, packages, settings.ReserveGb, progress, token);
        }
        finally
        {
            Directory.Delete(staging, true);
        }
    }

    static bool SameId(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    internal static IEnumerable<PackageInfo> Keep(IEnumerable<PackageInfo> packages, Settings settings,
        List<AppInfo> inventory, ISet<string> dependencies)
    {
        foreach (var group in packages.GroupBy(p => p.Id, StringComparer.OrdinalIgnoreCase))
        {
            var good = settings.Policies.FirstOrDefault(pair => SameId(pair.Key, group.Key)).Value?.Good;
            var ordered = group.OrderByDescending(p => Versions.Parse(p.Version)).ToList();
            for (int i = 0; i < ordered.Count; ++i)
            {
                var item = ordered[i];
                // Never guess which historical dependency would satisfy another package.
                if (i < 2 || dependencies.Contains(item.Id) ||
                    (Versions.Valid(good) && Versions.Same(good, item.Version)) ||
                    inventory.Any(a => SameId(a.PackageId, item.Id) &&
                        (!Versions.Valid(a.Version) || Versions.Same(a.Version, item.Version))))
                    yield return item;
            }
        }
    }

    static FeedSnapshot Publish(string root, FeedSnapshot previous, IEnumerable<PackageInfo> packages,
        int reserveGb, Action<ProgressEvent> progress, CancellationToken token)
    {
        var next = FeedFiles.Describe(packages);
        if (next.Packages.Count == 0 || previous.Hash == next.Hash)
        {
            previous.Message = "L’archivio è rimasto invariato.";
            return previous;
        }

        var destination = Path.Combine(root, next.Hash);
        if (Directory.Exists(destination))
        {
            // A previous run may have stopped after the directory move but before committing the pointer.
            var existing = FeedFiles.Read(destination, true, token, progress);
            if (existing.Hash != next.Hash)
                throw new InvalidDataException("Controlla la versione precedente dell’archivio. Il contenuto è diverso da quello previsto.");
        }
        else
        {
            var staging = StoreDirectory.Create(Path.Combine(root, Guid.NewGuid().ToString("N")));
            try
            {
                FeedFiles.Copy(next, staging, reserveGb, true, progress, token);
                Directory.Move(staging, destination);
            }
            finally
            {
                if (Directory.Exists(staging)) Directory.Delete(staging, true);
            }
        }

        token.ThrowIfCancellationRequested();
        StoreJson.Commit(Path.Combine(root, Pointer), stream => StoreJson.Write(stream, next.Hash));
        next.Path = destination;
        foreach (var item in next.Packages) item.Source = destination;
        next.Message = "Archivio verificato e pubblicato. Installa solo pacchetti offline già controllati.";
        if (previous.Path.Length > 0)
        {
            try { Directory.Delete(previous.Path, true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                next.Message += " La versione precedente è ancora in uso. Controlla la cartella " + previous.Path;
            }
        }
        return next;
    }
}
