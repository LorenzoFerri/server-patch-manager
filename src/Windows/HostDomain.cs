using System;
using System.ComponentModel;
using System.DirectoryServices;
using System.DirectoryServices.ActiveDirectory;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Text;
using Microsoft.Win32.SafeHandles;
using ServerPatch.Core;

namespace ServerPatch.Windows;

internal static class HostDomain
{
    private const AuthenticationTypes SecureBind = AuthenticationTypes.ServerBind |
        AuthenticationTypes.Secure | AuthenticationTypes.Signing | AuthenticationTypes.Sealing;

    internal static void ValidateControllerName(string domain, string name)
    {
        if (Uri.CheckHostName(domain) != UriHostNameType.Dns ||
            Uri.CheckHostName(name) != UriHostNameType.Dns ||
            !name.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase) ||
            name.IndexOf('.') != name.Length - domain.Length - 1)
            throw new InvalidOperationException("È necessario un controller nel dominio DNS locale.");
    }

    internal static bool CurrentReplica(int error, DateTime lastSuccessUtc, DateTime nowUtc) =>
        error == 0 && lastSuccessUtc > nowUtc.AddDays(-1) && lastSuccessUtc <= nowUtc.AddMinutes(5);

    public static void Inspect(HostSnapshot host)
    {
        using var domain = Domain.GetComputerDomain();
        using var primary = domain.PdcRoleOwner;
        host.Domain = domain.Name.ToLowerInvariant();
        host.Pdc = primary.Name.ToLowerInvariant();
        var localName = $"{host.Host}.{host.Domain}";
        var all = domain.DomainControllers.Cast<DomainController>().ToArray();
        try
        {
            var comparer = StringComparer.OrdinalIgnoreCase;
            var names = all.Select(c => c.Name).ToArray();
            foreach (var name in names) ValidateControllerName(host.Domain, name);
            if (!names.Contains(host.Pdc, comparer) || !names.Contains(localName, comparer) ||
                names.Distinct(comparer).Count() != all.Length)
                throw new InvalidOperationException("L’inventario dei controller di dominio non è coerente.");

            host.DomainControllers = all.Length;
            if (new[] { "NTDS", "Netlogon", "DFSR" }.Except(host.RunningServices, comparer).Any() ||
                new[] { "SYSVOL", "NETLOGON" }.Except(host.Shares, comparer).Any())
                throw new InvalidOperationException("I servizi di directory o le condivisioni locali richieste non sono disponibili.");

            var local = all.Single(c => comparer.Equals(c.Name, localName));
            CheckDirectory(local, host.Domain, false, all.Length == 1);
            if (all.Length > 1)
            {
                // Stable ordering makes a changed partner detectable by the plan's identity check.
                var peers = all.Where(c => c != local).OrderByDescending(c => comparer.Equals(c.Name, host.Pdc))
                    .ThenBy(c => c.Name, comparer);
                var peer = peers.FirstOrDefault(c => CheckDirectory(c, host.Domain, true, false));
                if (peer == null) throw new InvalidOperationException("Nessun controller partner disponibile in scrittura.");
                host.Partner = peer.Name.ToLowerInvariant();
            }
            host.DomainHealthy = true;
        }
        finally
        {
            foreach (var controller in all) controller.Dispose();
        }
    }

    // Read the controller directly. Ignore read-only peers, but never mask an inspection error.
    private static bool CheckDirectory(DomainController controller, string domain, bool alternate, bool single)
    {
        var name = controller.Name;
        ValidateControllerName(domain, name);
        if (Dns.GetHostAddresses(name).Length == 0)
            throw new InvalidOperationException($"Il DNS non è riuscito a risolvere il nome {name}.");

        using var root = new DirectoryEntry($"LDAP://{name}/RootDSE", null, null, SecureBind);
        root.RefreshCache(new[] { "defaultNamingContext", "dnsHostName", "isSynchronized", "dsServiceName" });
        var partition = (string)root.Properties["defaultNamingContext"].Value;
        if (!string.Equals(partition, "DC=" + domain.Replace(".", ",DC="), StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(name, (string)root.Properties["dnsHostName"].Value, StringComparison.OrdinalIgnoreCase) ||
            !bool.TryParse(root.Properties["isSynchronized"].Value?.ToString(), out bool synced) || !synced)
            throw new InvalidOperationException($"Verifica dell’identità LDAP o della sincronizzazione non riuscita per {name}.");

        if (alternate)
        {
            var settings = (string)root.Properties["dsServiceName"].Value;
            if (string.IsNullOrWhiteSpace(settings))
                throw new InvalidOperationException($"Identità del servizio di directory non disponibile su {name}.");
            using var ntds = new DirectoryEntry($"LDAP://{name}/{settings}", null, null, SecureBind);
            ntds.RefreshCache(new[] { "msDS-isRODC" });
            if (ntds.Properties["msDS-isRODC"].Value is not bool readOnly)
                throw new InvalidOperationException($"Impossibile verificare se {name} consente la scrittura.");
            if (readOnly) return false;

            // A share may be empty. Opening its enumeration checks availability without reading files.
            foreach (var share in new[] { "SYSVOL", "NETLOGON" })
                _ = Directory.EnumerateFileSystemEntries($@"\\{name}\{share}").Any();
        }

        var now = DateTime.UtcNow;
        var neighbors = controller.GetReplicationNeighbors(partition);
        if (single != (neighbors.Count == 0) || controller.GetReplicationConnectionFailures().Count != 0)
            throw new InvalidOperationException($"Verifica della topologia di replica o della connettività non riuscita su {name}.");

        foreach (ReplicationNeighbor neighbor in neighbors)
            if (!CurrentReplica(neighbor.LastSyncResult, neighbor.LastSuccessfulSync.ToUniversalTime(), now))
                throw new InvalidOperationException($"Replica del dominio su {name} non riuscita o non aggiornata.");
        return true;
    }

    public static void UpdateLock(Job job, bool acquire)
    {
        if (!job.CoordinateDomain || !job.AllowDomainRestart || string.IsNullOrWhiteSpace(job.Id) ||
            !string.Equals(job.Host, Environment.MachineName, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Il piano non autorizza il coordinamento del dominio su questo server.");

        using var domain = Domain.GetComputerDomain();
        using var primary = domain.PdcRoleOwner;
        if (!string.Equals(domain.Name, job.Domain, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(primary.Name, job.Pdc, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Il dominio o il controller primario è cambiato. Verificare manualmente il blocco del riavvio.");

        ValidateControllerName(domain.Name, primary.Name);
        var path = $@"\\{primary.Name}\ServerPatch$\restart.lock";
        var owner = $"{job.Host}/{job.Id}";
        if (acquire) WriteLock(path, owner);
        else DeleteLock(path, owner);
    }

    // Delete the same file whose owner was verified, keeping the handle exclusive throughout.
    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int kind, ref byte data, int size);

    internal static void WriteLock(string path, string owner)
    {
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        var bytes = Encoding.UTF8.GetBytes(owner);
        file.Write(bytes, 0, bytes.Length);
        file.Flush(true);
    }

    internal static bool MatchesOwner(Stream file, string owner)
    {
        var expected = Encoding.UTF8.GetBytes(owner);
        return expected.Length > 0 && file.Length == expected.Length && expected.All(b => file.ReadByte() == b);
    }

    internal static void DeleteLock(string path, string owner)
    {
        const FileSystemRights rights = FileSystemRights.Read | FileSystemRights.Delete | FileSystemRights.Synchronize;
        using var file = new FileStream(path, FileMode.Open, rights, FileShare.None, 4096, FileOptions.None);
        if (!MatchesOwner(file, owner))
            throw new InvalidOperationException("Il blocco del riavvio appartiene a un’altra operazione.");

        const int fileDispositionInfo = 4;
        byte delete = 1;
        if (!SetFileInformationByHandle(file.SafeFileHandle, fileDispositionInfo, ref delete, sizeof(byte)))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Impossibile rilasciare il blocco del riavvio.");
    }
}
