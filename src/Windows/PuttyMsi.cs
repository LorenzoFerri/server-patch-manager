using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using ServerPatch.Core;

namespace ServerPatch.Windows;

// PuTTY's windows/installer.wxs defines per-architecture MajorUpgrade with
// MigrateFeatures. Only let that MSI replace its own single installed product.
// No uninstall command or product code from the registry is ever executed.
internal static class PuttyMsi
{
    private const string Prefix = "PuTTY.PuTTY ";
    private const uint NoMoreItems = 259;
    private static string Family(string arch) => arch switch
    {
        "x64" => "{C9EAA861-2B72-4FAF-9FEE-EEB1AD5FD15E}",
        "x86" => "{DCE70C63-8808-4646-B16B-A677BD298385}",
        _ => throw new NotSupportedException("Architettura di PuTTY non supportata.")
    };

    private static bool ProductCode(string code) =>
        Guid.TryParseExact(code, "B", out var guid) && guid != Guid.Empty && guid.ToString("B").ToUpperInvariant() == code;

    internal static void CheckVariant(AppInfo app)
    {
        string prefix = "HKLM:" + app.Architecture + ":";
        // Version 0.78 used a per-user scope incompatible with the current MSI.
        if (app.ProductId != "putty" || app.Architecture is not ("x86" or "x64") ||
            app.Installer != "msi" || app.PerUser || !app.Advanced ||
            app.Version != "" && (!Versions.Valid(app.Version) || Versions.Compare(app.Version, "0.79") < 0 ||
                !app.Key.StartsWith(prefix, StringComparison.Ordinal) || !ProductCode(app.Key.Substring(prefix.Length))))
            throw new NotSupportedException("Per PuTTY serve un MSI per tutti gli utenti dalla versione 0.79 in poi.");
    }

    internal static bool AllowedUri(AppInfo app, Uri url) =>
        app.Installer == "msi" && app.Architecture is "x86" or "x64" && url.Scheme == "https" &&
        url.Host == "the.earth.li" && url.IsDefaultPort && url.UserInfo == "" && url.Query == "" && url.Fragment == "" &&
        Regex.IsMatch(url.AbsolutePath, @"\A/~sgtatham/putty/([0-9]+\.[0-9]+)/" +
            (app.Architecture == "x64" ? "w64/putty-64bit-" : "w32/putty-") + @"\1-installer\.msi\z");

    internal static string Approval(AppInfo app, InstallerManifest selected, string version)
    {
        CheckVariant(app);
        var url = new Uri(selected.InstallerUrl);
        if (selected.Architecture != app.Architecture || selected.InstallerType != "wix" || selected.Scope != "machine" ||
            selected.UpgradeCode != Family(app.Architecture) || !ProductCode(selected.ProductCode) ||
            !AllowedUri(app, url) || !Versions.Same(url.Segments[3].TrimEnd('/'), version) ||
            Versions.Compare(version, "0.79") < 0 ||
            selected.DisplayVersion != "" && !Versions.Same(version, selected.DisplayVersion))
            throw new InvalidDataException("Il pacchetto MSI non corrisponde alla variante di PuTTY selezionata.");
        return Prefix + selected.ProductCode;
    }

    internal static void VerifyInstalled(PackageInfo target, AppInfo installed)
    {
        CheckVariant(installed);
        if (target.Notes != Prefix + installed.Key.Substring(("HKLM:" + installed.Architecture + ":").Length))
            throw new InvalidOperationException("Il codice prodotto di PuTTY non corrisponde all’installazione approvata.");
    }

    internal static void Verify(AppChange change, string path)
    {
        var app = change.Before;
        CheckVariant(app);
        string family = Family(app.Architecture);
        // MSIDBOPEN_READONLY. The caller keeps the SHA-256-verified file open.
        Require(MsiOpenDatabaseW(path, IntPtr.Zero, out var db));
        try
        {
            string Property(string key) => Scalar(db, "SELECT `Value` FROM `Property` WHERE `Property` = '" + key + "'");
            if (Property("Manufacturer") != "Simon Tatham" || Property("ALLUSERS") != "1" ||
                Property("UpgradeCode") != family || Scalar(db, "SELECT DISTINCT `UpgradeCode` FROM `Upgrade`") != family ||
                Prefix + Property("ProductCode") != change.Target.Notes ||
                !Versions.Same(Property("ProductVersion"), change.Target.Version))
                throw new InvalidDataException("Identità o regole di aggiornamento del pacchetto MSI di PuTTY non valide.");
        }
        finally { MsiCloseHandle(db); }

        var product = new StringBuilder(39);
        uint status = MsiEnumRelatedProductsW(family, 0, 0, product);
        if (change.IsInstall && status == NoMoreItems) return;
        if (!change.IsInstall && status == 0 && app.Key == "HKLM:" + app.Architecture + ":" + product &&
            MsiEnumRelatedProductsW(family, 0, 1, product) == NoMoreItems) return;
        throw new InvalidOperationException("Windows Installer non conferma un’unica installazione di PuTTY coerente con il piano.");
    }

    private static string Scalar(uint db, string sql)
    {
        Require(MsiDatabaseOpenViewW(db, sql, out var view));
        try
        {
            Require(MsiViewExecute(view, 0));
            Require(MsiViewFetch(view, out var row));
            try
            {
                var value = new StringBuilder(256);
                uint length = (uint)value.Capacity;
                Require(MsiRecordGetStringW(row, 1, value, ref length));
                uint status = MsiViewFetch(view, out var extra);
                if (status == 0) MsiCloseHandle(extra);
                if (status != NoMoreItems)
                    throw new InvalidDataException("Metadati MSI di PuTTY ambigui.");
                return value.ToString();
            }
            finally { MsiCloseHandle(row); }
        }
        finally { MsiCloseHandle(view); }
    }

    private static void Require(uint status)
    {
        if (status != 0) throw new InvalidDataException($"Verifica MSI di PuTTY non riuscita (codice {status}).");
    }

    [DllImport("msi.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint MsiEnumRelatedProductsW(string family, uint reserved, uint index, StringBuilder product);

    [DllImport("msi.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint MsiOpenDatabaseW(string path, IntPtr persistence, out uint db);

    [DllImport("msi.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint MsiDatabaseOpenViewW(uint db, string sql, out uint view);

    [DllImport("msi.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint MsiViewExecute(uint view, uint parameters);

    [DllImport("msi.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint MsiViewFetch(uint view, out uint row);

    [DllImport("msi.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint MsiRecordGetStringW(uint row, uint field, StringBuilder buffer, ref uint length);

    [DllImport("msi.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint MsiCloseHandle(uint handle);
}
