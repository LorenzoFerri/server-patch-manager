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

        await ImmediateWindows();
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

    private static async Task ImmediateWindows()
    {
        using var lab = new Lab();
        var manager = lab.Manager();
        var preview = await manager.PreviewAsync(lab.Draft());
        Check.Equal(0, lab.Installs, "Preview never starts Windows Update");
        var accepted = manager.Submit(preview);
        await manager.Completion;
        var job = lab.Store.Load(accepted.Id);
        Check.Equal(Phase.Completed, job.Phase, "Windows-only maintenance completes without a package source");
        Check.True(job.Checked && job.Percent == 100, "Complete only after checking the installed revision");
        Check.True(job.Results.Any(r => r.Success && r.Id == lab.Patch.Id), "Persist the successful update");
        Check.Equal(1, lab.Installs, "Install once");
        Check.Equal(1, lab.Verifications, "Verify once");
        Check.Equal(0, lab.PackageCalls, "No Chocolatey or feed access for a Windows-only job");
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
            "Recovery archives the uncertain outcome without repeating maintenance");
    }

    // Each worker gets a fresh coordinator. The files, simulated clock and platform state survive.
    private sealed class Lab : IDisposable, IClock, IHost, IReadiness, IScheduler, IReports,
        IUpdates, IPackages, IFeed, IInventory
    {
        public long UtcNow { get; set; } = new DateTime(2025, 2, 3, 10, 0, 0, DateTimeKind.Utc).Ticks;
        public FileStore Store { get; } = new(Path.Combine(Path.GetTempPath(), "maintenance-" + Guid.NewGuid().ToString("N")));
        public readonly Patch Patch = new()
        {
            Id = "4aa8f311-46ab-4e07-97c0-93e26ed07056", Revision = 8,
            Title = "System update", Category = "Security", Allowed = true
        };
        public bool Controller, ReportUnavailable, Timeout, MissingRevision, Removed, ServicesUnavailable, SignInOnLock;
        public int Sessions, Installs, Restarts, ReadinessChecks, Verifications, PackageCalls, DownloadMinutes;
        public string Registered, LockOwner;
        public Job LockCheckpoint;
        private bool restart, rebooted;
        private long restartTask;

        public void Dispose() => Directory.Delete(Store.Root, true);
        public Maintenance Manager() => new(store: Store, clock: this, host: this, readiness: this,
            scheduler: this, packages: this, updates: this, feed: this, inventory: this,
            journal: new JobJournal(Store, this, this));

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
            Host = "node", Server = true, Admin = true, OS = "Windows Server 2022", Build = 20348,
            Role = Controller ? 4 : 3, FreeBytes = 48L << 30, Zone = "UTC",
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
            if (patches.Single().Id != Patch.Id || patches.Single().Revision != Patch.Revision)
                throw new InvalidOperationException("Unexpected patch.");
        }

        public async Task InstallAsync(List<Patch> patches, Action<ProgressEvent> progress, Action<ItemResult> result,
            Action beforeInstall)
        {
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

        public List<AppInfo> Read() => new();
        private Exception UnexpectedPackage()
        {
            PackageCalls++;
            return new InvalidOperationException("No application packages are selected.");
        }
        public FeedSnapshot Current(string cachePath) => throw UnexpectedPackage();
        public Task<FeedSnapshot> ExecuteAsync(FeedRequest request, Settings settings, List<AppInfo> apps,
            Action<ProgressEvent> progress, CancellationToken token) => throw UnexpectedPackage();
        public Task<List<PackageInfo>> ListAsync(string source, bool installed, string query, CancellationToken token) =>
            throw UnexpectedPackage();
        public Task ValidateAsync(AppChange change, string source, CancellationToken token) => throw UnexpectedPackage();
        public Task<ItemResult> ApplyAsync(AppChange change, string source, Action<ProgressEvent> progress) =>
            throw UnexpectedPackage();
    }
}
