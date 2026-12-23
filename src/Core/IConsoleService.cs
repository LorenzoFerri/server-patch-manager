using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace ServerPatch.Core;

public sealed class AppRow
{
    public bool LookupFailed { get; set; }
    public AppInfo App { get; set; } = new();
    public AppChange Offer { get; set; }
    public string Status { get; set; } = "";
    public string Available { get; set; } = "";
    public string Good { get; set; } = "";
}

public sealed class ArchiveRow
{
    public AppInfo App { get; set; }
    public string Installed { get; set; } = "";
    public string Version { get; set; } = "";
    public string Status { get; set; } = "";
    public bool CanDownload { get; set; }
}

public interface IConsoleService
{
    Task<HostSnapshot> InspectAsync();
    Task<BackupReport> CheckBackupAsync(BackupRequest request, CancellationToken token);
    Task<List<AppInfo>> InstallableAsync(bool fromArchive = false);
    Task<AppChange> FindInstallAsync(string variantId, CancellationToken token, bool fromArchive = false);
    Task<List<ArchiveRow>> ArchiveAsync();
    Task<List<string>> DownloadArchiveAsync(string[] variantIds, IProgress<ProgressEvent> progress, CancellationToken token);
    Task<string> ExportArchiveAsync(string path, IProgress<ProgressEvent> progress, CancellationToken token);
    Task<int> ImportArchiveAsync(string path, string hash, IProgress<ProgressEvent> progress, CancellationToken token);
    Task<List<AppRow>> ArchivedAppsAsync(IProgress<ProgressEvent> progress, CancellationToken token);
    Task<List<AppRow>> AppsAsync(IProgress<ProgressEvent> progress, CancellationToken token);
    Task<List<Patch>> ScanAsync();
    Task<List<UpdateEvent>> UpdateHistoryAsync();
    Task<string> ExplainAsync(UpdateEvent item);
    Task<List<string>> DiagnoseAsync();
    Task<Settings> SettingsAsync();
    Task SaveSettingsAsync(Settings settings);
    Task ImportSettingsAsync(string path);
    Task ExportSettingsAsync(string path);
    Task SetPolicyAsync(AppInfo app, RuleAction action);
    Task<Job> InspectPlanAsync(Job draft);
    Task<Job> PreviewAsync(Job draft);
    Task<Job> SubmitAsync(Job preview);
    Task<Job> AuditAsync();
    Task<List<Job>> HistoryAsync();
    Task<Job> ReadAsync(string id);
    Task CancelAsync(string id);
    Task RecoverAsync(string id);
    Task<string> LogsAsync(string id, bool cbs, bool errorsOnly);
    Task ExportReportAsync(string id, string directory, bool diagnostic);
    IDisposable Watch(Action changed);
}
