using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Threading;
using System.Threading.Tasks;
using ServerPatch.Core;

namespace ServerPatch.Windows;

// Store the original WinGet manifest, never a serialized command, absolute path,
// or a preapproved installation plan. Re-derive all installer metadata on the target.
[DataContract]
internal sealed class CatalogRelease
{
    [DataMember(IsRequired = true)] internal string Variant;
    [DataMember(IsRequired = true)] internal string Release;
    [DataMember(IsRequired = true)] internal string Hash;
    [DataMember(IsRequired = true)] internal string Manifest;
    internal PackageInfo Package { get; private set; }

    internal CatalogRelease(PackageInfo package, string manifest)
    {
        Package = package;
        Variant = package.Id;
        Release = package.CatalogVersion;
        Hash = package.Hash;
        Manifest = manifest;
    }

    internal void Resolve(AppInfo variant, int build, bool os64)
    {
        var package = OnlineRules.Select(variant, Release, build, os64, Manifest);
        if (package.Hash != Hash)
            throw new InvalidDataException("L’impronta dell’installer non corrisponde al manifesto WinGet.");
        package.FromArchive = true;
        Package = package;
    }
}

// The coordinator serializes mutations with plan admission. Payloads are immutable
// by SHA-256. A single replacement of the protected index publishes a complete batch.
internal sealed partial class PackageArchive : IApplicationArchive
{
    [DataContract]
    private sealed class Index
    {
        [DataMember(IsRequired = true)] public int Schema = 1;
        [DataMember(IsRequired = true)] public List<CatalogRelease> Packages = new();
    }

    private const string IndexName = "Indice.json";
    private const int IndexLimit = 32 * 1024 * 1024;
    private static readonly Dictionary<string, AppInfo> Variants = Products.Catalog()
        .Where(a => !a.LocalOnly && a.ProductId != "jre8").ToDictionary(a => a.PackageId);
    private readonly int build;
    private readonly bool os64;
    private readonly string root;
    private readonly Func<AppInfo, CancellationToken, Task<CatalogRelease>> resolve;
    private readonly PublisherInstaller installer;

    internal PackageArchive(string root, int build, bool os64,
        Func<AppInfo, CancellationToken, Task<CatalogRelease>> resolve, PublisherInstaller installer)
    {
        this.root = root;
        this.build = build;
        this.os64 = os64;
        this.resolve = resolve;
        this.installer = installer;
    }

    private string Open()
    {
        StoreDirectory.VerifyDirectory(root);
        return StoreDirectory.Create(Path.Combine(root, "Archive"));
    }

    private static bool ValidHash(string hash) => hash?.Length == 64 && hash.All(Uri.IsHexDigit);

    private static string Payload(string hash)
    {
        if (!ValidHash(hash)) throw new InvalidDataException("Impronta SHA-256 non valida.");
        return hash + ".bin";
    }

    private Dictionary<string, CatalogRelease> ResolveIndex(Index index, bool importing)
    {
        if (index?.Schema != 1 || index.Packages == null || index.Packages.Count == 0 ||
            index.Packages.Count > Variants.Count)
            throw new InvalidDataException("Indice dell’archivio vuoto o non supportato.");
        var seen = new HashSet<string>();
        var result = new Dictionary<string, CatalogRelease>();
        foreach (var item in index.Packages)
        {
            if (item?.Variant == null || !seen.Add(item.Variant) || !Variants.TryGetValue(item.Variant, out var variant) ||
                !ValidHash(item.Hash) || !OnlineRules.VersionInChannel(variant, item.Release) ||
                string.IsNullOrWhiteSpace(item.Manifest) || item.Manifest.Length > 512 * 1024)
                throw new InvalidDataException("Il pacchetto nell’indice non corrisponde a una variante del catalogo.");
            try { item.Resolve(variant, build, os64); }
            catch (NotSupportedException) when (importing)
            {
                // A mixed portable archive can also contain variants for a different OS or architecture.
                continue;
            }
            result.Add(item.Variant, item);
        }
        if (result.Count == 0)
            throw new NotSupportedException("L’archivio non contiene varianti compatibili con questo server.");
        return result;
    }

