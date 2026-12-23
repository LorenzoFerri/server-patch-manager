using System;
using System.IO;
using System.Linq;
using ServerPatch.Windows;

namespace ServerPatch.Tests;

internal static class InstallerManifestTests
{
    private const string Id = "Example.Tool";
    private const string Version = "25.01";
    private const string Hash = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
    private const string Url = "https://downloads.example.org/Tool%20Setup.exe?v=25.01&arch=x86";
    private const string Root = "PackageIdentifier: Example.Tool\nPackageVersion: '25.01'\n" +
        "Scope: machine\nInstallerType: exe\nMinimumOSVersion: 6.0.6002.0\nUpgradeBehavior: install\n" +
        "ManifestType: installer\nManifestVersion: 1.28.0\nInstallers: # available binaries\n";
    private const string X86 = "- Architecture: x86\n  InstallerUrl: \"" + Url +
        "\" # verified separately\n  InstallerSha256: " + Hash + "\n";

    public static void Run()
    {
        const string variants = Root + X86 +
            "  InstallerSwitches:\n    Silent: /S\n    InstallerUrl: https://ignored.invalid/nested.exe\n" +
            "  AppsAndFeaturesEntries:\n  - DisplayName: Versioned product\n    InstallerType: msi\n" +
            "    ProductCode: '{product}'\n    DisplayVersion: '25.1.0'\n" +
            "- InstallerLocale: it-IT\n  Architecture: x64\n  InstallerType: wix\n" +
            "  MinimumOSVersion: 10.0.17763\n  InstallerUrl: https://downloads.example.org/Tool.msi\n" +
            "  InstallerSha256: " + Hash + "\n  UpgradeBehavior: uninstallPrevious\n" +
            "  Dependencies:\n    WindowsFeatures:\n    - OptionalFeature\n" +
            "  UnsupportedOSArchitectures:\n  - arm64\n";

        var entries = InstallerManifest.Read("\uFEFF" + variants.Replace("\n", "\r\n"), Id, Version);
        Check.Equal(2, entries.Count, "Multiple architectures in one document");
        var first = entries.First();
        Check.True(first.Architecture == "x86" && first.InstallerType == "exe" && first.Scope == "machine" &&
            first.MinimumOSVersion == "6.0.6002.0", "Inherited defaults stay separate from nested fields");
        Check.True(first.InstallerUrl == Url && first.InstallerSha256 == Hash.ToUpperInvariant(),
            "Read exact HTTPS parameters and normalize the SHA-256");
        Check.True(first.ProductCode == "{product}" && first.DisplayVersion == "25.1.0" &&
            first.InstallerLocale == "" && !first.HasDependencies, "Direct AppsAndFeaturesEntries only");
        var second = entries.Last();
        Check.True(second.InstallerType == "wix" && second.InstallerLocale == "it-IT" && second.ProductCode == "" &&
            second.MinimumOSVersion == "10.0.17763" && second.UpgradeBehavior == "uninstallPrevious",
            "Installer overrides and metadata isolation");
        Check.True(second.HasDependencies && second.UnsupportedOSArchitectures.SequenceEqual(new[] { "arm64" }),
            "Expose unsupported prerequisites to the policy");

        var indented = Root.Replace("Installers:", "Dependencies:\n  PackageDependencies:\n  - PackageIdentifier: Example.Runtime\nInstallers:") +
            "  " + X86.TrimEnd().Replace("\n", "\n  ");
        Check.True(InstallerManifest.Read(indented, Id, Version).Single().HasDependencies,
            "Root dependencies and indented installer lists");
        var multilingual = Root.Replace("Installers:",
            "AppsAndFeaturesEntries:\n- ProductCode: '{first}'\n  InstallerType: msi\n- ProductCode: '{second}'\nInstallers:") + X86;
        var entry = InstallerManifest.Read(multilingual, Id, Version).Single();
        Check.True(entry.ProductCode == "" && entry.InstallerType == "exe",
            "Multiple localized product codes do not override the actual installer format");
        foreach (var suffix in new[] { "Scope: user", "InstallerType: zip", "InstallerType: msix",
            "AppsAndFeaturesEntries:\n  - DisplayVersion: 1.0\n  - DisplayVersion: 2.0" })
            Check.Equal(0, InstallerManifest.Read(Root + X86 + "  " + suffix, Id, Version).Count,
                "Exclude unsupported or ambiguous installer " + suffix);

        void Reject(string yaml, string reason) =>
            Check.Throws<InvalidDataException>(() => InstallerManifest.Read(yaml, Id, Version), reason);

        const string valid = Root + X86;
        Reject(valid.Replace(Id, "Other.Tool"), "Package mismatch");
        Reject(valid.Replace("'25.01'", "'25.1'"), "No fuzzy version matching");
        Reject(valid.Replace("1.28.0", "2.0.0"), "Unknown schema");
        Reject(valid.Replace("ManifestType: installer", "ManifestType: singleton"), "Different document type");
        Reject(valid.Replace("Scope: machine", "Scope: user\nScope: machine"), "Duplicate root field");
        Reject(valid + "  Architecture: x64", "Duplicate installer field");
        Reject(valid.Replace("  InstallerUrl:", "  InstallerSwitches:\n    InstallerUrl:"), "Nested URL cannot authorize a download");
        Reject(valid.Replace("  InstallerSha256:", "  InstallationMetadata:\n    InstallerSha256:"), "Nested hash ignored");
        Reject(valid.Replace(Url, "http://example.org/setup.exe"), "Unencrypted installer");
        Reject(valid.Replace(Url, "https://guest@example.org/setup.exe"), "Credentialed installer URL");
        Reject(valid.Replace(Hash, Hash.Substring(1)), "Short digest");
        Reject(valid.Replace(Hash, "*alias"), "No YAML aliases");
        Reject(valid + "  UnsupportedOSArchitectures:\n  - 'x86 '", "Malformed OS exclusion");
        Reject(valid.Replace("x86\n", "&target x86\n"), "No YAML anchors");
        Reject(valid.Replace("x86\n", "[x86, x64]\n"), "No flow syntax");
        Reject(valid.Replace("  InstallerUrl:", "\tInstallerUrl:"), "No tabs");
        Reject(valid + "---\n" + valid, "No multi-document data");
        Reject(string.Concat(Enumerable.Range(0, 15).Select(i => new string(' ', i) + "Level:\n")) +
            "               Name: nested\n" + valid, "Bounded nesting");
        Reject(new string(' ', 524289) + valid, "Bounded manifest");
    }
}
