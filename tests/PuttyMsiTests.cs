using System;
using System.IO;
using System.Linq;
using ServerPatch.Core;
using ServerPatch.Windows;

namespace ServerPatch.Tests;

internal static class PuttyMsiTests
{
    private const string Product = "{3B0346D3-155D-43E5-9561-B9BE51CF2EB6}";
    private const string Family = "{C9EAA861-2B72-4FAF-9FEE-EEB1AD5FD15E}";
    private const string Family86 = "{DCE70C63-8808-4646-B16B-A677BD298385}";
    private const string Url = "https://the.earth.li/~sgtatham/putty/0.85/w64/putty-64bit-0.85-installer.msi";

    public static void Run()
    {
        var yaml = "PackageIdentifier: PuTTY.PuTTY\nPackageVersion: 0.85.0.0\nManifestType: installer\nManifestVersion: 1.12.0\n" +
            "Installers:\n- Architecture: x64\n  InstallerType: wix\n  Scope: machine\n" +
            $"  InstallerUrl: {Url}\n  InstallerSha256: {new string('0', 64)}\n" +
            $"  UpgradeBehavior: uninstallPrevious\n  ProductCode: '{Product}'\n  AppsAndFeaturesEntries:\n" +
            $"  - DisplayName: PuTTY release 0.85 (64-bit)\n    ProductCode: '{Product}'\n    UpgradeCode: '{Family}'\n";
        AppInfo Variant(string arch) => Products.Catalog().Single(a => a.PackageId == $"spm.putty.{arch}.msi");
        PackageInfo Select(AppInfo app, string manifest) => OnlineRules.Select(app, "0.85.0.0", 20348, true, manifest);
        var x64 = Variant("x64");
        var target = Select(x64, yaml);
        Check.True(x64.Advanced && target.Source == Url && target.Notes.EndsWith(Product, StringComparison.Ordinal),
            "Fresh PuTTY approval pins a machine MSI product code and requires advanced consent");
        Check.True(!OnlineRules.AllowedUri(x64, new Uri(Url), true), "PuTTY has no approved redirects");
        var command = PublisherInstaller.Command(x64, @"C:\test\installer.msi");
        Check.True(command.Arguments.StartsWith("/i ", StringComparison.Ordinal) && !command.Arguments.Contains("/x"),
            "The approved MSI performs its own upgrade in a single invocation");

        var x86 = Variant("x86");
        var yaml86 = yaml.Replace(Family, Family86).Replace("x64", "x86").Replace("w64/putty-64bit-", "w32/putty-")
            .Replace(Product, "{057E0E80-E4D6-4541-9E00-5FE18954C4D5}").Replace(" (64-bit)", "");
        Check.True(Select(x86, yaml86).Source.Contains("/w32/"), "PuTTY x86 has a separate family and filename");

        foreach (var bad in new[] { yaml.Replace(Family, Family86), yaml.Replace(Product, "not-a-guid"),
            yaml.Replace("/0.85/", "/0.84/"), yaml.Replace("w64/putty-64bit-", "w32/putty-"),
            yaml.Replace("the.earth.li/", "the.earth.li/other/"), yaml.Replace(Url, Url + "?query"),
            yaml.Replace("    ProductCode: '" + Product, "    ProductCode: '" + Family86) })
            Check.Throws<InvalidDataException>(() => Select(x64, bad), "Refuse a mismatched PuTTY MSI or product identity");

        x64.Version = "0.84.0.0";
        x64.Key = "HKLM:x64:{FEE89B49-1A47-476C-864C-1D5076FC2891}";
        Check.Equal(Url, Select(x64, yaml).Source, "Upgrade an eligible machine MSI");
        Check.Throws<InvalidOperationException>(() => PuttyMsi.VerifyInstalled(target, x64), "Previous MSI cannot verify the new one");
        x64.Version = "0.85.0.0";
        x64.Key = "HKLM:x64:" + Product;
        PuttyMsi.VerifyInstalled(target, x64);
        x64.Version = "0.78.0.0";
        Check.Throws<NotSupportedException>(() => Select(x64, yaml), "Do not migrate old per-user PuTTY installers");
        x64.Version = "0.84.0.0";
        x64.Key = "HKLM:x86:" + Product;
        Check.Throws<NotSupportedException>(() => Select(x64, yaml), "No cross-architecture PuTTY replacement");
        x64.Key = "HKLM:x64:PuTTY";
        Check.Throws<NotSupportedException>(() => Select(x64, yaml), "Only registered MSI products are eligible");
    }
}
