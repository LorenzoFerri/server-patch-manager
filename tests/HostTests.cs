using System;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using ServerPatch.Core;
using ServerPatch.Windows;
using Field = ServerPatch.Windows.HostSessions.Field;
using Session = ServerPatch.Windows.HostSessions.SessionInfo;

namespace ServerPatch.Tests;

internal static class HostTests
{
    public static void Run()
    {
        ServerInstallations();
        SessionTypes();
        SessionQueries();
        OpenNetworkFiles();
        VirtualMachines();
        ServerRoles();
        ControllerChecks();
        Coordination();
        UpdateConfiguration();
        ProbeFailures();
        ReadinessEvents();
    }

    private static void ServerInstallations()
    {
        Check.True(WindowsHost.NativeProcess(false, false), "Native x86 on 32-bit Server 2008");
        Check.True(WindowsHost.NativeProcess(true, true), "Native x64");
        Check.True(!WindowsHost.NativeProcess(true, false), "Reject a redirected 32-bit process on 64-bit Windows");
        foreach (var build in new[] { 6002, 6003, 7601 })
        {
            Check.Equal(@"root\virtualization", WindowsHost.VirtualizationNamespace(build), "Hyper-V WMI v1");
            foreach (var sku in new uint[] { 7, 8, 10, 17, 36, 37, 38 })
            {
                var host = new HostSnapshot { Server = true, Build = build };
                WindowsHost.CheckLegacyInstallation(host, sku);
                Check.Equal(0, host.Issues.Count, $"Full server build {build} SKU {sku}");
            }
            foreach (var sku in new uint[] { 0, 12, 13, 14, 29, 39, 40, 41, 42, 999 })
            {
                var host = new HostSnapshot { Server = true, Build = build };
                WindowsHost.CheckLegacyInstallation(host, sku);
                Check.True(host.Issues.Any(), $"Core, standalone Hyper-V or unknown SKU {sku} on build {build}");
            }
        }
        foreach (var build in new[] { 9200, 9600, 14393, 17763, 20348, 26100 })
        {
            Check.Equal(@"root\virtualization\v2", WindowsHost.VirtualizationNamespace(build), "Hyper-V WMI v2");
            var host = new HostSnapshot { Server = true, Build = build };
            WindowsHost.CheckInstallation(host, "Server");
            Check.Equal(0, host.Issues.Count, "Full installation on build " + build);
            WindowsHost.CheckInstallation(host, "Server Core");
            Check.True(host.Issues.Any(), "Server Core on build " + build);
        }
    }

    private static void SessionQueries()
    {
        Check.Equal(IntPtr.Size * 3, Marshal.SizeOf<Session>(), "WTS_SESSION_INFOW pointer alignment");
        var data = Marshal.StringToHGlobalUni("漢");
        try
        {
            Check.Equal(1, HostSessions.Decode(Field.UserName, data, 4), "Non-ASCII WTS username");
            Check.Throws<InvalidDataException>(() => HostSessions.Decode(Field.UserName, data, 2),
                "An unterminated user name is not an empty session");
            Check.Throws<InvalidDataException>(() => HostSessions.Decode(Field.ClientProtocolType, data, 1),
                "Protocol requires a USHORT");
            Marshal.WriteInt32(data, 0);
            Check.Equal(0, HostSessions.Decode(Field.UserName, data, 2), "Empty user name");
            Marshal.WriteInt16(data, 2);
            Check.Equal(2, HostSessions.Decode(Field.ClientProtocolType, data, 2), "RDP protocol");
            Marshal.WriteInt32(data, 4);
            Check.Equal(4, HostSessions.Decode(Field.ConnectState, data, 4), "Disconnected WTS state");
        }
        finally { Marshal.FreeHGlobal(data); }

        var rows = new[]
        {
            new Session { SessionId = 0, State = 4 }, // Services
            new Session { SessionId = 65536, State = 6 }, // Listener
            new Session { SessionId = 1, State = 1 }, // No signed-in user
            new Session { SessionId = 2, State = 0 }, // Active
            new Session { SessionId = 3, State = 4 }, // Disconnected console
            new Session { SessionId = 4, State = 4 }, // Disconnected RDP
            new Session { SessionId = 5, State = 4 }  // Reconnected since enumeration
        };
        int Query(int id, Field field) => field switch
        {
            Field.UserName when id == 1 => 0,
            Field.UserName when id is >= 2 and <= 5 => 1,
            Field.ClientProtocolType when id == 3 => 0,
            Field.ClientProtocolType when id is 4 or 5 => 2,
            Field.ConnectState when id == 4 => 4,
            Field.ConnectState when id == 5 => 0,
            _ => throw new Exception("Unexpected WTS query")
        };
        var host = new HostSnapshot();
        HostSessions.Read(host, rows, Query);
        Check.True(host.ActiveSessions == 3 && host.DisconnectedRdp == 1,
            "Only confirmed disconnected RDP sessions qualify for the exception");
        Check.Throws<Win32Exception>(() => HostSessions.Read(host, rows, (id, field) =>
            id == 5 ? throw new Win32Exception(5) : Query(id, field)), "WTS query denied during enumeration");
        Check.True(host.ActiveSessions == -1 && host.DisconnectedRdp == -1, "No partial WTS counts");
        Check.Throws<InvalidDataException>(() => HostSessions.Read(host, rows, (_, _) => 0),
            "Cannot positively identify an active session");
    }

