using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ServerPatch.Core;

namespace ServerPatch.Windows;

// Read Microsoft community manifests directly. No WinGet client, package source
// registration, downloaded scripts or credentials on the target host.
public sealed class OnlineUpdates : IOnlineUpdates, IDisposable
{
    private readonly HttpClient client;
    private readonly PackageArchive archive;
    public IApplicationArchive Archive => archive;
    private readonly IInventory inventory;
    private readonly PublisherInstaller installer;
    private readonly int build;
    private readonly bool os64;
    private readonly Func<AppInfo, IReadOnlyList<string>, string> selectFirstInstall;

    public OnlineUpdates(IInventory inventory, string root) : this(inventory, root, Latest) { }

    internal OnlineUpdates(IInventory inventory, string root, Func<AppInfo, IReadOnlyList<string>, string> selector)
        : this(inventory, root, new HttpClientHandler
        {
            AllowAutoRedirect = false, UseCookies = false, UseDefaultCredentials = false
        }, Environment.OSVersion.Version.Build, Environment.Is64BitOperatingSystem, selector) { }

    internal OnlineUpdates(IInventory inventory, string root, HttpMessageHandler handler, int build, bool os64)
        : this(inventory, root, handler, build, os64, Latest) { }

    internal OnlineUpdates(IInventory inventory, string root, HttpMessageHandler handler, int build, bool os64,
        Func<AppInfo, IReadOnlyList<string>, string> selector)
    {
        selectFirstInstall = selector ?? throw new ArgumentNullException(nameof(selector));
        this.inventory = inventory;
        this.build = build;
        this.os64 = os64;
        client = new HttpClient(handler)
        {
            MaxResponseContentBufferSize = 4 * 1024 * 1024,
            Timeout = TimeSpan.FromSeconds(45)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("ServerPatchManager/" + typeof(OnlineUpdates).Assembly.GetName().Version);
        installer = new PublisherInstaller(root, client);
        archive = CreateArchive(root, Latest);
    }

    public void Dispose() => client.Dispose();

    [DataContract]
    private sealed class Entry
    {
        [DataMember(Name = "type")] public string Type { get; set; }
        [DataMember(Name = "name")] public string Name { get; set; }
    }

    private static string Folder(string id) =>
        "manifests/" + char.ToLowerInvariant(id[0]) + "/" + string.Join("/", id.Split('.').Select(Uri.EscapeDataString));

    private static IOException AccessError(HttpResponseMessage response)
    {
        var headers = response.Headers;
        bool exhausted = headers.TryGetValues("X-RateLimit-Remaining", out var values) && values.FirstOrDefault() == "0";
        var delay = headers.RetryAfter;
        int status = (int)response.StatusCode;
        if (status == 403 && !exhausted && delay == null)
            return new IOException("Accesso al catalogo WinGet negato (HTTP 403). Verifica le regole di rete e del proxy.");

        string message = $"Limite di richieste al catalogo WinGet raggiunto (HTTP {status}).";
        if (exhausted && headers.TryGetValues("X-RateLimit-Reset", out var reset) &&
            long.TryParse(reset.FirstOrDefault(), NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) &&
            seconds is > 0 and <= 253402300799)
        {
            var utc = DateTimeOffset.FromUnixTimeSeconds(seconds).ToString("dd/MM/yyyy HH:mm:ss", CultureInfo.InvariantCulture);
            message += $" Nuova disponibilità prevista il {utc} UTC.";
        }
        else if (delay?.Delta is TimeSpan wait)
            message += $" Attendi almeno {(long)wait.TotalSeconds} secondi prima di ripetere la ricerca.";
        return new CatalogRateLimitException(message);
    }

    private async Task<byte[]> ReadAsync(string url, CancellationToken token)
    {
        try
        {
            using var response = await client.GetAsync(url, token).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.Forbidden or (HttpStatusCode)429)
                throw AccessError(response);
            if (response.StatusCode != HttpStatusCode.OK)
                throw new IOException($"Catalogo WinGet non disponibile (HTTP {(int)response.StatusCode}).");
            return await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException("Il catalogo WinGet non ha risposto in tempo.");
        }
        catch (HttpRequestException ex)
        {
            var host = new Uri(url).Host;
            for (Exception cause = ex; cause != null; cause = cause.InnerException)
            {
                if (cause is WebException { Status: WebExceptionStatus.TrustFailure })
                    throw new IOException($"Windows non considera attendibile il certificato di {host}. Verifica data, ora e certificati del server.", ex);
                if (cause is WebException { Status: WebExceptionStatus.SecureChannelFailure } or System.Security.Authentication.AuthenticationException)
                    throw new IOException($"Connessione TLS a {host} non riuscita. Verifica la compatibilità TLS di Windows e del proxy." +
                        (build is 6002 or 6003 ? " Su Server 2008 SP2 anche con TLS 1.2 attivo GitHub può rifiutare la connessione." : ""), ex);
            }
            throw new IOException($"Connessione al catalogo WinGet non riuscita. Verifica rete, proxy e TLS per {host}.", ex);
        }
    }

