using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace ServerPatch.Core;

public enum Phase { Draft, Scheduled, Running, WaitingRestart, RestartRequested, Verifying, ReviewRequired, Cancelled, Completed, Warnings, Failed }
public enum RuleAction { Confirm, Suspend, Resume }
public enum FeedAction { Verify, Import, Export, Collect, Prune, InspectFolder, ChangeVolume }
public enum PackageAction { Update, Adopt, Online }
public interface IReadiness { void WaitForServices(Job job); }
public interface ISessionLogs { string Read(Job job, bool cbs, bool errorsOnly); }
public interface IEventDetails { string Explain(UpdateEvent item); }
public interface IClock { long UtcNow { get; } }
public interface IHost
{
    HostSnapshot Inspect();
    void AcquireDomainLock(Job job);
    void ReleaseDomainLock(Job job);
}
public interface IScheduler
{
    void Register(Job job);
    void ScheduleRestart(Job job);
    void Remove(Job job, bool keepShow);
    void ValidateWorker(Job job, string mode);
    void Restart();
    bool IsRunning(Job job);
}
public interface IStore
{
    string Root { get; }
    IDisposable Acquire();
    IDisposable Lease(string jobId);
    void Save(Job job);
    Job Load(string id);
    List<Job> History();
    Settings ReadSettings();
    void SaveSettings(Settings settings);
    Settings ImportSettings(string path);
    void ExportSettings(Settings settings, string path);
    IDisposable Watch(Action changed);
}
public interface IReports
{
    string Write(Job job);
    void Export(Job job, string directory, bool diagnostic);
}
public interface IInventory { List<AppInfo> Read(); }
public interface IBackup
{
    Task<BackupReport> CheckAsync(BackupRequest request, CancellationToken token);
}
public interface IUpdates
{
    List<Patch> Scan();
    List<UpdateEvent> History();
    List<string> Diagnose();
    void Validate(List<Patch> patches);
    Task InstallAsync(List<Patch> patches, Action<ProgressEvent> progress, Action<ItemResult> result, Action beforeInstall);
    List<ItemResult> Verify(List<Patch> patches);
}
public interface IOnlineUpdates
{
    Task<PackageInfo> FindAsync(AppInfo app, CancellationToken token);
    Task ValidateAsync(AppChange change, CancellationToken token);
    Task<ItemResult> ApplyAsync(AppChange change, Action<ProgressEvent> progress, Action beforeInstall);
}
public interface IPackages
{
    Task<List<PackageInfo>> ListAsync(string source, bool installed, string query, CancellationToken token);
    Task ValidateAsync(AppChange change, string source, CancellationToken token);
    Task<ItemResult> ApplyAsync(AppChange change, string source, Action<ProgressEvent> progress);
}
public interface IFeed
{
    FeedSnapshot Current(string cachePath);
    Task<FeedSnapshot> ExecuteAsync(FeedRequest request, Settings settings, List<AppInfo> inventory, Action<ProgressEvent> progress, CancellationToken token);
}

public sealed class HostSnapshot
{
    public string Host { get; set; } = "";
    public string OS { get; set; } = "";
    public string ApplicationIssue { get; set; } = "";
    public string BootId { get; set; } = "";
    public string Source { get; set; } = "";
    public string Zone { get; set; } = "";
    public string Domain { get; set; } = "";
    public string Pdc { get; set; } = "";
    public string Partner { get; set; } = "";
    public string OperatorSid { get; set; } = "";
    public int Build { get; set; }
    public int Role { get; set; }
    public int DomainControllers { get; set; }
    public int OpenFiles { get; set; }
    public int ActiveSessions { get; set; }
    public int DisconnectedRdp { get; set; }
    public bool Server { get; set; }
    public bool Admin { get; set; }
    public bool Cluster { get; set; }
    public bool HyperV { get; set; }
    public bool PendingRestart { get; set; }
    public bool Busy { get; set; }
    public bool ForcedRestart { get; set; }
    public bool DomainHealthy { get; set; }
    public long FreeBytes { get; set; }
    public List<string> RunningServices { get; set; } = new();
    public List<string> Shares { get; set; } = new();
    public List<string> Issues { get; set; } = new();
    public List<string> Notes { get; set; } = new();
    public List<Guest> Guests { get; set; } = new();
}

public sealed class Guest
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Detail { get; set; } = "";
    public int State { get; set; }
    public int Health { get; set; }
    public List<int> OperationalStatus { get; set; } = new();
}

public sealed class AppInfo
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    public string Publisher { get; set; } = "";
    public string Architecture { get; set; } = "";
    public string Channel { get; set; } = "";
    public string Locale { get; set; } = "";
    public string Installer { get; set; } = "";
    public string ProductId { get; set; } = "";
    public string PackageId { get; set; } = "";
    public string UpstreamId { get; set; } = "";
    public string Note { get; set; } = "";
    public bool PerUser { get; set; }
    public bool Advanced { get; set; }
    public bool LocalOnly { get; set; }
}

public sealed class AppChange
{
    public AppInfo Before { get; set; } = new();
    public PackageInfo Target { get; set; } = new();
    public PackageAction Action { get; set; }
    public bool AllowMissing { get; set; }
}

public sealed class PackageInfo
{
    public string CatalogVersion { get; set; } = "";
    public string Id { get; set; } = "";
    public string Version { get; set; } = "";
    public string Hash { get; set; } = "";
    public string FileName { get; set; } = "";
    public string Source { get; set; } = "";
    public string Notes { get; set; } = "";
    public long Size { get; set; }
}

