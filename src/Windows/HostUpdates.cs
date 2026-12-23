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
        _ => throw new InvalidDataException($"Invalid Windows Update policy {name}.")
    };

    public static void Read(HostSnapshot host)
    {
        var reasons = new List<string>();
        WindowsHost.Probe(host.Issues, "Windows restart flags", () =>
        {
            if (KeyExists(ComponentRestart)) reasons.Add("Component Based Servicing");
            if (KeyExists(AutomaticRestart)) reasons.Add("Automatic Updates");
        });

        WindowsHost.Probe(host.Issues, "Windows Installer", () =>
        {
            if (!KeyExists(Installer) && !InstallerExecuting()) return;
            host.Busy = true;
            host.Notes.Add("Windows Installer is busy.");
        });

        WindowsHost.Probe(host.Issues, "Windows Update Agent", () =>
        {
            WithCom(Create("Microsoft.Update.SystemInfo"), info =>
            {
                if ((bool)info.RebootRequired) reasons.Add("Windows Update Agent");
            });
            WithCom(Create("Microsoft.Update.Session"), session =>
                WithCom((object)session.CreateUpdateInstaller(), installer =>
                {
                    if (!(bool)installer.IsBusy) return;
                    host.Busy = true;
                    host.Notes.Add("Windows Update is installing or removing updates.");
                }));
        });
        host.PendingRestart = reasons.Count > 0;
        if (host.PendingRestart) host.Notes.Add("Restart requested by " + string.Join(", ", reasons) + ".");

        WindowsHost.Probe(host.Issues, "Windows Update configuration", () =>
        {
            using var policy = Registry.LocalMachine.OpenSubKey(Policy);
            using var updates = policy?.OpenSubKey("AU");
            host.ForcedRestart = Enabled(updates, "AlwaysAutoRebootAtScheduledTime") ||
                Enabled(policy, "SetComplianceDeadline") || Enabled(policy, "SetAutoRestartDeadline") ||
                Enabled(policy, "SetComplianceDeadlineForQualityUpdates") ||
                Enabled(policy, "SetComplianceDeadlineForFeatureUpdates");
            if (host.ForcedRestart) host.Notes.Add("An automatic restart or deadline policy is enabled.");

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
            throw new InvalidDataException("The WSUS address is missing or ambiguous.");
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
                            throw new InvalidOperationException("Multiple automatic update services are selected.");
                        source = Guid.Parse((string)service.ServiceID).ToString("D");
                    });
                }
            }));
        return source ?? throw new InvalidOperationException("No default automatic update service is registered.");
    }
}
