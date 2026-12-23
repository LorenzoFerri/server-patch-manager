using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using ServerPatch.Core;
using ServerPatch.Windows;

namespace ServerPatch.Tests;

internal static class InventoryTests
{
    public static void Run()
    {
        var initial = CultureInfo.CurrentCulture;
        try
        {
            // Turkish casing catches accidental culture-specific identifier comparisons.
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");
            Profiles();
            Mappings();
            IdentityChecks();
            ImageChecks();
        }
        finally
        {
            CultureInfo.CurrentCulture = initial;
        }
    }

    private static readonly Dictionary<string, AppInfo> Catalog =
        Products.Catalog().ToDictionary(p => p.Key, StringComparer.OrdinalIgnoreCase);

    private static AppInfo Match(string name, string publisher, string version = "1.2.3",
        string view = "x64", string pe = "", string format = "exe", bool user = false)
    {
        var app = new AppInfo
        {
            Name = name, Publisher = publisher, Version = version, Architecture = view,
            Installer = format, PerUser = user
        };
        Products.Identify(app, Catalog, _ => pe);
        return app;
    }

    private static void Profiles()
    {
        Check.Equal(21, Catalog.Values.Select(p => p.ProductId).Distinct().Count(), "Product profiles");
        Check.True(Catalog.Values.All(p => Input.PackageId(p.PackageId) && Input.PackageId(p.UpstreamId)),
            "Package IDs use a language-independent alphabet");
        Check.True(Catalog.Values.All(p => Products.ProcessNames(p.ProductId).Length > 0),
            "All profiles provide application process checks");
        Check.True(Catalog.Values.Where(p => p.LocalOnly).All(p => p.Advanced), "Local approvals");
        var samples = new[]
        {
            Match("7-Zip 25.01 (x64)", "Igor Pavlov"),
            Match("Google Chrome", "Google LLC", view: "x86", pe: "x64"),
            Match("Mozilla Firefox (x86 en-US)", "Mozilla", view: "x86"),
            Match("Mozilla Firefox ESR 140.2 (x64 it)", "Mozilla"),
            Match("VLC media player", "VideoLAN", format: "msi"),
            Match("Notepad++ (64-bit x64)", "Notepad++ Team"),
            Match("PuTTY release 0.84 (64-bit)", "Simon Tatham", format: "msi"),
            Match("WinSCP 6.5", "Martin Prikryl"),
            Match("WinRAR 7.1 (64-bit)", "win.rar GmbH"),
            Match("Git version 2.50.1", "The Git Development Community"),
            Match("SumatraPDF", "Krzysztof Kowalczyk"),
            Match("WinMerge 2.14 x64", "Thingamahoochie Software"),
            Match("Everything 1.4 (x64)", "voidtools"),
            Match("Adobe Acrobat Reader DC - Deutsch", "Adobe Inc.", view: "x86"),
            Match("Adobe Acrobat Reader (64-bit) - Français", "Adobe Inc."),
            Match("Java 8 Update 480", "Oracle Corporation", "8.0.4800.0", "x86"),
            Match("Microsoft Visual C++ v14 Redistributable (x86) - 14.52.100", "Microsoft Corporation", "14.52.100", "x86"),
            Match("Microsoft Visual C++ 2015-2022 Redistributable (x64)", "Microsoft Corporation", "14.29", "x86"),
            Match("PowerShell 7-x64", "Microsoft Corporation", "7.5.1.0", format: "msi"),
            Match("PDFCreator", "pdfforge GmbH", format: "msi"),
            Match("VMware Tools", "VMware, Inc.")
        };
        foreach (var app in samples)
            Check.True(Catalog.ContainsKey(app.PackageId), app.Name + " resolved");
        Check.Equal(21, samples.Select(a => a.ProductId).Distinct().Count(), "Coverage of all profiles");
        Check.Equal("spm.googlechrome.x64.msi", samples[1].PackageId, "Chrome prefers measured architecture and enterprise MSI");
        Check.Equal("spm.firefox.x86.en-us.exe", samples[2].PackageId, "Release browser locale");
        Check.Equal("spm.firefox-esr.x64.it.exe", samples[3].PackageId, "ESR remains separate");
        Check.Equal("spm.vlc.x64.msi", samples[4].PackageId, "Preserve MSI variant");
        Check.Equal("x64", samples[17].Architecture, "VC++ payload architecture is independent of the bootstrapper");
        Check.True(samples.Count(p => p.LocalOnly) == 2, "Vendor-only products");
        Check.True(!Products.SupportsVersion("jre8", "17.0"), "JRE family guard");
        Check.True(!Products.SupportsVersion("powershell7", "8.1"), "PowerShell family guard");
        Check.True(!Products.SupportsVersion("vcredist140-x64", "15.0"), "Runtime family guard");
    }

