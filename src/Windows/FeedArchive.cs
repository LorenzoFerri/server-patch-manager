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
            throw new ArgumentException("Select a single local feed path.");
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
            return new FeedSnapshot { Message = "The local feed is empty. Import approved packages to begin." };
        }
        if (!Regex.IsMatch(digest, @"\A[0-9A-F]{64}\z"))
            throw new InvalidDataException("Invalid feed identifier.");
        var active = FeedFiles.Read(Path.Combine(root, digest), true, token, report, dependencies);
        if (active.Hash != digest)
            throw new InvalidDataException("The protected feed differs from the approved manifest.");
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
            throw new InvalidOperationException("Confirm the proposed feed change first.");

        if (request.Action == FeedAction.ChangeVolume)
        {
            if (request.Path.Length > 0 && (request.Path.Length != 3 || request.Path[1] != ':' ||
                request.Path[2] != Path.DirectorySeparatorChar || !char.IsLetter(request.Path[0])))
                throw new ArgumentException(@"Select a local drive root such as D:\.");
            string cachePath = request.Path.Length == 0 ? "" :
                Path.Combine(request.Path, "ServerPatchFeed");
            var selected = Open(OpenRoot(cachePath), token, progress, null);
            settings.CachePath = cachePath;
            store.SaveSettings(settings);
            selected.Message = "Feed location changed. Packages remain on their original volume.";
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
                    throw new InvalidDataException("Supply the SHA-256 of SHA256SUMS through a trusted channel.");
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
            throw new InvalidOperationException("There are no packages to export.");
        var parent = new DirectoryInfo(path);
        StoreDirectory.CheckParents(parent);
        if (string.Equals(parent.FullName.TrimEnd(Path.DirectorySeparatorChar), current.Path, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Choose an export folder outside the active feed.");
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
        current.Message = "Exported packages only. Send the SHA-256 of SHA256SUMS separately.";
        return current;
    }

    FeedSnapshot Collect(string root, FeedSnapshot current, FeedRequest request, Settings settings,
        Action<ProgressEvent> progress, CancellationToken token)
    {
        var source = settings.OnlineSource;
        if (!Input.Source(source) || (!string.IsNullOrEmpty(request.Source) && request.Source != source))
            throw new InvalidOperationException("Select the configured HTTPS Chocolatey source.");
        var allowed = new HashSet<string>(Products.Catalog(settings.Mappings).Where(p => !p.LocalOnly)
            .SelectMany(p => new[] { p.PackageId, p.UpstreamId }), StringComparer.OrdinalIgnoreCase);
        if (request.Packages.Count == 0 || request.Packages.Count > FeedPackage.MaxCount ||
            request.Packages.Any(p => !Input.PackageId(p.Id) || !allowed.Contains(p.Id) || !Versions.Valid(p.Version)
                || !string.IsNullOrEmpty(p.Source) && p.Source != source))
            throw new InvalidOperationException("Select explicit stable versions of supported online products.");

        string staging = StoreDirectory.Create(Path.Combine(root, Guid.NewGuid().ToString("N")));
        try
        {
            var cache = StoreDirectory.Create(Path.Combine(staging, "cache"));
            var packages = new List<PackageInfo>(current.Packages);
            int done = 0;
            foreach (var item in request.Packages)
            {
                token.ThrowIfCancellationRequested();
                FeedFiles.Notify(progress, "Internalize", item.Id, done++, request.Packages.Count);
                if (packages.Any(p => SameId(p.Id, item.Id) && Versions.Same(p.Version, item.Version)))
                    continue;

                FeedFiles.CheckSpace(root, 0, settings.ReserveGb);
                var output = StoreDirectory.Create(Path.Combine(staging, Guid.NewGuid().ToString("N")));
                var result = runner.Run("download", item.Id, "--version=" + item.Version,
                    "--source=" + source, "--output-directory=" + output, "--internalize",
                    "--cache-location=" + cache, "--limit-output", "--no-progress", "--yes");
                if (result.ExitCode != 0)
                    throw new InvalidOperationException($"Chocolatey download failed for {item.Id} ({result.ExitCode}). " +
                        "Package Internalizer requires Chocolatey for Business or MSP.");
                var batch = FeedFiles.Read(output, false, token);
                if (!batch.Packages.Any(p => SameId(p.Id, item.Id) && Versions.Same(p.Version, item.Version)))
                    throw new InvalidDataException("Chocolatey did not supply the requested package version.");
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
            previous.Message = "The feed is unchanged.";
            return previous;
        }

        var destination = Path.Combine(root, next.Hash);
        if (Directory.Exists(destination))
        {
            // A previous run may have stopped after the directory move but before committing the pointer.
            var existing = FeedFiles.Read(destination, true, token, progress);
            if (existing.Hash != next.Hash)
                throw new InvalidDataException("A previous generation with unexpected content requires review.");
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
        next.Message = "Published the verified feed. Only reviewed offline packages should be installed.";
        if (previous.Path.Length > 0)
        {
            try { Directory.Delete(previous.Path, true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                next.Message += " Previous generation still in use. Review storage at " + previous.Path;
            }
        }
        return next;
    }
}
