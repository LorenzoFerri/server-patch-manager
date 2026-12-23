using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Security.Principal;
using System.ServiceProcess;
using Microsoft.Win32;
using ServerPatch.Core;

namespace ServerPatch.Windows;

public sealed class WindowsHost : IHost
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    public HostSnapshot Inspect()
    {
        var host = new HostSnapshot
        {
            Host = Environment.MachineName,
            Zone = TimeZoneInfo.Local.Id,
            ActiveSessions = -1,
            DisconnectedRdp = -1,
            OpenFiles = -1
        };
        if (Environment.OSVersion.Platform != PlatformID.Win32NT)
        {
            host.Issues.Add("Host inspection requires Windows.");
            return host;
        }

        using var user = WindowsIdentity.GetCurrent();
        host.OperatorSid = user.User.Value;
        host.Admin = new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator);
        if (!NativeProcess(Environment.Is64BitOperatingSystem, Environment.Is64BitProcess))
            host.Issues.Add("Run the native application for this Windows architecture.");

        Probe(host.Issues, "Operating system", () => ReadSystem(host));
        host.ApplicationIssue = PackageEnvironment.Inspect(host.Build);
        Probe(host.Issues, "System volume", () =>
            host.FreeBytes = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)).AvailableFreeSpace);
        Probe(host.Issues, "Services", () => ReadServices(host));
        Probe(host.Issues, "Shared folders", () =>
            Query("SELECT Name FROM Win32_Share WHERE Type = 0", row => host.Shares.Add(Text(row, "Name"))));
        Probe(host.Issues, "Other maintenance sessions", () =>
            CheckPriorSessions(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)));
        ReadUpdateState(host);

        // Failed checks that apply only to a restart keep the explicit unknown sentinel.
        if (host.Role >= 4) Probe(host.Notes, "Domain health", () => HostDomain.Inspect(host));
        if (host.HyperV) Probe(host.Issues, "Hyper-V", () => ReadGuests(host));
        Probe(host.Notes, "SMB open files", () => host.OpenFiles = HostFiles.OpenCount());
        Probe(host.Notes, "User sessions", () => HostSessions.Read(host));
        return host;
    }

    // Detect earlier installations without reading job contents or following links.
    internal static void CheckPriorSessions(string root)
    {
        foreach (var directory in Directory.EnumerateDirectories(root, "*-PM-*"))
        {
            if (!new[] { "-PM-03", "-PM-Pilot1", "-PM-Pilot2" }.Any(suffix =>
                directory.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))) continue;
            if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Cannot inspect a linked previous maintenance directory.");
            try { File.GetAttributes(Path.Combine(directory, "InCorso.txt")); }
            catch (FileNotFoundException) { continue; }
            catch (DirectoryNotFoundException) { continue; }
            throw new InvalidOperationException("Finish or cancel the active session with the version that created it.");
        }
        foreach (var process in System.Diagnostics.Process.GetProcessesByName("choco"))
        {
            using (process)
                if (!process.HasExited) throw new InvalidOperationException("Chocolatey is already running.");
        }
    }

    public void AcquireDomainLock(Job job) => HostDomain.UpdateLock(job, true);
    public void ReleaseDomainLock(Job job) => HostDomain.UpdateLock(job, false);
    public static void ReadUpdateState(HostSnapshot host) => HostUpdates.Read(host);

    // Each capability contributes one diagnostic. A partial snapshot must remain usable for reports.
    internal static void Probe(List<string> failures, string capability, Action inspect)
    {
        try
        {
            inspect();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            failures.Add($"{capability} unavailable (0x{error.HResult:X8}). {error.Message}");
        }
    }

    private static void Query(string sql, Action<ManagementBaseObject> read, string scope = @"root\cimv2")
    {
        using var search = new ManagementObjectSearcher(scope, sql);
        using var result = search.Get();
        foreach (ManagementBaseObject row in result)
            using (row) read(row);
    }

    private static string Text(ManagementBaseObject row, string field)
    {
        if (row[field] is string value && !string.IsNullOrWhiteSpace(value)) return value;
        throw new InvalidDataException($"Missing Windows property {field}.");
    }

    internal static bool NativeProcess(bool os64, bool process64) => os64 == process64;

    private static bool UsesLegacyProvider(int build) => build is 6002 or 6003 or 7601;

    private static void ReadSystem(HostSnapshot host)
    {
        int systems = 0, computers = 0;
        uint productType = 0, sku = 0;
        Query("SELECT Version, BuildNumber, LastBootUpTime, ProductType, OperatingSystemSKU FROM Win32_OperatingSystem", row =>
        {
            systems++;
            productType = (uint)row["ProductType"];
            host.Server = productType is 2 or 3;
            host.Build = int.Parse(Text(row, "BuildNumber"), CultureInfo.InvariantCulture);
            var platform = host.Server ? "Windows Server" : "Windows";
            sku = (uint)row["OperatingSystemSKU"];
            host.OS = FormattableString.Invariant($"{platform} {Text(row, "Version")} (SKU {sku})");
            host.BootId = ManagementDateTimeConverter.ToDateTime(Text(row, "LastBootUpTime"))
                .ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
        });
        Query("SELECT DomainRole FROM Win32_ComputerSystem", row =>
        {
            computers++;
            host.Role = (ushort)row["DomainRole"];
        });
        if (systems != 1 || computers != 1 || !RoleMatches(productType, host.Role))
            throw new InvalidDataException("Inconsistent operating system and domain role.");

        if (!host.Server) return;
        if (UsesLegacyProvider(host.Build))
            CheckLegacyInstallation(host, sku);
        else
        {
            using var version = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            CheckInstallation(host, version?.GetValue("InstallationType") as string);
        }
    }

    // Win32_OperatingSystem.OperatingSystemSKU uses the GetProductInfo constants.
    // Only through 2008 R2 do the full and Core installations have distinct SKUs.
    internal static void CheckLegacyInstallation(HostSnapshot host, uint sku)
    {
        // Standard, Datacenter, Enterprise, Web and the full editions without Hyper-V.
        if (sku is not (0x07 or 0x08 or 0x0A or 0x11 or 0x24 or 0x25 or 0x26))
            host.Issues.Add("Audit only. A supported full Windows Server 2008 installation could not be confirmed.");
    }

    internal static void CheckInstallation(HostSnapshot host, string installation)
    {
        if (!Names.Equals(installation, "Server"))
            host.Issues.Add("Audit only. Maintenance requires Windows Server with Desktop Experience.");
    }

    internal static bool RoleMatches(uint productType, int role) => productType switch
    {
        1 => role is 0 or 1, // Workstation
        2 => role is 4 or 5, // Domain controller
        3 => role is 2 or 3, // Standalone or member server
        _ => false
    };

    private static void ReadServices(HostSnapshot host)
    {
        using var cluster = Registry.LocalMachine.OpenSubKey("Cluster");
        using var clusterService = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\ClusSvc");
        using var vmService = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\vmms");
        host.Cluster = cluster != null || clusterService != null;
        host.HyperV = vmService != null;
        var services = ServiceController.GetServices();
        try
        {
            if (host.HyperV != services.Any(s => Names.Equals(s.ServiceName, "vmms")) ||
                (clusterService != null) != services.Any(s => Names.Equals(s.ServiceName, "ClusSvc")))
                throw new InvalidOperationException("Service registration changed during role inspection.");
            host.RunningServices = services.Where(s => s.Status == ServiceControllerStatus.Running)
                .Select(s => s.ServiceName).OrderBy(name => name, Names).ToList();
            if (host.RunningServices.Count == 0)
                throw new InvalidOperationException("Windows returned no running services.");
        }
        finally
        {
            foreach (var service in services) service.Dispose();
        }
    }

    internal static string VirtualizationNamespace(int build) =>
        UsesLegacyProvider(build) ? @"root\virtualization" : @"root\virtualization\v2";

    private static void ReadGuests(HostSnapshot host)
    {
        if (!host.RunningServices.Contains("vmms", Names))
            throw new InvalidOperationException("The virtual machine management service is unavailable.");

        int hosts = 0;
        var ids = new HashSet<string>(Names);
        Query("SELECT Name, ElementName, EnabledState, HealthState, OperationalStatus FROM Msvm_ComputerSystem", row =>
        {
            var id = Text(row, "Name");
            if (Names.Equals(id, host.Host))
            {
                hosts++;
                return;
            }
            var guest = MapGuest(id, Text(row, "ElementName"), (ushort)row["EnabledState"],
                (ushort)row["HealthState"], row["OperationalStatus"] as ushort[]);
            if (!ids.Add(guest.Id)) throw new InvalidDataException("Duplicate virtual machine identity.");
            host.Guests.Add(guest);
        }, VirtualizationNamespace(host.Build));
        if (hosts != 1) throw new InvalidDataException("The Hyper-V host identity could not be verified.");
        if (host.Build is 6002 or 6003)
            host.Notes.Add("Hyper-V 2008 cannot report secondary VM operations. Automatic restart is unavailable.");
    }

    internal static Guest MapGuest(string id, string name, ushort state, ushort health, ushort[] status)
    {
        if (!Guid.TryParse(id, out var guid) || guid == Guid.Empty || status == null || status.Length == 0)
            throw new InvalidDataException("The Hyper-V inventory is incomplete.");

        // Additional codes describe operations such as disk merges and exports, even with primary status OK.
        return new Guest
        {
            Id = guid.ToString("D"),
            Name = name,
            State = state,
            Health = health,
            OperationalStatus = status.Select(s => (int)s).ToList(),
            Detail = DescribeGuest(state, health, status)
        };
    }

    private static string DescribeGuest(ushort state, ushort health, ushort[] status)
    {
        var detail = state switch
        {
            2 => "Running", 3 => "Off", 4 => "Stopping", 6 => "Offline", 10 => "Starting",
            32768 => "Paused", 32769 => "Suspended", _ => "Unknown guest state"
        };
        if (health != 5) detail += ", check guest health";
        detail += status[0] switch
        {
            2 => "", 3 => ", degraded storage", 5 => ", low disk space",
            10 => ", stopped", 11 => ", processing a request", 15 => ", dormant",
            _ => ", unknown operational status"
        };
        foreach (var operation in status.Skip(1))
            detail += operation switch
            {
                32768 => ", creating checkpoint", 32769 => ", applying checkpoint",
                32770 => ", deleting checkpoint", 32771 => ", waiting to start",
                32772 => ", merging disks", 32773 => ", exporting", 32774 => ", migrating",
                _ => ", unknown secondary operation"
            };
        return detail;
    }
}