    private static void Mappings()
    {
        const string key = "spm.7zip.x64.exe";
        var mappings = new Dictionary<string, string>
        {
            [key] = "7zip.install",
            ["spm.firefox.x64.de.exe"] = "company.firefox-de"
        };
        var catalog = Products.Catalog(mappings).ToDictionary(p => p.Key, StringComparer.OrdinalIgnoreCase);
        Check.Equal("7zip.install", catalog[key].PackageId, "Selected trusted internal ID");
        Check.Equal(key, Products.VariantId(catalog[key]), "Mapping retains original variant");
        Check.Equal(key, Catalog[key].PackageId, "Default catalog is independent from operator mappings");
        var locale = new AppInfo
        {
            Name = "Mozilla Firefox (x64 de)", Publisher = "Mozilla",
            Version = "130.0", Architecture = "x64", Installer = "exe"
        };
        Products.Identify(locale, catalog, _ => "");
        Check.Equal("company.firefox-de", locale.PackageId, "Explicitly approved additional locale");
        Check.True(!catalog.ContainsKey("spm.firefox.x86.de.exe"), "No other variant approved implicitly");
        mappings["spm.7zip.x86.exe"] = "7ZIP.INSTALL";
        Check.Throws<ArgumentException>(() => Products.Catalog(mappings), "One target per variant");
        foreach (string invalid in new[] { "all", "bad id", "spm.googlechrome.x64.msi", "vlc" })
            Check.Throws<ArgumentException>(() => Products.Catalog(new Dictionary<string, string> { [key] = invalid }),
                "Invalid or conflicting mapping " + invalid);
        Check.Throws<ArgumentException>(() => Products.Catalog(new Dictionary<string, string> { ["unknown"] = "custom" }),
            "Unknown variant cannot authorize installation");
    }

    private static void IdentityChecks()
    {
        foreach (var app in new[]
        {
            Match("Google Chrome", "Google LLC"),
            Match("Google Chrome", "Google LLC", pe: "x64", user: true),
            Match("Google Chrome Beta", "Google LLC", pe: "x64"),
            Match("Mozilla Firefox (x64 it)", "Mozilla", pe: "x86"),
            Match("Google Chrome", "Unrelated publisher", pe: "x64"),
            Match("VMware Tools", "VMware, Inc.", view: "x86"),
            Match("PowerShell 7-x64", "Microsoft Corporation", "7.0-preview"),
            Match("Adobe Acrobat Pro", "Adobe Inc."),
            Match("7-Zip 25.01 (x64)", "Igor Pavlov", pe: "unknown"),
            Match("7-Zip 25.01 (x64)", "Igor Pavlov", view: "x86"),
            Match("Microsoft Office", "Microsoft Corporation")
        })
            Check.True(app.PackageId == "" && app.Note != "", "Inventory only: " + app.Name);

        var records = new[]
        {
            Match("Mozilla Firefox (x64 it)", "Mozilla"),
            Match("Mozilla Firefox (x64 en-US)", "Mozilla"),
            Match("Mozilla Firefox ESR (x64 it)", "Mozilla")
        };
        Products.ExcludeDuplicates(records);
        Check.True(records.Take(2).All(a => a.PackageId == ""), "Overlapping browser installations");
        Check.True(records.Last().PackageId != "", "Other release channel remains independent");
    }

    private static void ImageChecks()
    {
        using var stream = new MemoryStream(new byte[512]);
        Check.Equal("unknown", InventoryImage.Architecture(stream), "Blank binary");
        using var write = new BinaryWriter(stream);
        stream.Position = 0;
        write.Write((ushort)0x5a4d);
        stream.Position = 60;
        write.Write(uint.MaxValue);
        Check.Equal("unknown", InventoryImage.Architecture(stream), "Reject invalid PE offset");
        stream.Position = 60;
        write.Write(128);
        stream.Position = 128;
        write.Write(0x4550);
        write.Write((ushort)0x8664);
        Check.Equal("x64", InventoryImage.Architecture(stream), "AMD64 PE");
        stream.Position = 132;
        write.Write((ushort)0x14c);
        Check.Equal("x86", InventoryImage.Architecture(stream), "x86 PE");
        stream.Position = 132;
        write.Write((ushort)0xaa64);
        Check.Equal("unknown", InventoryImage.Architecture(stream), "Unapproved architecture");
    }
}
