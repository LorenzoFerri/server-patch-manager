using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Threading;
using Microsoft.Win32;
using ServerPatch.Core;

namespace ServerPatch.Windows;

internal static class HostUpdates
{
    private const string Policy = @"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate";
    private const string ComponentRestart = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending";
    private const string AutomaticRestart = @"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired";
    private const string Installer = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Installer\InProgress";

    private static bool KeyExists(string path)
    {
        using var key = Registry.LocalMachine.OpenSubKey(path);
        return key != null;
    }

    private static bool Enabled(RegistryKey key, string name) => key?.GetValue(name) switch
    {
        null or 0 => false,
        1 => true,
        _ => throw new InvalidDataException($"Il criterio di Windows Update {name} non è valido.")
    };

    public static void Read(HostSnapshot host)
    {
        var reasons = new List<string>();
        WindowsHost.Probe(host.Issues, "Indicatori di riavvio di Windows", () =>
        {
            if (KeyExists(ComponentRestart)) reasons.Add("Manutenzione dei componenti di Windows (CBS)");
            if (KeyExists(AutomaticRestart)) reasons.Add("Aggiornamenti automatici");
        });

        WindowsHost.Probe(host.Issues, "Windows Installer", () =>
        {
            if (!KeyExists(Installer) && !InstallerExecuting()) return;
            host.Busy = true;
            host.Notes.Add("Windows Installer è occupato.");
        });

        WindowsHost.Probe(host.Issues, "Agente di Windows Update", () =>
        {
            WithCom(Create("Microsoft.Update.SystemInfo"), info =>
            {
                if ((bool)info.RebootRequired) reasons.Add("Agente di Windows Update");
            });
            WithCom(Create("Microsoft.Update.Session"), session =>
                WithCom((object)session.CreateUpdateInstaller(), installer =>
                {
                    if (!(bool)installer.IsBusy) return;
                    host.Busy = true;
                    host.Notes.Add("Windows Update sta installando o rimuovendo aggiornamenti.");
                }));
        });
        host.PendingRestart = reasons.Count > 0;
        if (host.PendingRestart) host.Notes.Add("Riavvio richiesto da " + string.Join(", ", reasons) + ".");

        WindowsHost.Probe(host.Issues, "Configurazione di Windows Update", () =>
        {
            using var policy = Registry.LocalMachine.OpenSubKey(Policy);
            using var updates = policy?.OpenSubKey("AU");
            host.ForcedRestart = Enabled(updates, "AlwaysAutoRebootAtScheduledTime") ||
                Enabled(policy, "SetComplianceDeadline") || Enabled(policy, "SetAutoRestartDeadline") ||
                Enabled(policy, "SetComplianceDeadlineForQualityUpdates") ||
                Enabled(policy, "SetComplianceDeadlineForFeatureUpdates");
            if (host.ForcedRestart) host.Notes.Add("È attivo un criterio che prevede il riavvio automatico o impone una scadenza.");

            string source = DefaultServiceId();
            if (Enabled(updates, "UseWUServer"))
                source += " WSUS " + ServerUri(policy.GetValue("WUServer") as string);
            host.Source = source;
        });
    }

    internal static string ServerUri(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") ||
            uri.UserInfo != "" || uri.Query != "" || uri.Fragment != "")
            throw new InvalidDataException("Indirizzo WSUS mancante o ambiguo.");
        return uri.AbsoluteUri;
    }

    private static bool InstallerExecuting()
    {
        // A handle to the execute mutex can exist while the Windows Installer service is idle.
        if (!Mutex.TryOpenExisting(@"Global\_MSIExecute", MutexRights.Synchronize | MutexRights.Modify, out var mutex))
            return false;

        using (mutex)
        {
            try
            {
                if (!mutex.WaitOne(0)) return true;
            }
            catch (AbandonedMutexException)
            {
                mutex.ReleaseMutex();
                throw;
            }
            mutex.ReleaseMutex();
            return false;
        }
    }

    private static object Create(string progId) => Activator.CreateInstance(Type.GetTypeFromProgID(progId, true));

    private static void WithCom(object instance, Action<dynamic> read)
    {
        try { read(instance); }
        finally { Marshal.ReleaseComObject(instance); }
    }

    private static string DefaultServiceId()
    {
        // Display names change with the UI language. The registered service GUID identifies the source.
        string source = null;
        WithCom(Create("Microsoft.Update.ServiceManager"), manager =>
            WithCom((object)manager.Services, services =>
            {
                foreach (object registered in services)
                {
                    WithCom(registered, service =>
                    {
                        if (!(bool)service.IsDefaultAUService) return;
                        if (source != null)
                            throw new InvalidOperationException("Sono stati selezionati più servizi per gli aggiornamenti automatici.");
                        source = Guid.Parse((string)service.ServiceID).ToString("D");
                    });
                }
            }));
        return source ?? throw new InvalidOperationException("Nessun servizio predefinito registrato per gli aggiornamenti automatici.");
    }
}
