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
    public int WindowsChecks { get; private set; }
    public int OnlineChecks { get; private set; }
    public string RequestedVariant { get; private set; }
    public bool CancelInstall { get; set; }
    public bool WindowsUnavailable { get; set; }
    public bool AppsUnavailable { get; set; }
    public bool PartialLookup { get; set; }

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
            new() { Id = "completato", Phase = Phase.Completed, UpdatedUtc = updated },
            new()
            {
                Id = "in-corso", Phase = Phase.Running, UpdatedUtc = updated,
                StartedUtc = updated - 12 * TimeSpan.TicksPerMinute, Percent = 40
            }
        });
    }

    public Task<string> LogsAsync(string id, bool cbs, bool errorsOnly) =>
        Task.FromResult($"{id} revisione {revision}");

    public Task<List<Patch>> ScanAsync()
    {
        WindowsChecks++;
        if (WindowsUnavailable) throw new InvalidOperationException("WSUS non disponibile");
        return Task.FromResult(new List<Patch>
        {
            new()
            {
                Title = "Aggiornamento di sicurezza", Kb = "KB54321", Allowed = true,
                License = "Condizioni di esempio", LicenseHash = "example"
            },
            new() { Title = "Aggiornamento SQL", Allowed = true, Sql = true },
            new() { Title = "Driver escluso", Allowed = false },
            new() { Title = "Aggiornamento esclusivo", Allowed = true, Exclusive = true }
        });
    }

    public Task<List<AppInfo>> InstallableAsync() => Task.FromResult(new List<AppInfo>
    {
        new() { Name = "Esempio", PackageId = "example.x86", Architecture = "x86", Installer = "msi" },
        new() { Name = "Esempio", PackageId = "example.x64", Architecture = "x64", Installer = "msi" }
    });

    public async Task<AppChange> FindInstallAsync(string variantId, CancellationToken token)
    {
        RequestedVariant = variantId;
        if (CancelInstall) throw new OperationCanceledException();
        var variant = (await InstallableAsync()).Find(a => a.PackageId == variantId);
        return new AppChange
        {
            IsInstall = true, Before = variant,
            Target = new PackageInfo { Id = variantId, Version = "8.2", Hash = new string('b', 64) }
        };
    }

    public Task<List<AppRow>> AppsAsync(IProgress<ProgressEvent> progress, CancellationToken token)
    {
        OnlineChecks++;
        if (AppsUnavailable)
            return Task.FromException<List<AppRow>>(new InvalidOperationException("Servizio del produttore non disponibile"));
        var app = new AppInfo { Name = "Applicazione di prova", Version = "6.1", PackageId = "example" };
        var offer = new AppChange
        {
            Before = app,
            Target = new PackageInfo
            {
                Id = app.PackageId, Version = "7.1", Source = "https://example.org/example.exe", Hash = new string('a', 64)
            }
        };
        var advanced = new AppInfo { Name = "Applicazione avanzata", Advanced = true, PackageId = "advanced" };
        return Task.FromResult(new List<AppRow>
        {
            new() { App = app, Offer = offer, Available = "7.1" },
            new() { App = new AppInfo { Name = "Altra applicazione" }, LookupFailed = PartialLookup },
            new()
            {
                App = advanced, Offer = new AppChange
                {
                    Before = advanced, Target = new PackageInfo { Id = advanced.PackageId }
                }
            }
        });
    }

    public Task<List<UpdateEvent>> UpdateHistoryAsync() => Task.FromResult(new List<UpdateEvent>
    {
        new() { Title = "Aggiornamento delle definizioni (KB2267602)" }, new() { Title = "Altro aggiornamento" }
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
    public Task<string> ExplainAsync(UpdateEvent item) => throw new NotSupportedException();
    public Task<List<string>> DiagnoseAsync() => throw new NotSupportedException();
    public Task SaveSettingsAsync(Settings settings) => throw new NotSupportedException();
    public Task ImportSettingsAsync(string path) => throw new NotSupportedException();
    public Task ExportSettingsAsync(string path) => throw new NotSupportedException();
    public Task SetPolicyAsync(AppInfo app, RuleAction action) => throw new NotSupportedException();
    public Task ExportReportAsync(string id, string directory, bool diagnostic) => throw new NotSupportedException();
}
