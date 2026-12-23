using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using ServerPatch.Core;
using ServerPatch.Windows;

namespace ServerPatch.Tests;

internal static class HostTests
{
    public static void Run()
    {
        SessionTypes();
        VirtualMachines();
        ControllerChecks();
        Coordination();
        UpdateConfiguration();
        ProbeFailures();
        ReadinessEvents();
    }

    private static void SessionTypes()
    {
        Check.True(WindowsHost.RoleMatches(3, 3) && WindowsHost.RoleMatches(2, 5), "Server roles match product type");
        Check.True(!WindowsHost.RoleMatches(2, 3) && !WindowsHost.RoleMatches(3, 4),
            "Inconsistent DC and member status requires a new inspection");
        Check.True(!WindowsHost.RoleMatches(4, 2), "Unknown product types remain ineligible");
        Check.True(HostSessions.IsDisconnectedRdp(4, 2), "Disconnected RDP is counted separately");
        Check.True(!HostSessions.IsDisconnectedRdp(0, 2), "Active RDP remains active");
        Check.True(!HostSessions.IsDisconnectedRdp(4, 0), "A disconnected console cannot use RDP consent");
        Check.True(!HostSessions.IsDisconnectedRdp(4, -1), "Unknown protocols do not authorize a restart");
    }

    private static void VirtualMachines()
    {
        const string id = "FBAF78CA-B55A-4368-81C2-39E8E188543A";
        var status = new ushort[] { 2, 32772 };
        var guest = WindowsHost.MapGuest(id, "Guest 1", 3, 5, status);
        status[1] = 0;
        Check.True(guest.OperationalStatus.SequenceEqual(new[] { 2, 32772 }), "Preserve secondary disk merge status");
        Check.True(guest.Detail.Contains("merging disks"), "Explain an operation even on an otherwise healthy guest");
        Check.Equal(id.ToLowerInvariant(), guest.Id, "Stable guest ID");
        Check.Throws<InvalidDataException>(() => WindowsHost.MapGuest(id, "Guest", 3, 5, Array.Empty<ushort>()),
            "Do not assume a missing operational status is OK");
        Check.Throws<InvalidDataException>(() => WindowsHost.MapGuest("unidentified", "Guest", 3, 5, status),
            "Unidentified guests prevent authorization");
    }

    private static void ControllerChecks()
    {
        var culture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("tr-TR");
            HostDomain.ValidateControllerName("infra.example", "DC.INFRA.EXAMPLE");
            Check.Throws<InvalidOperationException>(() => HostDomain.ValidateControllerName("infra.example", "dc.other.example"),
                "Controller must belong to the requested domain");
            Check.Throws<InvalidOperationException>(() => HostDomain.ValidateControllerName("infra.example", @"dc\share.infra.example"),
                "No path component is accepted as a controller name");
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
        var now = new DateTime(2025, 6, 1, 12, 0, 0, DateTimeKind.Utc);
        Check.True(HostDomain.CurrentReplica(0, now.AddHours(-4), now), "Recent successful replication");
        Check.True(!HostDomain.CurrentReplica(0, now.AddDays(-1), now), "Stale replica");
        Check.True(!HostDomain.CurrentReplica(0, now.AddMinutes(6), now), "Replica timestamp beyond clock skew");
        Check.True(!HostDomain.CurrentReplica(5, now.AddMinutes(-1), now), "Failure since last successful replication");
    }

    private static void Coordination()
    {
        using var identity = new MemoryStream(Encoding.UTF8.GetBytes("host/job"));
        Check.True(HostDomain.MatchesOwner(identity, "host/job"), "Exact lock owner accepted");
        identity.Position = 0;
        Check.True(!HostDomain.MatchesOwner(identity, "host/two"), "Another job cannot release the lock");
        identity.Position = 0;
        Check.True(!HostDomain.MatchesOwner(identity, "host/jo"), "A lock prefix is not sufficient");
        Check.Throws<InvalidOperationException>(() => new WindowsHost().AcquireDomainLock(new Job()),
            "Domain coordination requires explicit consent");

        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".lock");
        try
        {
            HostDomain.WriteLock(path, "one");
            Check.Throws<IOException>(() => HostDomain.WriteLock(path, "two"), "Two plans cannot coordinate concurrently");
            Check.Equal("one", File.ReadAllText(path), "Rejected acquisition preserves the original owner");
            if (Environment.OSVersion.Platform == PlatformID.Win32NT)
            {
                Check.Throws<InvalidOperationException>(() => HostDomain.DeleteLock(path, "two"), "Refuse to delete another owner's lock");
                HostDomain.DeleteLock(path, "one");
                Check.True(!File.Exists(path), "Release the verified owner's file by its handle");
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static void UpdateConfiguration()
    {
        Check.Equal("https://updates.example:8531/", HostUpdates.ServerUri("https://UPDATES.example:8531"),
            "Canonical update source includes the port");
        Check.Throws<InvalidDataException>(() => HostUpdates.ServerUri(null), "Unknown WSUS server");
        Check.Throws<InvalidDataException>(() => HostUpdates.ServerUri("https://updates.example/?value=private"),
            "Do not persist URL queries in a host snapshot");
    }

    private static void ProbeFailures()
    {
        var host = new HostSnapshot { OpenFiles = -1 };
        WindowsHost.Probe(host.Notes, "SMB", () => throw new IOException("Unavailable"));
        Check.True(host.Notes.Single().StartsWith("SMB", StringComparison.Ordinal) && host.OpenFiles == -1,
            "Unqueryable SMB remains unknown");
        WindowsHost.Probe(host.Issues, "Hardware", () => throw new InvalidDataException());
        Check.Equal(1, host.Issues.Count, "An incomplete host check is recorded");
        if (Environment.OSVersion.Platform != PlatformID.Win32NT)
        {
            var unsupported = new WindowsHost().Inspect();
            Check.True(!unsupported.Admin && unsupported.Issues.Any() && unsupported.OpenFiles == -1 &&
                unsupported.ActiveSessions == -1 && unsupported.DisconnectedRdp == -1,
                "Unsupported platforms cannot return a healthy host");
        }
    }

    private static void ReadinessEvents()
    {
        using var changed = new AutoResetEvent(false);
        int reads = 0;
        HostReadiness.WaitUntilRunning(() =>
        {
            reads++;
            if (reads == 2) return Array.Empty<string>();
            changed.Set();
            return new[] { "Netlogon" };
        }, changed, TimeSpan.FromMinutes(1));
        Check.Equal(2, reads, "A service transition during inspection is not lost");
        Check.True(!changed.WaitOne(0), "The wait consumed the service change event");
        var error = Check.Throws<TimeoutException>(() =>
            HostReadiness.WaitUntilRunning(() => new[] { "vmms" }, changed, TimeSpan.Zero),
            "Missing service at the deadline requires review");
        Check.True(error.Message.Contains("vmms"), "Timeout identifies the missing service");
    }
}
