using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;
using ServerPatch.Core;

namespace ServerPatch.Windows;

public sealed class WindowsInventory : IInventory
{
    private const string Uninstall = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

    public List<AppInfo> Read()
    {
        var variants = Products.Catalog()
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
            Products.Identify(app, variants, processes => processes.Contains("putty")
                ? PuttyImage(id, arch, app.Installer)
                : InventoryImage.Probe(processes, Value(entry, "InstallLocation"), Value(entry, "DisplayIcon")),
                !user && view == RegistryView.Registry64 && IsUnifiedReader(root, id));
            apps.Add(app);
        }
    }

    [DllImport("msi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int MsiGetComponentPathW(string product, string component, StringBuilder path, ref uint size);

    private static InstalledImage PuttyImage(string product, string arch, string installer)
    {
        // PuTTY's MSI uses an installer icon and omits the architecture from its x86 name.
        // The key path of PuTTY_Component in windows/installer.wxs is the actual putty.exe.
        if (installer != "msi" || !Guid.TryParseExact(product, "B", out _)) return new InstalledImage("unknown");
        string component = arch == "x64" ? "{C673C970-25AE-4659-9621-A1FE0598E9DC}" : "{07ACF511-6DF6-4883-AABA-33BC14901324}";
        var path = new StringBuilder(32768);
        uint size = (uint)path.Capacity;
        const int installedLocally = 3;
        if (MsiGetComponentPathW(product, component, path, ref size) != installedLocally)
            return new InstalledImage("unknown");
        var image = InventoryImage.Probe(new[] { "putty" }, "", path.ToString());
        return image.Architecture == arch ? image : new InstalledImage("unknown");
    }

    private static bool IsUnifiedReader(RegistryKey machine, string id)
    {
        // Never infer the Reader edition from the shared Acrobat display name alone.
        if (!string.Equals(id, "{AC76BA86-1033-FF00-7760-BC15014EA700}", StringComparison.OrdinalIgnoreCase)) return false;
        using var setup = machine.OpenSubKey(@"SOFTWARE\Adobe\Adobe Acrobat\DC\Installer");
        return setup != null && Value(setup, "SCAPackageLevel") == "1";
    }

    private static string Value(RegistryKey entry, string value) => Convert.ToString(
        entry.GetValue(value, "", RegistryValueOptions.DoNotExpandEnvironmentNames),
        CultureInfo.InvariantCulture).Trim();
}
