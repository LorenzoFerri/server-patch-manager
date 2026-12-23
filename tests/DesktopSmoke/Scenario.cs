using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ServerPatch.Core;

namespace ServerPatch.DesktopSmoke;

// No Windows adapters, network, files or maintenance workers participate in this scenario.
internal sealed class Scenario : IConsoleService, IDisposable
{
    private Action changed;
    private int revision;
    public Job Draft { get; private set; }
    public bool Subscribed => changed != null;

    public IDisposable Watch(Action notify)
    {
        changed = notify;
        return this;
    }

    public void PublishChange()
    {
        revision++;
        changed();
    }

    public void Dispose() => changed = null;

    public Task<HostSnapshot> InspectAsync() => Task.FromResult(new HostSnapshot
    {
        Host = "TEST-SERVER", OS = "Windows Server", Server = true, Role = 3,
        Build = 20348, FreeBytes = 20L << 30, Source = "Windows Update"
    });

    public Task<Settings> SettingsAsync() => Task.FromResult(new Settings());

    public Task<List<Job>> HistoryAsync()
    {
        long updated = new DateTime(2025, 1, 10, 12, 30, 0, DateTimeKind.Utc).Ticks;
        return Task.FromResult(new List<Job>
        {
            new() { Id = "finished", Phase = Phase.Completed, UpdatedUtc = updated },
            new()
            {
                Id = "in-progress", Phase = Phase.Running, UpdatedUtc = updated,
                StartedUtc = updated - 12 * TimeSpan.TicksPerMinute, Percent = 40
            }
        });
    }

    public Task<string> LogsAsync(string id, bool cbs, bool errorsOnly) =>
        Task.FromResult($"{id} revision {revision}");

    public Task<List<Patch>> ScanAsync() => Task.FromResult(new List<Patch>
    {
        new()
        {
            Title = "Security update", Kb = "KB54321", Allowed = true,
            License = "Example terms", LicenseHash = "example"
        },
        new() { Title = "SQL update", Allowed = true, Sql = true },
        new() { Title = "Excluded driver", Allowed = false }
    });

    public Task<List<AppRow>> AppsAsync(bool online, IProgress<ProgressEvent> progress, CancellationToken token)
    {
        var app = new AppInfo { Name = "Example app", Version = "6.1" };
        var offer = new AppChange
        {
            Before = app, Target = new PackageInfo { Id = "example", Version = "7.1" }
        };
        return Task.FromResult(new List<AppRow>
        {
            new() { App = app, Offer = offer, Available = "7.1" },
            new() { App = new AppInfo { Name = "Other app" } }
        });
    }

    public Task<FeedSnapshot> FeedAsync(FeedRequest request, IProgress<ProgressEvent> progress, CancellationToken token)
    {
        if (request.Action != FeedAction.Verify) throw new NotSupportedException();
        return Task.FromResult(new FeedSnapshot
        {
            Packages = new List<PackageInfo> { new() { Id = "example", Version = "7.1" } }
        });
    }

    public Task<List<AppInfo>> CatalogAsync() => Task.FromResult(Products.Catalog());

    public Task<List<UpdateEvent>> UpdateHistoryAsync() => Task.FromResult(new List<UpdateEvent>
    {
        new() { Title = "Definition update (KB2267602)" }, new() { Title = "Other update" }
    });

    public Task<Job> InspectPlanAsync(Job draft)
    {
        // Capture the UI request, then stop before opening the preview dialog.
        Draft = draft;
        return Task.FromCanceled<Job>(new CancellationToken(true));
    }

    public Task<Job> PreviewAsync(Job draft) => throw new NotSupportedException();
    public Task<Job> SubmitAsync(Job preview) => throw new NotSupportedException();
    public Task<Job> AuditAsync() => throw new NotSupportedException();
    public Task<Job> ReadAsync(string id) => throw new NotSupportedException();
    public Task CancelAsync(string id) => throw new NotSupportedException();
    public Task RecoverAsync(string id) => throw new NotSupportedException();
    public Task<BackupReport> CheckBackupAsync(BackupRequest request, CancellationToken token) => throw new NotSupportedException();
    public Task<List<PackageInfo>> SearchAsync(string id, CancellationToken token) => throw new NotSupportedException();
    public Task<string> ExplainAsync(UpdateEvent item) => throw new NotSupportedException();
    public Task<List<string>> DiagnoseAsync() => throw new NotSupportedException();
    public Task SaveSettingsAsync(Settings settings) => throw new NotSupportedException();
    public Task ImportSettingsAsync(string path) => throw new NotSupportedException();
    public Task ExportSettingsAsync(string path) => throw new NotSupportedException();
    public Task SetPolicyAsync(AppInfo app, RuleAction action) => throw new NotSupportedException();
    public Task AssociateAsync(AppInfo app, string id) => throw new NotSupportedException();
    public Task ExportReportAsync(string id, string directory, bool diagnostic) => throw new NotSupportedException();
}
