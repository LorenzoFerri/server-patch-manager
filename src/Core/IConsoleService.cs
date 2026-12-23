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

public interface IConsoleService
{
    Task<HostSnapshot> InspectAsync();
    Task<BackupReport> CheckBackupAsync(BackupRequest request, CancellationToken token);
    Task<List<AppInfo>> InstallableAsync();
    Task<AppChange> FindInstallAsync(string variantId, CancellationToken token);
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
