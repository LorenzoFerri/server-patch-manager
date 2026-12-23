using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace ServerPatch.Core;

// Desktop-facing facade. The UI holds no adapter references or service locator.
public sealed class ConsoleService : IConsoleService
{
    private readonly ServerInspection inspection;
    private readonly SoftwareLibrary library;
    private readonly Maintenance maintenance;
    private readonly IStore store;
    private readonly IReports reports;
    private readonly ISessionLogs logs;
    private readonly IEventDetails events;

    public ConsoleService(ServerInspection inspection, SoftwareLibrary library, Maintenance maintenance,
        IStore store, IReports reports, ISessionLogs logs, IEventDetails events)
    {
        this.inspection = inspection;
        this.library = library;
        this.maintenance = maintenance;
        this.store = store;
        this.reports = reports;
        this.logs = logs;
        this.events = events;
    }

    public Task<HostSnapshot> InspectAsync() => inspection.InspectAsync();
    public Task<List<Patch>> ScanAsync() => inspection.ScanAsync();
    public Task<List<UpdateEvent>> UpdateHistoryAsync() => inspection.UpdateHistoryAsync();
    public Task<string> ExplainAsync(UpdateEvent item) => Task.Run(() => events.Explain(item));
    public Task<List<string>> DiagnoseAsync() => inspection.DiagnoseAsync();
    public Task<BackupReport> CheckBackupAsync(BackupRequest request, CancellationToken token) =>
        inspection.CheckBackupAsync(request, token);
    public Task<Job> AuditAsync() => inspection.AuditAsync();

    public Task<List<Job>> HistoryAsync() => Task.Run(store.History);
    public Task<Job> ReadAsync(string id) => Task.Run(() => store.Load(id));
    public Task<string> LogsAsync(string id, bool cbs, bool errorsOnly) =>
        Task.Run(() => logs.Read(store.Load(id), cbs, errorsOnly));
    public Task ExportReportAsync(string id, string directory, bool diagnostic) =>
        Task.Run(() => reports.Export(store.Load(id), directory, diagnostic));
    public IDisposable Watch(Action changed) => store.Watch(changed);

    public Task<Job> InspectPlanAsync(Job draft) => Task.Run(() => maintenance.PreviewAsync(draft, inspection.BackupCheck, true));
    public Task<Job> PreviewAsync(Job draft) => Task.Run(() => maintenance.PreviewAsync(draft, inspection.BackupCheck));
    public Task<Job> SubmitAsync(Job preview) => Task.Run(() => maintenance.Submit(preview));
    public Task CancelAsync(string id) => Task.Run(() => maintenance.Cancel(id));
    public Task RecoverAsync(string id) => Task.Run(() => maintenance.Recover(id));

    public Task<List<AppRow>> AppsAsync(bool online, IProgress<ProgressEvent> progress, CancellationToken token) =>
        library.AppsAsync(online, progress, token);
    public Task<List<AppInfo>> CatalogAsync() => library.CatalogAsync();
    public Task<List<PackageInfo>> SearchAsync(string id, CancellationToken token) => library.SearchAsync(id, token);
    public Task<Settings> SettingsAsync() => library.SettingsAsync();
    public Task SaveSettingsAsync(Settings settings) => library.SaveSettingsAsync(settings);
    public Task ExportSettingsAsync(string path) => library.ExportSettingsAsync(path);
    public Task ImportSettingsAsync(string path) => library.ImportSettingsAsync(path);
    public Task SetPolicyAsync(AppInfo app, RuleAction action) => library.SetPolicyAsync(app, action);
    public Task AssociateAsync(AppInfo app, string id) => library.AssociateAsync(app, id);
    public Task<FeedSnapshot> FeedAsync(FeedRequest request, IProgress<ProgressEvent> progress, CancellationToken token) =>
        library.FeedAsync(request, progress, token);
}
