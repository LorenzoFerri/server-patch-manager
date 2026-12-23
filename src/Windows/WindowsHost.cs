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
            host.Issues.Add("La verifica del server richiede Windows.");
            return host;
        }

        using var user = WindowsIdentity.GetCurrent();
        host.OperatorSid = user.User.Value;
        host.Admin = new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator);
        if (!NativeProcess(Environment.Is64BitOperatingSystem, Environment.Is64BitProcess))
            host.Issues.Add("Eseguire la versione nativa dell’applicazione per questa architettura di Windows.");

        Probe(host.Issues, "Sistema operativo", () => ReadSystem(host));
        Probe(host.Issues, "Volume di sistema", () =>
            host.FreeBytes = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)).AvailableFreeSpace);
        Probe(host.Issues, "Servizi", () => ReadServices(host));
        Probe(host.Issues, "Cartelle condivise", () =>
            Query("SELECT Name FROM Win32_Share WHERE Type = 0", row => host.Shares.Add(Text(row, "Name"))));
        Probe(host.Issues, "Altre sessioni di manutenzione", () =>
            CheckPriorSessions(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)));
        ReadUpdateState(host);

        // Failed checks that apply only to a restart keep the explicit unknown sentinel.
        if (host.Role >= 4) Probe(host.Notes, "Stato del dominio", () => HostDomain.Inspect(host));
        Probe(host.Notes, "File aperti tramite SMB", () => host.OpenFiles = HostFiles.OpenCount());
        Probe(host.Notes, "Sessioni utente", () => HostSessions.Read(host));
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
                throw new IOException("Impossibile esaminare la cartella di una manutenzione precedente perché è un collegamento.");
            try { File.GetAttributes(Path.Combine(directory, "InCorso.txt")); }
            catch (FileNotFoundException) { continue; }
            catch (DirectoryNotFoundException) { continue; }
            throw new InvalidOperationException("Completare o annullare la sessione attiva con la versione che l’ha creata.");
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
            failures.Add($"{capability} · Verifica non disponibile (0x{error.HResult:X8}). {error.Message}");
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
        throw new InvalidDataException($"Proprietà di Windows mancante ({field}).");
    }

    internal static bool NativeProcess(bool os64, bool process64) => os64 == process64;

    private static bool UsesLegacyProvider(int build) => build is 6002 or 6003 or 7601;

    private static void ReadSystem(HostSnapshot host)
    {
        int systems = 0, computers = 0;
        uint productType = 0, sku = 0;
        int domainRole = -1;
        Query("SELECT Caption, BuildNumber, LastBootUpTime, ProductType, OperatingSystemSKU FROM Win32_OperatingSystem", row =>
        {
            systems++;
            productType = (uint)row["ProductType"];
            host.Server = productType is 2 or 3;
            host.Build = int.Parse(Text(row, "BuildNumber"), CultureInfo.InvariantCulture);
            sku = (uint)row["OperatingSystemSKU"];
            // The localized product caption is for display only. Checks use numeric fields.
            host.OS = (row["Caption"] as string)?.Trim() ?? "";
            host.BootId = ManagementDateTimeConverter.ToDateTime(Text(row, "LastBootUpTime"))
                .ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
        });
        Query("SELECT DomainRole FROM Win32_ComputerSystem", row =>
        {
            computers++;
            domainRole = (ushort)row["DomainRole"];
        });
        if (systems != 1 || computers != 1 || !RoleMatches(productType, domainRole))
            throw new InvalidDataException("Il sistema operativo e il ruolo nel dominio non sono coerenti.");
        host.Role = domainRole;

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
            host.Issues.Add("Solo analisi. Impossibile confermare un’installazione completa e supportata di Windows Server 2008.");
    }

    internal static void CheckInstallation(HostSnapshot host, string installation)
    {
        if (!Names.Equals(installation, "Server"))
            host.Issues.Add("Solo analisi. La manutenzione richiede Windows Server con Esperienza desktop.");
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
        var services = ServiceController.GetServices();
        bool clusterInstalled, vmmsInstalled;
        try
        {
            clusterInstalled = services.Any(s => Names.Equals(s.ServiceName, "ClusSvc"));
            vmmsInstalled = services.Any(s => Names.Equals(s.ServiceName, "vmms"));
            host.RunningServices = services.Where(s => s.Status == ServiceControllerStatus.Running)
                .Select(s => s.ServiceName).OrderBy(name => name, Names).ToList();
            if (host.RunningServices.Count == 0)
                throw new InvalidOperationException("Windows non ha segnalato alcun servizio in esecuzione.");
        }
        finally
        {
            foreach (var service in services) service.Dispose();
        }
        Probe(host.Issues, "Cluster", () =>
        {
            using var cluster = Registry.LocalMachine.OpenSubKey("Cluster");
            using var clusterService = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\ClusSvc");
            host.Cluster = cluster != null || clusterService != null;
            if ((clusterService != null) != clusterInstalled)
                throw new InvalidOperationException("La registrazione del servizio cluster è cambiata durante la verifica.");
        });
        Probe(host.Issues, "Hyper-V", () =>
        {
            using var vmService = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\vmms");
            host.HyperV = ConfirmHyperV(vmService != null, vmmsInstalled, host.RunningServices.Contains("vmms", Names),
                () => ReadGuests(host));
        });
    }

    // A guest can see a hypervisor and integration services. Only a functioning
    // local VM manager and the host record in its inventory confirm the host role.
    internal static bool ConfirmHyperV(bool registered, bool installed, bool running, Action inspectGuests)
    {
        if (registered != installed || running && !installed)
            throw new InvalidOperationException("La registrazione del servizio Hyper-V è cambiata durante la verifica.");
        if (!installed) return false;
        if (!running)
            throw new InvalidOperationException("Il servizio di gestione delle macchine virtuali non è disponibile.");
        inspectGuests();
        return true;
    }

    internal static string VirtualizationNamespace(int build) =>
        UsesLegacyProvider(build) ? @"root\virtualization" : @"root\virtualization\v2";

    private static void ReadGuests(HostSnapshot host)
    {
        int hosts = 0;
        var ids = new HashSet<string>(Names);
        var guests = new List<Guest>();
        Query("SELECT Name, ElementName, EnabledState, HealthState, OperationalStatus FROM Msvm_ComputerSystem", row =>
        {
            var id = Text(row, "Name");
            var name = Text(row, "ElementName");
            if (Names.Equals(id, host.Host) && Names.Equals(name, host.Host))
            {
                hosts++;
                return;
            }
            var guest = MapGuest(id, name, (ushort)row["EnabledState"],
                (ushort)row["HealthState"], row["OperationalStatus"] as ushort[]);
            if (!ids.Add(guest.Id)) throw new InvalidDataException("Identificativo di macchina virtuale duplicato.");
            guests.Add(guest);
        }, VirtualizationNamespace(host.Build));
        if (hosts != 1) throw new InvalidDataException("Impossibile verificare l’identità del server Hyper-V.");
        host.Guests = guests;
        if (host.Build is 6002 or 6003)
            host.Notes.Add("Hyper-V 2008 non segnala le operazioni secondarie delle macchine virtuali. Il riavvio automatico non è disponibile.");
    }

    internal static Guest MapGuest(string id, string name, ushort state, ushort health, ushort[] status)
    {
        if (!Guid.TryParse(id, out var guid) || guid == Guid.Empty || status == null || status.Length == 0)
            throw new InvalidDataException("L’inventario di Hyper-V è incompleto.");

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
            2 => "In esecuzione", 3 => "Spenta", 4 => "Arresto in corso", 6 => "Non in linea", 10 => "Avvio in corso",
            32768 => "In pausa", 32769 => "Sospesa", _ => "Stato della macchina virtuale sconosciuto"
        };
        if (health != 5) detail += ", verificare lo stato della macchina virtuale";
        detail += status[0] switch
        {
            2 => "", 3 => ", prestazioni di archiviazione degradate", 5 => ", spazio su disco insufficiente",
            10 => ", arrestata", 11 => ", elaborazione di una richiesta", 15 => ", inattiva",
            _ => ", stato operativo sconosciuto"
        };
        foreach (var operation in status.Skip(1))
            detail += operation switch
            {
                32768 => ", creazione del punto di controllo", 32769 => ", applicazione del punto di controllo",
                32770 => ", eliminazione del punto di controllo", 32771 => ", in attesa di avvio",
                32772 => ", unione dei dischi", 32773 => ", esportazione in corso", 32774 => ", migrazione in corso",
                _ => ", operazione secondaria sconosciuta"
            };
        return detail;
    }
}
