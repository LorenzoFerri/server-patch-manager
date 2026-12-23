using System;
using System.Security.Principal;
using System.Threading.Tasks;
using ServerPatch.Core;
using ServerPatch.Windows;
using Lab = ServerPatch.Tests.MaintenanceTests.Lab;

namespace ServerPatch.Tests;

internal static class CompatibilityTests
{
    public static async Task Run()
    {
        // ProductType and DomainRole are WMI numbers. Localized captions are display data.
        Profile("2008 RTM", 6001, 3, 2, false);
        Profile("2008 SP2", 6002, 3, 2, true);
        Profile("2008 SP2 rollup", 6003, 3, 3, true);
        Profile("2008 R2 RTM", 7600, 3, 3, false);
        Profile("2008 R2 SP1", 7601, 2, 4, true);
        Profile("2012", 9200, 3, 3, true);
        Profile("2012 R2", 9600, 2, 5, true);
        Profile("2016", 14393, 3, 2, true);
        Profile("2019", 17763, 2, 4, true);
        Profile("2022", 20348, 3, 3, true);
        Profile("2025", 26100, 2, 5, true);
        Profile("unapproved build", 25398, 3, 3, false);
        Profile("client sharing a server build", 26100, 1, 1, false);

        PackageRequirements();
        ItalianLabels();

        // Lab's on-disk journal requires a private directory accessible to administrators.
        if (Environment.OSVersion.Platform == PlatformID.Win32NT)
        {
            using var user = WindowsIdentity.GetCurrent();
            if (!new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator))
            {
                Console.WriteLine("Dispatcher checks require access to a protected test directory.");
                return;
            }
        }
        await MissingCapability();
    }

    private static void ItalianLabels()
    {
        foreach (Phase phase in Enum.GetValues(typeof(Phase)))
            Check.True(DisplayText.PhaseName(phase) != DisplayText.PhaseName((Phase)(-1)),
                "Missing Italian session label for " + phase);
        foreach (PackageAction action in Enum.GetValues(typeof(PackageAction)))
            Check.True(DisplayText.ActionName(action) != DisplayText.ActionName((PackageAction)(-1)),
                "Missing Italian package action for " + action);
        Check.Equal("Installazione", DisplayText.Operation("Install"), "Translated Windows Update operation");
        Check.Equal("Completata con errori", DisplayText.Result("Succeeded with errors"),
            "A partial Windows Update success remains distinguishable");
        Check.Equal("0x80248014", DisplayText.Result("0x80248014"), "Preserve technical codes");
        Check.Equal("Sì", DisplayText.YesNo(true), "Italian affirmative independent of regional format");
    }

    private static void Profile(string release, int build, uint productType, int role, bool eligible)
    {
        Check.True(WindowsHost.RoleMatches(productType, role), release + " WMI role");
        foreach (var caption in new[] { $"Windows Server {release} Standard",
            $"Windows Server {release} Édition Standard", $"Windows Server {release} 標準版" })
        {
            var host = new HostSnapshot
            {
                Host = "NODE", Admin = true, Server = productType is 2 or 3, OS = caption,
                Build = build, Role = role, FreeBytes = 50L << 30, Zone = "UTC",
                BootId = "2025-02-01T10:00:00.0000000Z", Source = "9482f4b4-e343-43b6-b170-9a65bc822c77",
                Domain = "unit.example", DomainHealthy = true, DomainControllers = 2,
                Pdc = role == 5 ? "node.unit.example" : "peer.unit.example", Partner = "peer.unit.example"
            };
            var job = JobJournal.Create(host);
            job.Deferred = job.AllowDomainRestart = true;
            job.RestartUtc = new DateTime(2025, 2, 2, 12, 0, 0, DateTimeKind.Utc).Ticks;
            if (build is 6002 or 6003 or 7601)
                WindowsHost.CheckLegacyInstallation(host, 0x07);
            else WindowsHost.CheckInstallation(host, "Server");
            Check.Equal(0, host.Issues.Count, caption + " full installation");

            void Reject(string reason)
            {
                Check.Throws<InvalidOperationException>(() => Safety.CheckHost(job, host), caption + " install " + reason);
                job.RestartNeeded = host.PendingRestart = true;
                Check.Throws<InvalidOperationException>(() => Safety.CheckHost(job, host, true), caption + " restart " + reason);
                job.RestartNeeded = host.PendingRestart = false;
            }

            if (!eligible)
            {
                Reject("unsupported OS");
                continue;
            }

            Safety.CheckHost(job, host);
            job.RestartNeeded = host.PendingRestart = true;
            Safety.CheckHost(job, host, true);
            job.RestartNeeded = host.PendingRestart = false;
            if (build is 6002 or 6003)
            {
                host.HyperV = job.AllowHyperV = job.AllowHyperVRestart = true;
                Reject("unknown secondary VM operation state on 2008 SP2");
                host.HyperV = job.AllowHyperV = job.AllowHyperVRestart = false;
            }
            host.Cluster = true;
            Reject("cluster");
            host.Cluster = false;
            host.Admin = false;
            Reject("unelevated");
            host.Admin = true;
            foreach (var installation in new[] { "Server Core", "Nano Server", null })
            {
                WindowsHost.CheckInstallation(host, installation);
                Reject(installation ?? "missing InstallationType");
                host.Issues.Clear();
            }

            // Missing restart-only providers must never masquerade as an idle host.
            host.OpenFiles = -1;
            Safety.CheckHost(job, host);
            job.RestartNeeded = host.PendingRestart = true;
            Check.Throws<InvalidOperationException>(() => Safety.CheckHost(job, host, true), caption + " missing SMB");
            host.OpenFiles = 0;
            host.ActiveSessions = host.DisconnectedRdp = -1;
            Check.Throws<InvalidOperationException>(() => Safety.CheckHost(job, host, true), caption + " missing WTS");
        }
    }

    private static void PackageRequirements()
    {
        foreach (int build in new[] { 6002, 6003 })
            Check.Equal(ServerCapabilities.FrameworkLimit, ServerCapabilities.PackageIssue(build, 528040, 5, true),
                "Classic 2008 cannot support the Chocolatey 2 runtime");
        foreach (int build in new[] { 7601, 9200, 9600, 14393, 17763, 20348, 26100 })
        {
            Check.True(ServerCapabilities.PackageIssue(build, 461814, 5, true).Length > 0, "No .NET 4.8");
            Check.True(ServerCapabilities.PackageIssue(build, 528040, 1, true).Length > 0, "Old PowerShell");
            Check.True(ServerCapabilities.PackageIssue(build, 528040, 5, false).Length > 0, "No Chocolatey");
            foreach (int ps in new[] { 2, 3, 4, 5 })
                Check.Equal("", ServerCapabilities.PackageIssue(build, 528040, ps, true),
                    "Supported prerequisites still require a successful CLI check");
        }
    }

    private sealed class IncompleteHost : IHost
    {
        private readonly Lab lab;
        public IncompleteHost(Lab lab) => this.lab = lab;
        public bool Available;
        public HostSnapshot Inspect()
        {
            var host = lab.Inspect();
            if (lab.Restarts > 0)
            {
                host.BootId = "2025-02-03T11:01:00.0000000Z";
                host.PendingRestart = false;
            }
            if (!Available)
                WindowsHost.Probe(host.Issues, "Windows Update Agent", () => throw new InvalidOperationException("無効なクラス"));
            return host;
        }
        public void AcquireDomainLock(Job job) => lab.AcquireDomainLock(job);
        public void ReleaseDomainLock(Job job) => lab.ReleaseDomainLock(job);
    }

    private static Maintenance Dispatcher(Lab lab, IncompleteHost host) =>
        new(lab.Store, lab, host, lab, lab, lab, lab, lab, lab, new JobJournal(lab.Store, lab, lab), lab);

    private static async Task MissingCapability()
    {
        using (var lab = new Lab())
        {
            var host = new IncompleteHost(lab);
            var manager = Dispatcher(lab, host);
            Check.Throws<InvalidOperationException>(() => manager.PreviewAsync(lab.Draft()).GetAwaiter().GetResult(),
                "Missing update agent blocks approval");
            Check.Equal(0, lab.UpdateValidations, "No calls to the missing update agent");
            host.Available = true;
            var approved = await manager.PreviewAsync(lab.Draft(true));
            host.Available = false;
            Check.Throws<InvalidOperationException>(() => manager.Submit(approved), "Inspection failed after preview");
            Check.True(lab.Registered == null, "No worker registered after failed inspection");

            var scheduled = await lab.Schedule();
            lab.UtcNow = scheduled.StartUtc;
            var failed = await manager.WorkerAsync("run", scheduled.Id);
            Check.Equal(Phase.Failed, failed.Phase, "Scheduled worker repeats inspection");
            Check.Equal(0, lab.UpdateAttempts, "Missing provider blocks installation");
        }
        using (var lab = new Lab())
        {
            var waiting = await lab.RunToRestart();
            lab.UtcNow = waiting.RestartUtc;
            var blocked = await Dispatcher(lab, new IncompleteHost(lab)).WorkerAsync("restart", waiting.Id);
            Check.Equal(Phase.ReviewRequired, blocked.Phase, "Missing provider blocks restart");
            Check.Equal(0, lab.Restarts, "No restart dispatched");
        }
        using (var lab = new Lab())
        {
            var restarting = await lab.RequestRestart(await lab.RunToRestart());
            lab.UtcNow += 2 * Timing.Minute;
            var blocked = await Dispatcher(lab, new IncompleteHost(lab)).WorkerAsync("boot", restarting.Id);
            Check.Equal(Phase.ReviewRequired, blocked.Phase, "Missing provider prevents boot verification");
            Check.True(!blocked.Checked && lab.Verifications == 0, "No false success after restart");
        }
    }
}
