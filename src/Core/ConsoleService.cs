using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ServerPatch.Core;

// Thread boundary for the desktop and headless audit clients. All synchronous
// probes and file operations run off the WinForms message loop.
public sealed class ConsoleService : IConsoleService
{
    private readonly IStore store;
    private readonly IClock clock;
    private readonly IHost host;
    private readonly IInventory inventory;
    private readonly IUpdates updates;
    private readonly IPackages packages;
    private readonly IFeed feed;
    private readonly IBackup backup;
    private readonly IReports reports;
    private readonly ISessionLogs logs;
    private readonly IEventDetails events;
    private readonly ApplicationCatalog catalog;
    private readonly Maintenance maintenance;
    private readonly JobJournal journal;
    private BackupReport backupCheck;

    public ConsoleService(IStore store, IClock clock, IHost host, IInventory inventory, IUpdates updates,
        IPackages packages, IFeed feed, IBackup backup, IReports reports, ISessionLogs logs, IEventDetails events,
        ApplicationCatalog catalog, Maintenance maintenance, JobJournal journal)
    {
        this.store = store;
        this.clock = clock;
        this.host = host;
        this.inventory = inventory;
        this.updates = updates;
        this.packages = packages;
        this.feed = feed;
        this.backup = backup;
        this.reports = reports;
        this.logs = logs;
        this.events = events;
        this.catalog = catalog;
        this.maintenance = maintenance;
        this.journal = journal;
    }

    public Task<HostSnapshot> InspectAsync() => Task.Run(host.Inspect);
    public Task<List<Patch>> ScanAsync() => Task.Run(updates.Scan);
    public Task<List<UpdateEvent>> UpdateHistoryAsync() => Task.Run(updates.History);
    public Task<string> ExplainAsync(UpdateEvent item) => Task.Run(() => events.Explain(item));
    public Task<List<string>> DiagnoseAsync() => Task.Run(updates.Diagnose);
    public Task<List<Job>> HistoryAsync() => Task.Run(store.History);
    public Task<Job> ReadAsync(string id) => Task.Run(() => store.Load(id));
    public Task<string> LogsAsync(string id, bool cbs, bool errorsOnly) =>
        Task.Run(() => logs.Read(store.Load(id), cbs, errorsOnly));
    public Task ExportReportAsync(string id, string directory, bool diagnostic) =>
        Task.Run(() => reports.Export(store.Load(id), directory, diagnostic));
    public IDisposable Watch(Action changed) => store.Watch(changed);

    public Task<BackupReport> CheckBackupAsync(BackupRequest request, CancellationToken token)
    {
        backupCheck = new BackupReport { Host = request.Host, Summary = "Backup check incomplete." };
        return Task.Run(async () => backupCheck = await backup.CheckAsync(request, token).ConfigureAwait(false), token);
    }

    public Task<Job> InspectPlanAsync(Job draft) => Task.Run(() => maintenance.PreviewAsync(draft, backupCheck, true));
    public Task<Job> PreviewAsync(Job draft) => Task.Run(() => maintenance.PreviewAsync(draft, backupCheck));
    public Task<Job> SubmitAsync(Job preview) => Task.Run(() => maintenance.Submit(preview));
    public Task CancelAsync(string id) => Task.Run(() => maintenance.Cancel(id));
    public Task RecoverAsync(string id) => Task.Run(() => maintenance.Recover(id));

    public Task<List<AppRow>> AppsAsync(bool online, IProgress<ProgressEvent> progress, CancellationToken token) =>
        Task.Run(() => catalog.DiscoverAsync(store.ReadSettings(), online, progress, token), token);
    public Task<List<AppInfo>> CatalogAsync() => Task.Run(() => Products.Catalog(store.ReadSettings().Mappings));
    public Task<List<PackageInfo>> SearchAsync(string id, CancellationToken token) =>
        Task.Run(() => packages.ListAsync(store.ReadSettings().OnlineSource, false, id, token), token);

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
            var apps = request.Action == FeedAction.Prune ? inventory.Read() : new List<AppInfo>();
            return await feed.ExecuteAsync(request, store.ReadSettings(), apps, e => progress?.Report(e), token)
                .ConfigureAwait(false);
        }, token);

    public Task<Job> AuditAsync() => Task.Run(() =>
    {
        var start = clock.UtcNow;
        var job = JobJournal.Create(host.Inspect());
        job.StartedUtc = job.StartUtc = start;
        job.Backup = backupCheck;
        job.Warnings.AddRange(job.Baseline.Issues);
        job.Log.AddRange(job.Baseline.Notes);
        try
        {
            foreach (var item in inventory.Read())
                job.Log.Add($"{item.Name} · {item.Version} · {item.Architecture} · {item.Publisher} · {item.Note}");
        }
        catch (Exception ex) { job.Warnings.Add("Application inventory unavailable. " + ex.Message); }
        try { job.Updates = updates.Scan(); }
        catch (Exception ex) { job.Warnings.Add("Windows scan unavailable. " + ex.Message); }
        job.EndUtc = clock.UtcNow;
        job.Checked = !job.Warnings.Any();
        journal.Finish(job, Phase.Completed, "Read-only audit. No changes requested.");
        return job;
    });
}
