using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Principal;
using Microsoft.Win32;
using ServerPatch.Core;

namespace ServerPatch.Windows;

public sealed class WindowsInventory : IInventory
{
    private const string Uninstall = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
    private readonly Func<IReadOnlyDictionary<string, string>> mappings;

    public WindowsInventory(Func<IReadOnlyDictionary<string, string>> mappings = null)
    {
        this.mappings = mappings;
    }

    public List<AppInfo> Read()
    {
        var variants = Products.Catalog(mappings?.Invoke())
            .ToDictionary(a => a.Key, StringComparer.OrdinalIgnoreCase);
        var apps = new List<AppInfo>();

        if (Environment.Is64BitOperatingSystem)
            ReadView(RegistryHive.LocalMachine, RegistryView.Registry64, variants, apps);
        ReadView(RegistryHive.LocalMachine, RegistryView.Registry32, variants, apps);

        // HKCU\Software is shared across WOW64 views. Never inspect other user profiles.
        using var identity = WindowsIdentity.GetCurrent();
        if (!identity.IsSystem)
            ReadView(RegistryHive.CurrentUser, RegistryView.Default, variants, apps);

        Products.ExcludeDuplicates(apps);
        return apps.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(a => a.Key, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static void ReadView(RegistryHive hive, RegistryView view,
        IReadOnlyDictionary<string, AppInfo> variants, List<AppInfo> apps)
    {
        bool user = hive == RegistryHive.CurrentUser;
        string arch = user ? "unknown" : view == RegistryView.Registry64 ? "x64" : "x86";
        string prefix = user ? "HKCU" : "HKLM:" + arch;
        using var root = RegistryKey.OpenBaseKey(hive, view);
        using var programs = root.OpenSubKey(Uninstall, writable: false);
        if (programs == null) return;

        foreach (var id in programs.GetSubKeyNames())
        {
            using var entry = programs.OpenSubKey(id, writable: false);
            if (entry == null || Value(entry, "SystemComponent") == "1") continue;
            string name = Value(entry, "DisplayName");
            if (string.IsNullOrWhiteSpace(name)) continue;
            var app = new AppInfo
            {
                Key = prefix + ":" + id,
                PerUser = user,
                Name = name,
                Version = Value(entry, "DisplayVersion"),
                Publisher = Value(entry, "Publisher"),
                Installer = Value(entry, "WindowsInstaller") == "1" ? "msi" : "exe",
                Architecture = arch
            };
            Products.Identify(app, variants, processes => InventoryImage.Probe(
                processes, Value(entry, "InstallLocation"), Value(entry, "DisplayIcon")));
            apps.Add(app);
        }
    }

    private static string Value(RegistryKey entry, string value) => Convert.ToString(
        entry.GetValue(value, "", RegistryValueOptions.DoNotExpandEnvironmentNames),
        CultureInfo.InvariantCulture).Trim();
}