    private static void OpenNetworkFiles()
    {
        Check.Equal(0, HostFiles.CompleteCount(0, IntPtr.Zero, 0, 0), "Empty NetFileEnum result");
        Check.Equal(12, HostFiles.CompleteCount(0, new IntPtr(1), 12, 12), "All open file handles counted");
        Check.Throws<InvalidDataException>(() => HostFiles.CompleteCount(0, IntPtr.Zero, 0, 1),
            "Conflicting totals cannot authorize restart");
        foreach (int error in new[] { 5, 234, 2114 })
        {
            var host = new HostSnapshot { OpenFiles = -1 };
            WindowsHost.Probe(host.Notes, "SMB", () => host.OpenFiles = HostFiles.CompleteCount(error, IntPtr.Zero, 0, 0));
            Check.True(host.OpenFiles == -1 && host.Notes.Count == 1, "NetFileEnum failure " + error);
        }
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
        Check.True(guest.Detail.Contains("unione dei dischi"), "Explain an operation even on an otherwise healthy guest");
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

    private static void ServerRoles()
    {
        var unverified = new HostSnapshot();
        Check.True(unverified.Role < 0 && !unverified.HyperV.HasValue, "Unconfirmed roles must remain unknown");
        foreach (var role in new[] { 4, 5 })
        {
            Check.True(WindowsHost.RoleMatches(2, role), "Windows identifies a domain controller");
            var host = new HostSnapshot { Role = role, Server = true };
            int calls = 0;
            host.HyperV = WindowsHost.ConfirmHyperV(false, false, false, () => calls++);
            Check.True(host.Role == role && host.HyperV == false && calls == 0,
                "Controller without a local VM manager must not require host consent");
            host.HyperV = WindowsHost.ConfirmHyperV(true, true, true, () => calls++);
            Check.True(host.Role == role && host.HyperV == true && calls == 1,
                "Domain and virtualization roles can coexist");
            host.HyperV = null;
            WindowsHost.Probe(host.Issues, "Hyper-V", () =>
                host.HyperV = WindowsHost.ConfirmHyperV(true, true, true, () => throw new InvalidDataException()));
            Check.True(host.Role == role && host.HyperV == null && host.Issues.Count == 1,
                "An incomplete local inventory cannot claim a Hyper-V host or hide the controller");
        }
        Check.Throws<InvalidOperationException>(() => WindowsHost.ConfirmHyperV(true, false, false, () => { }),
            "A leftover VMMS key is not a host");
        Check.Throws<InvalidOperationException>(() => WindowsHost.ConfirmHyperV(true, true, false, () => { }),
            "A stopped VMMS cannot confirm local VM state");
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
        }, (_, remaining) => changed.WaitOne(remaining), TimeSpan.FromMinutes(1));
        Check.Equal(2, reads, "A service transition during inspection is not lost");
        Check.True(!changed.WaitOne(0), "The wait consumed the service change event");
        var error = Check.Throws<TimeoutException>(() =>
            HostReadiness.WaitUntilRunning(() => new[] { "vmms" }, (_, remaining) => changed.WaitOne(remaining), TimeSpan.Zero),
            "Missing service at the deadline requires review");
        Check.True(error.Message.Contains("vmms"), "Timeout identifies the missing service");
    }
}
