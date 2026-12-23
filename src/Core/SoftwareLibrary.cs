using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace ServerPatch.Core;

// Serializes operator edits and feed changes with plan admission across processes.
public sealed class SoftwareLibrary
{
    private readonly IStore store;
    private readonly ApplicationCatalog catalog;
    private readonly JobJournal journal;

    public SoftwareLibrary(IStore store, ApplicationCatalog catalog, JobJournal journal)
    {
        this.store = store;
        this.catalog = catalog;
        this.journal = journal;
    }

    public Task<List<AppRow>> AppsAsync(bool online, IProgress<ProgressEvent> progress, CancellationToken token) =>
        Task.Run(() => catalog.DiscoverAsync(store.ReadSettings(), online, progress, token), token);
    public Task<List<AppInfo>> CatalogAsync() => Task.Run(() => Products.Catalog(store.ReadSettings().Mappings));
    public Task<List<PackageInfo>> SearchAsync(string id, CancellationToken token) =>
        Task.Run(() => catalog.SearchAsync(store.ReadSettings().OnlineSource, id, token), token);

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
        current.OnlineSource = settings.OnlineSource;
        current.Mappings = settings.Mappings;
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
    public Task AssociateAsync(AppInfo app, string id) => Edit(value => catalog.Associate(value, app, id));

    public Task<FeedSnapshot> FeedAsync(FeedRequest request, IProgress<ProgressEvent> progress, CancellationToken token) =>
        Task.Run(async () =>
        {
            bool changing = request.Action is FeedAction.Import or FeedAction.Collect or FeedAction.Prune or FeedAction.ChangeVolume;
            using var admission = changing ? store.Acquire() : null;
            if (changing) journal.EnsureIdle();
            return await catalog.ExecuteAsync(request, store.ReadSettings(), progress, token)
                .ConfigureAwait(false);
        }, token);
}