    private static string Latest(AppInfo app, IReadOnlyList<string> releases) => releases[0];

    private string LookupId(AppInfo app) => app.ProductId == "jre8"
        ? OracleJre.Identifier(app, os64) : OnlineRules.Identifier(app, build, os64);

    public bool Supports(AppInfo variant)
    {
        try { LookupId(variant); return true; }
        catch (NotSupportedException) { return false; }
    }

    public async Task<PackageInfo> FindAsync(AppInfo app, CancellationToken token) =>
        (await FindReleaseAsync(app, app.Version == "" ? selectFirstInstall : Latest, token).ConfigureAwait(false)).Package;

    // A portable archive records exactly the manifest used for selection. The destination
    // will apply its own platform and installer rules to the same bytes without HTTP.
    internal PackageArchive CreateArchive(string root, Func<AppInfo, IReadOnlyList<string>, string> select) =>
        new PackageArchive(root, build, os64, (app, token) => FindReleaseAsync(app, select, token), installer);

    private async Task<CatalogRelease> FindReleaseAsync(AppInfo app,
        Func<AppInfo, IReadOnlyList<string>, string> select, CancellationToken token)
    {
        var id = LookupId(app);
        var releases = await ReleasesAsync(app, id, token).ConfigureAwait(false);
        if (releases.Count == 0) throw new NotSupportedException("Nessuna versione stabile compatibile nel catalogo.");
        if (app.ProductId == "winrar")
            return await WinRarReleaseAsync(app, id, releases, select, token).ConfigureAwait(false);
        var version = select(app, releases);
        if (!releases.Contains(version, StringComparer.Ordinal))
            throw new InvalidDataException("La versione selezionata non compare nel catalogo WinGet.");
        return await ResolveAsync(app, id, version, token).ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<string>> ReleasesAsync(AppInfo app, string id, CancellationToken token)
    {
        var url = "https://api.github.com/repos/microsoft/winget-pkgs/contents/" + Folder(id) + "?ref=master";
        var data = await ReadAsync(url, token).ConfigureAwait(false);
        try
        {
            using var stream = new MemoryStream(data, false);
            var entries = (Entry[])new DataContractJsonSerializer(typeof(Entry[])).ReadObject(stream);
            if (entries == null || entries.Length >= 1000)
                throw new InvalidDataException("Elenco delle versioni assente o incompleto.");
            return entries.Where(e => e?.Type == "dir" && OnlineRules.VersionInChannel(app, e.Name))
                .Select(e => e.Name).OrderByDescending(Versions.Parse).ThenByDescending(v => v, StringComparer.Ordinal)
                .ToList().AsReadOnly();
        }
        catch (SerializationException ex) { throw new InvalidDataException("Risposta del catalogo non valida.", ex); }
    }

    // WinRAR publishes translations independently under one package ID.
    // Missing translations are not a release for that language. Any invalid manifest
    // or ambiguous match must still stop the lookup before it can select a file.
    private async Task<CatalogRelease> WinRarReleaseAsync(AppInfo app, string id, IReadOnlyList<string> releases,
        Func<AppInfo, IReadOnlyList<string>, string> select, CancellationToken token)
    {
        var available = new List<CatalogRelease>();
        foreach (var release in releases)
        {
            var yaml = await ReadManifestAsync(app, id, release, token).ConfigureAwait(false);
            var entries = InstallerManifest.Read(yaml, id, release);
            if (!entries.Any(entry => entry.InstallerLocale == app.Locale)) continue;
            var package = new CatalogRelease(OnlineRules.Select(app, release, build, os64, entries), yaml);
            if (select == Latest) return package;
            available.Add(package);
            if (available.Count == 2) break;
        }
        if (available.Count == 0)
            throw new NotSupportedException("Nessuna versione di WinRAR disponibile nella lingua selezionata.");
        var selected = select(app, available.Select(p => p.Package.CatalogVersion).ToArray());
        return available.SingleOrDefault(p => p.Package.CatalogVersion == selected)
            ?? throw new InvalidDataException("Versione di WinRAR non disponibile nella lingua selezionata.");
    }

    private async Task<CatalogRelease> ResolveAsync(AppInfo app, string id, string version, CancellationToken token)
    {
        var yaml = await ReadManifestAsync(app, id, version, token).ConfigureAwait(false);
        var entries = InstallerManifest.Read(yaml, id, version);
        var package = app.ProductId == "jre8" ? OracleJre.VersionInfo(app, version, entries)
            : OnlineRules.Select(app, version, build, os64, entries);
        return new CatalogRelease(package, yaml);
    }

    private async Task<string> ReadManifestAsync(AppInfo app, string id, string version, CancellationToken token)
    {
        if (!OnlineRules.VersionInChannel(app, version))
            throw new InvalidDataException("La versione richiesta non appartiene al canale approvato.");
        var url = "https://raw.githubusercontent.com/microsoft/winget-pkgs/master/" + Folder(id) +
            "/" + version + "/" + Uri.EscapeDataString(id) + ".installer.yaml";
        var bytes = await ReadAsync(url, token).ConfigureAwait(false);
        try { return new UTF8Encoding(false, true).GetString(bytes); }
        catch (DecoderFallbackException ex) { throw new InvalidDataException("Manifesto WinGet non valido.", ex); }
    }

    internal void CheckInventory(AppChange change, bool installed)
    {
        var app = change.Before;
        var entries = inventory.Read();
        if (change.IsInstall && !installed)
        {
            ApplicationCatalog.RequireAbsent(app, entries);
            return;
        }

        var current = entries.SingleOrDefault(candidate => !candidate.PerUser && candidate.PackageId == app.PackageId);
        if (current == null || current.ProductId != app.ProductId || current.Architecture != app.Architecture ||
            current.Channel != app.Channel || current.Locale != app.Locale || current.Installer != app.Installer ||
            current.Advanced != app.Advanced || current.LocalOnly ||
            (change.IsInstall ? !Products.PublisherMatches(app.ProductId, current.Publisher) : current.Publisher != app.Publisher) ||
            (!installed && (current.Key != app.Key || current.Name != app.Name)) ||
            !Versions.Same(current.Version, installed ? change.Target.Version : app.Version))
            throw new InvalidOperationException(installed
                ? "Windows non ha confermato la versione installata. Verifica il programma."
                : "Il programma è cambiato. Esegui una nuova ricerca.");
        if (installed && app.ProductId == "putty") PuttyMsi.VerifyInstalled(change.Target, current);
    }

    public async Task ValidateAsync(AppChange change, CancellationToken token)
    {
        var app = change.Before;
        var target = change.Target;
        if (change.IsInstall)
            ApplicationCatalog.ValidateTarget(new Settings(), change);
        else if (string.IsNullOrEmpty(app.PackageId) || app.PackageId != target.Id ||
            !Versions.Valid(target.Version) || Versions.Compare(target.Version, app.Version) <= 0)
            throw new InvalidOperationException("Aggiornamento non valido.");
        var id = OnlineRules.Identifier(app, build, os64);
        CheckInventory(change, false);
        // Re-resolve the exact approved release, never substitute the latest.
        var approved = target.FromArchive
            ? await archive.FindAsync(app, token).ConfigureAwait(false)
            : (await ResolveAsync(app, id, target.CatalogVersion, token).ConfigureAwait(false)).Package;
        if (approved.Id != target.Id || approved.CatalogVersion != target.CatalogVersion ||
            approved.FromArchive != target.FromArchive || approved.Source != target.Source || approved.Hash != target.Hash || approved.FileName != target.FileName ||
            approved.Version != target.Version || approved.Notes != target.Notes)
            throw new InvalidDataException("Il pacchetto è cambiato. Esegui una nuova ricerca e verifica il piano.");
    }

    public async Task<ItemResult> ApplyAsync(AppChange change, Action<ProgressEvent> progress, Action beforeInstall)
    {
        await ValidateAsync(change, CancellationToken.None).ConfigureAwait(false);
        // A new registration can appear during the network request for the approved manifest.
        if (change.IsInstall) CheckInventory(change, false);
        return await installer.ApplyAsync(change, progress, () =>
        {
            CheckInventory(change, false);
            beforeInstall();
        }, () => CheckInventory(change, true),
            change.Target.FromArchive ? path => archive.CopyTo(change.Target, path) : null).ConfigureAwait(false);
    }
}
