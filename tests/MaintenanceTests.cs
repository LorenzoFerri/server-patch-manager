using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using ServerPatch.Core;
using ServerPatch.Windows;

namespace ServerPatch.Tests;

internal static class MaintenanceTests
{
    public static async Task Run()
    {
        if (Environment.OSVersion.Platform == PlatformID.Win32NT)
        {
            using var user = WindowsIdentity.GetCurrent();
            if (!new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator))
            {
                Console.WriteLine("Maintenance integration checks require access to a protected test directory.");
                return;
            }
        }

        foreach (int build in new[] { 6002, 6003, 7601, 9200, 9600, 14393, 17763, 20348, 26100 })
        {
            await WindowsMaintenance(build);
            await OnlineMaintenance(build, scheduled: true);
        }
        await OnlineMaintenance(6002, scheduled: false);
        await OnlineMaintenance(20348, scheduled: false);
        await ImmediateApp();
        await BlockedApplications();
        await OnlineApproval();
        await OnlineInstallationGuards();
        await InspectOnly();
        await ChangedPolicy();
        await MixedRestart();
        await ModifiedPreview();
        await ReportFailure();
        await AdmissionAndCancellation();
        await MissedStart();
        await DownloadConsumesWindow();
        await CancelRestart();
        await RestartAndVerify();
        await BlockedRestart();
        await SessionAfterCoordination();
        await InstallerTimeout();
        await ServiceReadinessTimeout();
        await FailedVerification();
    }

    private static async Task WindowsMaintenance(int build)
    {
        await ImmediateWindows(build);
        using (var lab = new Lab { Build = build })
        {
            var waiting = await lab.RunToRestart();
            var requested = await lab.RequestRestart(waiting);
            var verified = await lab.Boot(requested);
            Check.Equal(build, verified.Baseline.Build, $"Preserve build {build} across workers");
            Check.True(verified.Phase == Phase.Completed && verified.Checked,
                $"Scheduled Windows maintenance on {build} verifies after boot");
            Check.True(lab.Installs == 1 && lab.Restarts == 1 && lab.ReadinessChecks == 1 && lab.Verifications == 1,
                $"Build {build} installs and restarts once, then verifies service readiness and update revision");
            Check.Equal(0, lab.Lookups, $"Windows maintenance never contacts application publishers on build {build}");
        }

        using (var lab = new Lab { Build = build })
        {
            var manager = lab.Manager();
            var preview = await manager.PreviewAsync(lab.Draft(scheduled: true));
            preview.BackupConfirmed = false;
            Check.Throws<InvalidOperationException>(() => manager.Submit(preview),
                $"Build {build} rejects changed approval");
            Check.True(lab.Registered == null && !lab.Store.History().Any(),
                $"Changed consent creates no task or job on {build}");

            var scheduled = await lab.Schedule();
            lab.Controller = true;
            lab.UtcNow = scheduled.StartUtc;
            var blocked = await lab.Manager().WorkerAsync("run", scheduled.Id);
            Check.True(blocked.Phase == Phase.Failed && lab.UpdateAttempts == 0,
                $"A role change after scheduling blocks installation on {build}");
        }

        using (var lab = new Lab { Build = build })
        {
            var waiting = await lab.RunToRestart();
            lab.Sessions = 1;
            lab.UtcNow = waiting.RestartUtc;
            var blocked = await lab.Manager().WorkerAsync("restart", waiting.Id);
            Check.True(blocked.Phase == Phase.ReviewRequired && lab.Restarts == 0,
                $"A new interactive session blocks restart on {build}");
        }
    }

    private static async Task OnlineMaintenance(int build, bool scheduled)
    {
        using var lab = new Lab { Build = build };
        var manager = lab.Manager();
        var draft = await lab.OnlineDraft(scheduled);
        var app = draft.Apps.Single();
        Check.True(app.Target.Source.StartsWith("https://www.7-zip.org/", StringComparison.Ordinal) &&
            app.Target.Hash == lab.OnlineHash, $"Preserve publisher URL and digest on build {build}");
        Check.Equal(build is 6002 or 6003 ? "x86" : "x64", app.Before.Architecture, "Preserve installed architecture");
        var inspection = await manager.PreviewAsync(draft, inspectOnly: true);
        Check.True(!inspection.Warnings.Any() && lab.AppInstalls == 0 && lab.UpdateAttempts == 0,
            "Inspect the selected updates without installing anything");
        var preview = await manager.PreviewAsync(draft);
        Check.True(lab.OnlineValidations > 0 && lab.OnlineDownloads == 0,
            "Validate the publisher target before authorization without downloading an installer");
        var accepted = manager.Submit(preview);
        if (scheduled)
        {
            lab.UtcNow = accepted.StartUtc;
            await lab.Manager().WorkerAsync("run", accepted.Id);
        }
        else await manager.Completion;

        var saved = lab.Store.Load(accepted.Id);
        Check.True(saved.Phase == Phase.Completed && saved.Checked && saved.Results.Count == 2,
            $"One approved plan installs both the application and Windows update on build {build}");
        Check.True(saved.Apps.Single().Target.CatalogVersion == app.Target.CatalogVersion &&
            saved.Results.Single(r => r.Id == app.Target.Id).Version == app.Target.Version,
            "Preserve the catalog version and verify the installed application version");
        Check.True(lab.OnlineDownloads == 1 && lab.AppInstalls == 1 && lab.PostInstallReads > 0 &&
            lab.Installs == 1 && lab.Verifications == 1, "Install each target once and verify both");
    }

    private static async Task OnlineApproval()
    {
        using var lab = new Lab { Build = 6002 };
        var manager = lab.Manager();
        var draft = await lab.OnlineDraft(scheduled: true);
        lab.OnlineHash = new string('D', 64);
        Check.Throws<InvalidOperationException>(() => manager.PreviewAsync(draft).GetAwaiter().GetResult(),
            "Manifest changes between discovery and approval invalidate the offer");
        var preview = await manager.PreviewAsync(await lab.OnlineDraft(scheduled: true));
        preview.Apps.Single().Target.Source = "https://example.invalid/changed.exe";
        Check.Throws<InvalidOperationException>(() => manager.Submit(preview),
            "Changing the installer URL after review invalidates approval");
        Check.True(lab.Registered == null && !lab.Store.History().Any(), "Rejected approval creates no tasks or jobs");

        var scheduled = manager.Submit(await manager.PreviewAsync(await lab.OnlineDraft(scheduled: true)));
        lab.OnlineHash = new string('E', 64);
        lab.UtcNow = scheduled.StartUtc;
        var failed = await lab.Manager().WorkerAsync("run", scheduled.Id);
        Check.True(failed.Phase == Phase.Failed && failed.Apps.Single().Target.Hash != lab.OnlineHash,
            "A scheduled worker rechecks pinned metadata before changing either target");
        Check.True(lab.OnlineDownloads == 0 && lab.UpdateAttempts == 0,
            "A changed manifest prevents both the publisher download and Windows installation");
    }

    private static async Task OnlineInstallationGuards()
    {
        using (var lab = new Lab { DownloadMinutes = 105 })
        {
            var manager = lab.Manager();
            var job = manager.Submit(await manager.PreviewAsync(await lab.OnlineDraft(scheduled: true)));
            lab.UtcNow = job.StartUtc;
            var failed = await lab.Manager().WorkerAsync("run", job.Id);
            Check.True(lab.OnlineDownloads == 1 && lab.AppInstalls == 0 && lab.UpdateAttempts == 0,
                "An online download that consumes the maintenance window cannot start an installer");
            Check.True(failed.Phase == Phase.Failed && failed.Results.Count == 0 && !failed.Checked,
                "Download alone cannot count as an installation or require recovery");
        }
        using (var lab = new Lab { StaleInventory = true })
        {
            var manager = lab.Manager();
            var job = manager.Submit(await manager.PreviewAsync(await lab.OnlineDraft()));
            await manager.Completion;
            var saved = lab.Store.Load(job.Id);
            Check.True(lab.AppInstalls == 1 && lab.PostInstallReads > 0 &&
                saved.Phase == Phase.ReviewRequired && !saved.Checked,
                "An installer success without the approved version in inventory requires review");
        }
    }

    private static async Task ImmediateWindows(int build)
    {
        using var lab = new Lab { Build = build };
        var manager = lab.Manager();
        var preview = await manager.PreviewAsync(lab.Draft());
        Check.Equal(0, lab.Installs, "Preview never starts Windows Update");
        var accepted = manager.Submit(preview);
        await manager.Completion;
        var job = lab.Store.Load(accepted.Id);
        Check.Equal(Phase.Completed, job.Phase, "Windows-only maintenance completes independently");
        Check.True(job.Checked && job.Percent == 100, "Complete only after checking the installed revision");
        Check.True(job.Results.Any(r => r.Success && r.Id == lab.Patch.Id), "Persist the successful update");
        Check.Equal(1, lab.Installs, "Install once");
        Check.Equal(1, lab.Verifications, "Verify once");
        Check.True(lab.Lookups == 0 && lab.OnlineValidations == 0 && lab.OnlineDownloads == 0,
            "A Windows-only job does not request application updates");
        Check.True(lab.Registered == null && lab.Restarts == 0, "Immediate maintenance creates no tasks or restarts");
    }

    private static async Task ModifiedPreview()
    {
        using var lab = new Lab();
        var manager = lab.Manager();
        var preview = await manager.PreviewAsync(lab.Draft());
        preview.Updates.Single().Title = "Changed after preview";
        Check.Throws<InvalidOperationException>(() => manager.Submit(preview), "A changed preview requires fresh approval");
        Check.Equal(0, lab.Installs, "A modified preview has no installation side effects");
    }

    private static async Task ImmediateApp()
    {
        using var lab = new Lab();
        var manager = lab.Manager();
        var draft = await lab.OnlineDraft(advanced: true);
        draft.Updates.Clear();
        var change = draft.Apps.Single();
        Check.True(change.Before.Advanced, "Discovery recognizes a publisher update requiring extra consent");
        Check.Throws<InvalidOperationException>(() => manager.PreviewAsync(draft).GetAwaiter().GetResult(),
            "Advanced apps require explicit consent");
        Check.Equal(0, lab.OnlineValidations, "Check consent before publisher validation");
        draft.AdvancedApproved = true;
        var accepted = manager.Submit(await manager.PreviewAsync(draft));
        await manager.Completion;
        var saved = lab.Store.Load(accepted.Id);
        Check.True(saved.Phase == Phase.Completed && saved.Checked && saved.Percent == 100,
            "Verify the installed application against the approved publisher version");
        Check.True(lab.AppInstalls == 1 && lab.PostInstallReads > 0, "Apply once and check the resulting inventory");
        Check.Equal(change.Target.Version, saved.Results.Single().Version, "Persist the approved app version");
        Check.True(lab.UpdateValidations == 0 && lab.UpdateAttempts == 0 && lab.Verifications == 0,
            "Application maintenance neither validates nor installs Windows updates");
    }

    private static async Task InspectOnly()
    {
        using var lab = new Lab();
        var manager = lab.Manager();
        var draft = await lab.OnlineDraft();
        draft.BackupConfirmed = false;
        var preview = await manager.PreviewAsync(draft, inspectOnly: true);
        Check.True(preview.Warnings.Any() && preview.Apps.Count == 1, "Preview shows unapproved items and warnings");
        Check.True(lab.OnlineValidations == 0 && lab.OnlineDownloads == 0 && lab.AppInstalls == 0, "Inspection never invokes an installer");
        Check.Throws<InvalidOperationException>(() => manager.Submit(preview), "Inspection grants no approval");
        draft.BackupConfirmed = true;
        var valid = await manager.PreviewAsync(draft, inspectOnly: true);
        Check.Throws<InvalidOperationException>(() => manager.Submit(valid), "Even a valid read-only preview cannot run");
        Check.True(!lab.Store.History().Any(), "Inspection never creates a maintenance record");
    }

    private static async Task BlockedApplications()
    {
        using var lab = new Lab();
        var manager = lab.Manager();
        var draft = await lab.OnlineDraft();
        draft.Updates.Clear();
        var change = draft.Apps.Single();
        draft.Apps.Add(change);
        Check.Throws<InvalidOperationException>(() => manager.PreviewAsync(draft).GetAwaiter().GetResult(),
            "The same installer cannot be authorized twice");
        draft.Apps.RemoveAt(1);
        change.Before.LocalOnly = true;
        Check.Throws<InvalidOperationException>(() => manager.PreviewAsync(draft).GetAwaiter().GetResult(),
            "Inventory-only products cannot be installed even in a dedicated immediate session");
        change.Before.LocalOnly = false;
        change.Target.Source = @"C:\Temp\installer.exe";
        Check.Throws<InvalidOperationException>(() => manager.PreviewAsync(draft).GetAwaiter().GetResult(),
            "Publisher downloads require an HTTPS URL");
        Check.True(lab.OnlineValidations == 0 && lab.OnlineDownloads == 0 && !lab.Store.History().Any(),
            "Rejected targets never reach the publisher adapter or journal");
    }

    private static async Task ChangedPolicy()
    {
        using var lab = new Lab();
        var manager = lab.Manager();
        var draft = await lab.OnlineDraft(scheduled: true);
        var scheduled = manager.Submit(await manager.PreviewAsync(draft));
        var settings = lab.Store.ReadSettings();
        settings.Exclusions.Add(draft.Apps.Single().Before.ProductId);
        lab.Store.SaveSettings(settings);
        lab.UtcNow = scheduled.StartUtc;
        var saved = await lab.Manager().WorkerAsync("run", scheduled.Id);
        Check.Equal(Phase.Failed, saved.Phase, "The worker checks current exclusions before installation");
        Check.True(lab.OnlineDownloads == 0 && lab.UpdateAttempts == 0 && saved.Results.Count == 0,
            "A newly excluded product stops the entire mixed plan before any downloads");
    }

    private static async Task MixedRestart()
    {
        using var lab = new Lab { AppRestart = true };
        var manager = lab.Manager();
        var draft = await lab.OnlineDraft(scheduled: true);
        draft.RestartUtc = lab.UtcNow + 60 * Timing.Minute;
        var scheduled = manager.Submit(await manager.PreviewAsync(draft));
        lab.UtcNow = scheduled.StartUtc;
        var waiting = await lab.Manager().WorkerAsync("run", scheduled.Id);
        Check.True(waiting.Phase == Phase.WaitingRestart && waiting.RestartNeeded,
            "An application restart can be required independently of Windows Update");
        Check.True(lab.AppInstalls == 1 && waiting.Results.Single().Code == "3010",
            "Only the application installer has run");
        Check.True(lab.UpdateValidations > 0 && lab.UpdateAttempts == 0,
            "Check the entire selection before changes but defer Windows installation after a restart request");
        var saved = await lab.Boot(await lab.RequestRestart(waiting));
        Check.True(saved.Phase == Phase.Warnings && !saved.Checked && saved.Percent != 100,
            "Verification reports the partial plan and cannot present full success");
        Check.True(lab.PostInstallReads > 0 && lab.UpdateAttempts == 0 && lab.Verifications == 0,
            "Boot verifies only the application and never resumes skipped Windows updates");
    }

    private static async Task ReportFailure()
    {
        using var lab = new Lab { ReportUnavailable = true };
        var manager = lab.Manager();
        var job = manager.Submit(await manager.PreviewAsync(lab.Draft()));
        await manager.Completion;
        var saved = lab.Store.Load(job.Id);
        Check.Equal(Phase.Warnings, saved.Phase, "Report failure preserves the installation outcome");
        Check.True(saved.Warnings.Count > 0 && saved.Results.Any(r => r.Success), "Report failure is visible in the journal");
        Check.True(!lab.Store.History().Any(j => Safety.Active(j.Phase)), "A report failure must not strand the job");
    }

    private static async Task AdmissionAndCancellation()
    {
        using var lab = new Lab();
        var first = lab.Manager();
        var second = lab.Manager();
        var a = await first.PreviewAsync(lab.Draft(scheduled: true));
        var b = await second.PreviewAsync(lab.Draft(scheduled: true));
        var scheduled = first.Submit(a);
        Check.Equal(Phase.Scheduled, lab.Store.Load(scheduled.Id).Phase, "A scheduled plan survives process exit");
        Check.Throws<InvalidOperationException>(() => second.Submit(b), "A second process cannot admit a concurrent plan");
        Check.Equal(1, lab.Store.History().Count(j => Safety.Active(j.Phase)), "Only one job was admitted");
        lab.Manager().Cancel(scheduled.Id);
        Check.Equal(Phase.Cancelled, lab.Store.Load(scheduled.Id).Phase, "Cancellation is durable");
        Check.True(lab.Removed && lab.Installs == 0, "Cancellation removes tasks without installing");
    }

    private static async Task MissedStart()
    {
        using var lab = new Lab();
        var job = await lab.Schedule();
        lab.UtcNow = job.StartUtc + job.GraceMinutes * Timing.Minute;
        await lab.Manager().WorkerAsync("run", job.Id);
        Check.Equal(0, lab.Installs, "The grace interval excludes its upper boundary");
        Check.True(!Safety.Active(lab.Store.Load(job.Id).Phase), "A missed worker leaves no active job");
    }

    private static async Task DownloadConsumesWindow()
    {
        using var lab = new Lab { DownloadMinutes = 105 };
        var job = await lab.Schedule();
        lab.UtcNow = job.StartUtc;
        await lab.Manager().WorkerAsync("run", job.Id);
        var saved = lab.Store.Load(job.Id);
        Check.Equal(0, lab.Installs, "Recheck the installation margin after the download");
        Check.Equal(Phase.Failed, saved.Phase, "An expired download stops before changing the system");
        Check.True(saved.Results.Count == 0 && !saved.Checked, "A download cannot count as an installation");
    }

    private static async Task CancelRestart()
    {
        using var lab = new Lab();
        var waiting = await lab.RunToRestart();
        lab.Manager().Cancel(waiting.Id);
        var job = lab.Store.Load(waiting.Id);
        Check.True(!Safety.Active(job.Phase) && job.RestartNeeded, "Cancelling the restart leaves a manual restart pending");
        Check.True(lab.Installs == 1 && lab.Restarts == 0 && lab.Removed, "Cancelling never repeats installation");
    }

    private static async Task RestartAndVerify()
    {
        using var lab = new Lab { Controller = true };
        var waiting = await lab.RunToRestart();
        var requested = await lab.RequestRestart(waiting);
        Check.True(lab.LockCheckpoint?.Phase == Phase.RestartRequested && lab.LockCheckpoint.DomainLockHeld,
            "A crash during the final host check cannot leave a cancellable plan holding the PDC lock");
        Check.True(requested.DomainLockHeld && lab.LockOwner == requested.Id, "Keep the controller lock through reboot");
        Check.Equal(1, lab.Restarts, "One authorized restart requested");
        var job = await lab.Boot(requested);
        Check.True(job.Phase == Phase.Completed && job.Checked, "A new boot and healthy checks complete the plan");
        Check.True(!job.DomainLockHeld && lab.LockOwner == null, "Release the controller lock only after verification");
        Check.True(lab.ReadinessChecks == 1 && lab.Verifications == 1, "Wait for services and confirm the installed revision");
        Check.True(lab.Installs == 1 && lab.Restarts == 1, "Boot verification does not install or restart");
    }

    private static async Task BlockedRestart()
    {
        using var lab = new Lab { Controller = true };
        var waiting = await lab.RunToRestart();
        lab.Sessions = 1;
        lab.UtcNow = waiting.RestartUtc;
        await lab.Manager().WorkerAsync("restart", waiting.Id);
        var blocked = lab.Store.Load(waiting.Id);
        Check.Equal(0, lab.Restarts, "A new active user blocks the scheduled restart");
        Check.True(blocked.RestartNeeded && !blocked.DomainLockHeld && lab.LockOwner == null,
            "A blocked restart leaves no shared lock");
    }

    private static async Task SessionAfterCoordination()
    {
        using var lab = new Lab { Controller = true, SignInOnLock = true };
        var waiting = await lab.RunToRestart();
        lab.UtcNow = waiting.RestartUtc;
        await lab.Manager().WorkerAsync("restart", waiting.Id);
        var saved = lab.Store.Load(waiting.Id);
        Check.True(lab.Sessions == 1 && lab.Restarts == 0, "Recheck users after PDC coordination");
        Check.True(!saved.DomainLockHeld || saved.Phase == Phase.ReviewRequired,
            "A retained controller lock must be recoverable");
    }

    private static async Task InstallerTimeout()
    {
        using var lab = new Lab { Timeout = true };
        var manager = lab.Manager();
        var job = manager.Submit(await manager.PreviewAsync(lab.Draft()));
        await manager.Completion;
        var saved = lab.Store.Load(job.Id);
        Check.Equal(Phase.ReviewRequired, saved.Phase, "Unknown installation outcome requires review");
        Check.True(!saved.Checked && saved.Percent != 100, "No false success after a Windows Update timeout");
        Check.True(lab.Installs == 1 && lab.Restarts == 0, "A timeout triggers neither retry nor restart");
    }

    private static async Task ServiceReadinessTimeout()
    {
        using var lab = new Lab { Controller = true, ServicesUnavailable = true };
        var requested = await lab.RequestRestart(await lab.RunToRestart());
        var failed = await lab.Boot(requested);
        Check.Equal(Phase.ReviewRequired, failed.Phase, "A service timeout requires explicit review");
        Check.True(failed.DomainLockHeld && lab.LockOwner == failed.Id, "Other controllers must remain blocked");
        Check.Equal(0, lab.Verifications, "Do not verify updates before dependent services are ready");
        lab.ServicesUnavailable = false;
        lab.Manager().Recover(failed.Id);
        Check.True(lab.LockOwner == null && lab.ReadinessChecks == 2, "Recovery rechecks services before releasing");
    }

    private static async Task FailedVerification()
    {
        using var lab = new Lab { Controller = true };
        var requested = await lab.RequestRestart(await lab.RunToRestart());
        lab.MissingRevision = true;
        var failed = await lab.Boot(requested);
        Check.Equal(Phase.ReviewRequired, failed.Phase, "Missing update after controller restart requires review");
        Check.True(failed.DomainLockHeld && lab.LockOwner == failed.Id, "A failed verification preserves the PDC lock");
        lab.UtcNow = failed.EndUtc + Timing.Minute;
        lab.MissingRevision = false;
        lab.Manager().Recover(failed.Id);
        var recovered = lab.Store.Load(failed.Id);
        Check.True(!recovered.DomainLockHeld && lab.LockOwner == null, "Explicit recovery releases the checked owner");
        Check.True(!Safety.Active(recovered.Phase) && lab.Installs == 1 && lab.Restarts == 1,
            "Recovery records the uncertain outcome without repeating maintenance");
    }

    // Each worker gets a fresh coordinator. The files, simulated clock and platform state survive.
    internal sealed class Lab : IDisposable, IClock, IHost, IReadiness, IScheduler, IReports,
        IUpdates, IInventory, IOnlineUpdates
    {
        public long UtcNow { get; set; } = new DateTime(2025, 2, 3, 10, 0, 0, DateTimeKind.Utc).Ticks;
        public FileStore Store { get; } = new(Path.Combine(Path.GetTempPath(), "maintenance-" + Guid.NewGuid().ToString("N")));
        public readonly Patch Patch = new()
        {
            Id = "4aa8f311-46ab-4e07-97c0-93e26ed07056", Revision = 8,
            Title = "System update", Category = "Security", Allowed = true
        };
        public bool Controller, ReportUnavailable, Timeout, MissingRevision, Removed, ServicesUnavailable, SignInOnLock;
        public int Sessions, Installs, Restarts, ReadinessChecks, Verifications, DownloadMinutes;
        public int UpdateAttempts, UpdateValidations, AppInstalls, PostInstallReads;
        public int Lookups, OnlineValidations, OnlineDownloads;
        public string OnlineHash = new string('A', 64);
        public bool StaleInventory;
        private string onlineArch;
        public int Build = 20348;
        public bool AppRestart;
        private bool git;
        private string installedVersion;
        public string Registered, LockOwner;
        public Job LockCheckpoint;
        private bool restart, rebooted;
        private long restartTask;

        public void Dispose() => Directory.Delete(Store.Root, true);
        public Maintenance Manager() => new(store: Store, clock: this, host: this, readiness: this,
            scheduler: this, updates: this, inventory: this,
            journal: new JobJournal(Store, this, this), installer: this);

        public Job Draft(bool scheduled = false) => new()
        {
            Deferred = scheduled,
            StartUtc = scheduled ? UtcNow + 5 * Timing.Minute : 0,
            EndUtc = scheduled ? UtcNow + 120 * Timing.Minute : 0,
            RestartUtc = restart ? UtcNow + 60 * Timing.Minute : 0,
            AllowDomainRestart = Controller,
            CoordinateDomain = Controller,
            BackupConfirmed = true,
            Updates = { Patch }
        };

        public async Task<Job> Schedule()
        {
            var manager = Manager();
            return manager.Submit(await manager.PreviewAsync(Draft(scheduled: true)));
        }

        public async Task<Job> RunToRestart()
        {
            restart = true;
            var job = await Schedule();
            UtcNow = job.StartUtc;
            await Manager().WorkerAsync("run", job.Id);
            var waiting = Store.Load(job.Id);
            Check.Equal(Phase.WaitingRestart, waiting.Phase, "Installation hands the restart to the scheduler");
            Check.Equal(waiting.RestartUtc, restartTask, "Schedule the approved minute");
            return waiting;
        }

        public async Task<Job> RequestRestart(Job waiting)
        {
            UtcNow = waiting.RestartUtc;
            await Manager().WorkerAsync("restart", waiting.Id);
            var saved = Store.Load(waiting.Id);
            Check.Equal(Phase.RestartRequested, saved.Phase, "Persist the restart request");
            return saved;
        }

        public async Task<Job> Boot(Job job)
        {
            rebooted = true;
            UtcNow += 2 * Timing.Minute;
            await Manager().WorkerAsync("boot", job.Id);
            return Store.Load(job.Id);
        }

        public HostSnapshot Inspect()
        {
            if (LockOwner != null && Restarts == 0) LockCheckpoint ??= Store.Load(LockOwner);
            return Snapshot();
        }

        private HostSnapshot Snapshot() => new()
        {
            Host = "node", Server = true, Admin = true, OS = "Windows Server", Build = this.Build,
            Role = Controller ? 4 : 3, HyperV = false, FreeBytes = 48L << 30, Zone = "UTC",
            Source = "9482f4b4-e343-43b6-b170-9a65bc822c77",
            OperatorSid = "S-1-5-21-100-200-300-1001",
            BootId = rebooted ? "2025-02-03T11:01:00.0000000Z" : "2025-01-01T09:00:00.0000000Z",
            PendingRestart = restart && Installs > 0 && !rebooted, ActiveSessions = Sessions,
            Domain = Controller ? "unit.example" : "", DomainControllers = Controller ? 2 : 0,
            Pdc = Controller ? "peer.unit.example" : "", Partner = Controller ? "peer.unit.example" : "",
            DomainHealthy = Controller,
            RunningServices = Controller ? new() { "NTDS", "Netlogon", "DFSR", "DNS" } : new() { "LanmanServer" },
            Shares = Controller ? new() { "SYSVOL", "NETLOGON" } : new()
        };

        public void AcquireDomainLock(Job job)
        {
            if (LockOwner != null) throw new IOException("Another plan holds the domain lock.");
            LockOwner = job.Id;
            if (SignInOnLock) Sessions++;
        }

        public void ReleaseDomainLock(Job job)
        {
            if (LockOwner != job.Id) throw new InvalidOperationException("Wrong lock owner.");
            LockOwner = null;
        }

        public void WaitForServices(Job job)
        {
            ReadinessChecks++;
            if (ServicesUnavailable) throw new TimeoutException("Netlogon is unavailable.");
        }

        public void Register(Job job)
        {
            Registered = job.Id;
            job.EngineHash = new string('A', 64);
        }
        public void ScheduleRestart(Job job) => restartTask = job.RestartUtc;
        public void Remove(Job job, bool keepShow) => Removed = true;
        public bool IsRunning(Job job) => false;
        public void ValidateWorker(Job job, string mode)
        {
            if (job.Id != Registered || mode is not ("run" or "restart" or "boot"))
                throw new InvalidOperationException("Unexpected worker.");
        }
        public void Restart()
        {
            if (Controller && LockOwner != Registered) throw new InvalidOperationException("Missing coordination.");
            Restarts++;
        }

        public string Write(Job job) => ReportUnavailable ? throw new IOException("Report unavailable.") :
            Path.Combine(Store.Root, "report.html");
        public void Export(Job job, string directory, bool diagnostic) => throw new NotSupportedException();

        public List<Patch> Scan() => new() { Patch };
        public List<UpdateEvent> History() => throw new NotSupportedException();
        public List<string> Diagnose() => throw new NotSupportedException();
        public void Validate(List<Patch> patches)
        {
            UpdateValidations++;
            if (patches.Single().Id != Patch.Id || patches.Single().Revision != Patch.Revision)
                throw new InvalidOperationException("Unexpected patch.");
        }

        public async Task InstallAsync(List<Patch> patches, Action<ProgressEvent> progress, Action<ItemResult> result,
            Action beforeInstall)
        {
            UpdateAttempts++;
            Validate(patches);
            progress(new ProgressEvent { Stage = "Download", Percent = 100 });
            await Task.Yield();
            UtcNow += DownloadMinutes * Timing.Minute;
            beforeInstall();
            progress(new ProgressEvent { Stage = "Install", Percent = 25 });
            Installs++;
            result(Outcome(!Timeout, restart));
            if (Timeout) throw new TimeoutException("Unconfirmed installer.");
        }

        public List<ItemResult> Verify(List<Patch> patches)
        {
            Validate(patches);
            Verifications++;
            return new() { Outcome(!MissingRevision, false) };
        }

        private ItemResult Outcome(bool success, bool needsRestart) => new()
        {
            Id = Patch.Id, Name = Patch.Title, Version = Patch.Revision.ToString(CultureInfo.InvariantCulture),
            Success = success, Restart = needsRestart, RequiredReview = !success,
            Message = success ? "Confirmed." : "Unconfirmed."
        };

        public List<AppInfo> Read()
        {
            if (onlineArch == null) return new();
            if (AppInstalls > 0) PostInstallReads++;
            var item = new AppInfo
            {
                Key = $"HKLM:{onlineArch}:" + (git ? "Git" : "7-Zip"),
                Name = git ? "Git" : "7-Zip",
                Publisher = git ? "The Git Development Community" : "Igor Pavlov",
                Architecture = onlineArch, Version = installedVersion, Installer = "exe"
            };
            Products.Identify(item, Products.Catalog().ToDictionary(a => a.Key), _ => new InstalledImage(onlineArch));
            return new() { item };
        }

        public async Task<Job> OnlineDraft(bool scheduled = false, bool advanced = false)
        {
            git = advanced;
            onlineArch = Build is 6002 or 6003 ? "x86" : "x64";
            installedVersion = git ? "2.45.1" : "24.09";
            var catalog = new ApplicationCatalog(this, this);
            var row = (await catalog.DiscoverAsync(Store.ReadSettings(), null, CancellationToken.None)).Single();
            var draft = Draft(scheduled);
            draft.Apps.Add(row.Offer ?? throw new InvalidOperationException(row.Status));
            return draft;
        }

        public bool Supports(AppInfo variant) => variant.ProductId is "7zip" or "git";

        public Task<PackageInfo> FindAsync(AppInfo app, CancellationToken token)
        {
            Lookups++;
            string version = git ? "2.46.0" : "25.01";
            return Task.FromResult(new PackageInfo
            {
                Id = app.PackageId, Version = version, CatalogVersion = version, Hash = OnlineHash,
                FileName = "installer.exe",
                Source = git ? "https://github.com/git-for-windows/git/releases/download/v2.46.0.windows.1/Git-2.46.0-64-bit.exe"
                    : "https://www.7-zip.org/a/7z2501" + (onlineArch == "x64" ? "-x64" : "") + ".exe"
            });
        }

        public async Task ValidateAsync(AppChange change, CancellationToken token)
        {
            OnlineValidations++;
            var expected = await FindAsync(change.Before, token);
            if (expected.Hash != change.Target.Hash || expected.Source != change.Target.Source ||
                expected.CatalogVersion != change.Target.CatalogVersion || installedVersion != change.Before.Version)
                throw new InvalidOperationException("The online target or inventory changed.");
        }

        public Task<ItemResult> ApplyAsync(AppChange change, Action<ProgressEvent> progress, Action beforeInstall)
        {
            OnlineDownloads++;
            progress(new ProgressEvent { Stage = "Download", Message = change.Target.Id });
            UtcNow += DownloadMinutes * Timing.Minute;
            beforeInstall();
            AppInstalls++;
            if (!StaleInventory) installedVersion = change.Target.Version;
            return Task.FromResult(new ItemResult
            {
                Id = change.Target.Id, Name = change.Before.Name, Version = change.Target.Version,
                Success = true, Restart = AppRestart, Code = AppRestart ? "3010" : "0"
            });
        }
    }
}