public sealed class Patch
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Kb { get; set; } = "";
    public string Category { get; set; } = "";
    public string License { get; set; } = "";
    public string LicenseHash { get; set; } = "";
    public string Reason { get; set; } = "";
    public int Revision { get; set; }
    public bool Sql { get; set; }
    public bool Allowed { get; set; }
    public bool Exclusive { get; set; }
}

public sealed class UpdateEvent
{
    public bool DefinitionUpdate => Title?.IndexOf("KB2267602", StringComparison.OrdinalIgnoreCase) >= 0 ||
        Title?.IndexOf("KB4052623", StringComparison.OrdinalIgnoreCase) >= 0;
    public long LaterSuccessUtc { get; set; }
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Operation { get; set; } = "";
    public string Result { get; set; } = "";
    public string Code { get; set; } = "";
    public string Client { get; set; } = "";
    public long Utc { get; set; }
    public int Revision { get; set; }
}

public sealed class ProgressEvent
{
    public string Stage { get; set; } = "";
    public string Message { get; set; } = "";
    public int Percent { get; set; } = -1;
}

public sealed class ItemResult
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    public string Message { get; set; } = "";
    public string Code { get; set; } = "";
    public bool Success { get; set; }
    public bool Restart { get; set; }
    public bool BatchRestart { get; set; }
    public bool RequiredReview { get; set; }
}

public sealed class BackupRequest
{
    public string Host { get; set; } = "";
    public string Tenant { get; set; } = "";
    public string ApiHost { get; set; } = "";
    public string Token { get; set; } = "";
    public string JsonPath { get; set; } = "";
    public int MaxHours { get; set; } = 24;
}

public sealed class BackupReport
{
    public string Summary { get; set; } = "";
    public string Host { get; set; } = "";
    public string Tenant { get; set; } = "";
    public bool Healthy { get; set; }
    public long CheckedUtc { get; set; }
    public long LastSuccessUtc { get; set; }
}

public sealed class FeedSnapshot
{
    public string Path { get; set; } = "";
    public string Hash { get; set; } = "";
    public string Message { get; set; } = "";
    public List<PackageInfo> Packages { get; set; } = new();
}

public sealed class FeedRequest
{
    public FeedAction Action { get; set; }
    public string Path { get; set; } = "";
    public string Hash { get; set; } = "";
    public string Source { get; set; } = "";
    public List<PackageInfo> Packages { get; set; } = new();
    public bool Confirmed { get; set; }
}

public sealed class Policy
{
    public string Good { get; set; } = "";
    public bool Hold { get; set; }
    public List<string> Bad { get; set; } = new();
}

public sealed class Settings
{
    public int ReserveGb { get; set; } = 10;
    public int StartHour { get; set; } = 22;
    public int StartMinute { get; set; }
    public int WindowMinutes { get; set; } = 180;
    public int RestartAfterMinutes { get; set; } = 90;
    public int GraceMinutes { get; set; } = 5;
    public string CachePath { get; set; } = "";
    public string OnlineSource { get; set; } = "";
    public List<string> Exclusions { get; set; } = new();
    public Dictionary<string, string> Mappings { get; set; } = new();
    public Dictionary<string, string> Associations { get; set; } = new();
    public Dictionary<string, Policy> Policies { get; set; } = new();
}

public sealed class Job
{
    public string Id { get; set; } = "";
    public string OperatorSid { get; set; } = "";
    public string Host { get; set; } = "";
    public string EngineHash { get; set; } = "";
    public string FeedHash { get; set; } = "";
    public string FeedPath { get; set; } = "";
    public string Status { get; set; } = "";
    public string Domain { get; set; } = "";
    public string Pdc { get; set; } = "";
    public string Partner { get; set; } = "";
    public string ReportPath { get; set; } = "";
    public long StartUtc { get; set; }
    public long EndUtc { get; set; }
    public long RestartUtc { get; set; }
    public long StartedUtc { get; set; }
    public long EndedUtc { get; set; }
    public long UpdatedUtc { get; set; }
    public int GraceMinutes { get; set; } = 5;
    public int ReserveGb { get; set; } = 10;
    public int Percent { get; set; } = -1;
    public bool Deferred { get; set; }
    public bool EarlyRestart { get; set; }
    public bool BackupConfirmed { get; set; }
    public bool SqlApproved { get; set; }
    public bool LicenseApproved { get; set; }
    public bool AdvancedApproved { get; set; }
    public bool AllowAdoption { get; set; }
    public bool AllowMissing { get; set; }
    public bool AllowDisconnected { get; set; }
    public bool AllowHyperV { get; set; }
    public bool AllowRunningGuests { get; set; }
    public bool AllowHyperVRestart { get; set; }
    public bool AllowDomainRestart { get; set; }
    public bool AllowSingleDomain { get; set; }
    public bool CoordinateDomain { get; set; }
    public bool DomainLockHeld { get; set; }
    public bool RestartNeeded { get; set; }
    public bool Checked { get; set; }
    public bool NeedsReview { get; set; }
    public Phase Phase { get; set; }
    public HostSnapshot Baseline { get; set; } = new();
    public BackupReport Backup { get; set; }
    public List<AppChange> Apps { get; set; } = new();
    public List<Patch> Updates { get; set; } = new();
    public List<ItemResult> Results { get; set; } = new();
    public List<string> Log { get; set; } = new();
    public List<string> Warnings { get; set; } = new();
}