    private Dictionary<string, CatalogRelease> Read(string directory)
    {
        using var access = StoreDirectory.SnapshotLock(directory, false);
        Index index;
        try { index = StoreJson.Read<Index>(Path.Combine(directory, IndexName), true, IndexLimit); }
        catch (FileNotFoundException) { return new(); }
        return ResolveIndex(index, false);
    }

    public IReadOnlyDictionary<string, string> VersionsByVariant() =>
        Read(Open()).ToDictionary(pair => pair.Key, pair => pair.Value.Package.Version);

    public bool Supports(AppInfo variant) => Read(Open()).ContainsKey(variant.PackageId);

    public Task<PackageInfo> FindAsync(AppInfo app, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var directory = Open();
        if (!Read(directory).TryGetValue(app.PackageId, out var entry))
            throw new NotSupportedException("Nessun pacchetto in archivio per questa variante.");
        using var file = OpenVerified(directory, entry, token);
        return Task.FromResult(entry.Package);
    }

    private static FileStream OpenVerified(string directory, CatalogRelease entry, CancellationToken token)
    {
        var path = Path.Combine(directory, Payload(entry.Hash));
        StoreDirectory.VerifyFile(path);
        var input = File.OpenRead(path);
        try
        {
            PublisherInstaller.Verify(input, Variants[entry.Variant].Installer, entry.Hash, token);
            input.Position = 0;
            return input;
        }
        catch { input.Dispose(); throw; }
    }

    internal void CopyTo(PackageInfo target, string destination)
    {
        var directory = Open();
        var path = Path.Combine(directory, Payload(target.Hash));
        StoreDirectory.VerifyFile(path);
        using var input = File.OpenRead(path);
        using var output = StoreDirectory.CreateFile(destination);
        // PublisherInstaller locks and verifies the staged copy before executing it.
        Copy(input, output, input.Length, PublisherInstaller.MaxBytes, CancellationToken.None);
    }

    public async Task<PackageInfo> DownloadAsync(AppInfo variant, int reserveGb, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!Variants.TryGetValue(variant.PackageId, out var app))
            throw new NotSupportedException("La variante non è disponibile per l’archivio.");
        var entry = await resolve(app, token).ConfigureAwait(false);
        var directory = Open();
        var existing = Read(directory);
        CheckReplacement(existing, entry);
        string payload = Path.Combine(directory, Payload(entry.Hash));
        if (File.Exists(payload))
        {
            using var verified = OpenVerified(directory, entry, token);
        }
        else
        {
            string temporary = Path.Combine(directory, Guid.NewGuid().ToString("N") + "." + app.Installer);
            try
            {
                await installer.DownloadVerifiedAsync(app, entry.Package, temporary, reserveGb, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                File.Move(temporary, payload);
            }
            finally { File.Delete(temporary); }
        }
        entry.Resolve(app, build, os64);
        Publish(directory, existing, new[] { entry });
        return entry.Package;
    }

    private static void CheckReplacement(Dictionary<string, CatalogRelease> existing, CatalogRelease entry)
    {
        if (!existing.TryGetValue(entry.Variant, out var prior)) return;
        int order = Versions.Compare(entry.Package.Version, prior.Package.Version);
        if (order < 0 || Versions.Compare(entry.Release, prior.Release) < 0)
            throw new InvalidDataException($"L’archivio contiene già una versione più recente di {entry.Variant}.");
        if (order == 0 && prior.Hash != entry.Hash)
            throw new InvalidDataException($"Impronta diversa per la stessa versione di {entry.Variant}.");
    }

    private static void Publish(string directory, Dictionary<string, CatalogRelease> existing, IEnumerable<CatalogRelease> incoming)
    {
        var previous = existing.Values.Select(item => item.Hash).Distinct().ToList();
        foreach (var entry in incoming) existing[entry.Variant] = entry;
        var index = new Index { Packages = existing.Values.OrderBy(item => item.Variant, StringComparer.Ordinal).ToList() };
        using var access = StoreDirectory.SnapshotLock(directory, true);
        StoreJson.Commit(Path.Combine(directory, IndexName), stream => StoreJson.Write(stream, index, IndexLimit));
        foreach (var hash in previous.Except(index.Packages.Select(item => item.Hash)))
        {
            string path = Path.Combine(directory, Payload(hash));
            if (!File.Exists(path)) continue;
            StoreDirectory.VerifyFile(path);
            File.Delete(path);
        }
    }
}
