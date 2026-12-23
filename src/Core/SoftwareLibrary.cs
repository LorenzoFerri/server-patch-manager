using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ServerPatch.Core;

// Serializes operator edits with plan admission across processes.
public sealed class SoftwareLibrary
{
    private readonly IStore store;
    private readonly IInventory inventory;
    private readonly IPackageSource online;
    private readonly IApplicationArchive archive;
    private readonly ApplicationCatalog catalog, archived;
    private readonly JobJournal journal;

    public SoftwareLibrary(IStore store, IInventory inventory, IPackageSource online, IApplicationArchive archive, JobJournal journal)
    {
        this.store = store;
        this.inventory = inventory;
        this.online = online;
        this.archive = archive;
        catalog = new ApplicationCatalog(inventory, online);
        archived = new ApplicationCatalog(inventory, archive);
        this.journal = journal;
    }

    private ApplicationCatalog Catalog(bool fromArchive) => fromArchive ? archived : catalog;

    public Task<List<AppInfo>> InstallableAsync(bool fromArchive) => Task.Run(Catalog(fromArchive).Installable);
    public Task<AppChange> FindInstallAsync(string variantId, CancellationToken token, bool fromArchive) =>
        Task.Run(() => Catalog(fromArchive).FindInstallAsync(store.ReadSettings(), variantId, token), token);

    public Task<List<AppRow>> AppsAsync(IProgress<ProgressEvent> progress, CancellationToken token, bool fromArchive = false) =>
        Task.Run(() => Catalog(fromArchive).DiscoverAsync(store.ReadSettings(), progress, token), token);

    public Task<List<ArchiveRow>> ArchiveAsync() => Task.Run(() =>
    {
        var versions = archive.VersionsByVariant();
        var installed = inventory.Read().Where(app => !app.PerUser).ToLookup(a => a.PackageId);
        return Products.Catalog().Where(a => !a.LocalOnly && a.ProductId != "jre8" && online.Supports(a))
            .Select(app =>
            {
                versions.TryGetValue(app.PackageId, out var version);
                return new ArchiveRow
                {
                    App = app, Installed = string.Join(", ", installed[app.PackageId].Select(a => a.Version)),
                    Version = version ?? "", CanDownload = true,
                    Status = version == null ? "Da scaricare" : "In archivio"
                };
            }).ToList();
    });

    public Task<List<string>> DownloadArchiveAsync(string[] variantIds, IProgress<ProgressEvent> progress,
        CancellationToken token) => Task.Run(async () =>
    {
        var catalogById = Products.Catalog().ToDictionary(app => app.PackageId);
        Safety.Require(variantIds != null && variantIds.Length > 0 && variantIds.Length <= catalogById.Count &&
            variantIds.Distinct().Count() == variantIds.Length && variantIds.All(id => id != null &&
                catalogById.TryGetValue(id, out var app) && !app.LocalOnly && app.ProductId != "jre8" && online.Supports(app)),
            "Seleziona almeno una variante valida da scaricare.");
        using var admission = store.Acquire();
        journal.EnsureIdle();
        var reserve = store.ReadSettings().ReserveGb;
        var messages = new List<string>();
        foreach (var id in variantIds)
        {
            token.ThrowIfCancellationRequested();
            progress?.Report(new ProgressEvent { Stage = "Download in archivio", Message = id,
                Percent = 100 * messages.Count / variantIds.Length });
            try
            {
                var package = await archive.DownloadAsync(catalogById[id], reserve, token).ConfigureAwait(false);
                messages.Add($"{id}    {package.Version}    In archivio");
            }
            catch (CatalogRateLimitException error)
            {
                messages.Add($"{id}    {error.Message} Download successivi sospesi.");
                break;
            }
            catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException
                or UnauthorizedAccessException or NotSupportedException or TimeoutException)
            {
                token.ThrowIfCancellationRequested();
                messages.Add($"{id}    Download non riuscito. {error.Message}");
            }
        }
        return messages;
    }, token);

    public Task<string> ExportArchiveAsync(string path, IProgress<ProgressEvent> progress, CancellationToken token) =>
        Task.Run(() =>
        {
            using var admission = store.Acquire();
            return archive.Export(path, progress, token);
        }, token);

    public Task<int> ImportArchiveAsync(string path, string hash, IProgress<ProgressEvent> progress,
        CancellationToken token) => Task.Run(() =>
    {
        using var admission = store.Acquire();
        journal.EnsureIdle();
        return archive.Import(path, hash, store.ReadSettings().ReserveGb, progress, token);
    }, token);

    public Task<Settings> SettingsAsync() => Task.Run(store.ReadSettings);
    public Task ExportSettingsAsync(string path) => Task.Run(() => store.ExportSettings(store.ReadSettings(), path));

    private Task Edit(Action<Settings> edit) => Task.Run(() =>
    {
        using var admission = store.Acquire();
        journal.EnsureIdle();
        var current = store.ReadSettings();
        edit(current);
        store.SaveSettings(current);
    });

    public Task SaveSettingsAsync(Settings settings) => Edit(current =>
    {
        current.Exclusions = settings.Exclusions;
        current.ReserveGb = settings.ReserveGb;
        current.StartHour = settings.StartHour;
        current.StartMinute = settings.StartMinute;
        current.WindowMinutes = settings.WindowMinutes;
        current.RestartAfterMinutes = settings.RestartAfterMinutes;
        current.GraceMinutes = settings.GraceMinutes;
    });

    public Task ImportSettingsAsync(string path) => Task.Run(() =>
    {
        using var admission = store.Acquire();
        journal.EnsureIdle();
        store.SaveSettings(store.ImportSettings(path));
    });

    public Task SetPolicyAsync(AppInfo app, RuleAction action) => Edit(value => catalog.SetPolicy(value, app, action));
}
