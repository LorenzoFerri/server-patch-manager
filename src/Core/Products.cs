using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace ServerPatch.Core;

public sealed class InstalledImage
{
    public string Architecture { get; }
    public string Locale { get; }

    public InstalledImage(string architecture, string locale = "")
    {
        Architecture = architecture;
        Locale = locale;
    }
}

/// <summary>Identifies installed software and supplies stable variant IDs for policy and publisher updates.</summary>
public static class Products
{
    private const RegexOptions MatchOptions = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private const string FirefoxLocale = @"[a-z]{2,3}(?:-[a-z0-9]{2,8}){0,2}";
    private const string FirefoxSuffix = @"(?: [0-9.]+)? \((?:x64|x86) (?<language>" + FirefoxLocale + @")\)";
    private static readonly StringComparer Id = StringComparer.OrdinalIgnoreCase;

    private sealed class Profile
    {
        public readonly string Product, Label, Publisher, Architecture, Channel, Processes;
        public readonly string[] Formats, Locales;
        public readonly Regex Name;
        public readonly int Major;
        public readonly bool Advanced, Local;

        public Profile(string product, string label, string publisher, string pattern,
            string formats, string processes, bool advanced = false, string architecture = "",
            string channel = "stable", int major = 0, bool local = false)
        {
            Product = product;
            Label = label;
            Publisher = publisher;
            Name = new Regex(@"\A" + pattern + @"\z", MatchOptions);
            Formats = formats.Split('|');
            Locales = product switch
            {
                "firefox" or "firefox-esr" => new[] { "it", "en-US" },
                "winrar" => new[] { "it", "en" },
                _ => new[] { "" }
            };
            Processes = processes;
            Architecture = architecture;
            Channel = channel;
            Major = major;
            Advanced = advanced;
            Local = local;
        }
    }

    // Only explicit product/publisher pairs can grant an installable identity.
    // If multiple installer formats are listed the installed format must be preserved.
    private static readonly Profile[] Profiles =
    {
        new("7zip", "7-Zip", "Igor Pavlov",
            @"7-Zip(?: [0-9.]+)?(?: \(?(?:x64|x86|64-bit|32-bit)(?: edition)?\)?)?", "exe|msi", "7z 7zg 7zfm"),
        new("googlechrome", "Google Chrome", "Google LLC|Google Inc.",
            "Google Chrome", "msi", "chrome"),
        new("firefox", "Firefox", "Mozilla|Mozilla Corporation",
            @"Mozilla Firefox" + FirefoxSuffix, "exe|msi", "firefox"),
        new("firefox-esr", "Firefox ESR", "Mozilla|Mozilla Corporation",
            @"Mozilla Firefox ESR" + FirefoxSuffix, "exe|msi", "firefox", channel: "esr"),
        new("vlc", "VLC", "VideoLAN",
            @"VLC media player", "exe|msi", "vlc"),
        new("notepadplusplus", "Notepad++", "Notepad++|Notepad++ Team",
            @"Notepad\+\+(?: \((?:32-bit(?: x86)?|64-bit(?: x64)?|x86|x64)\))?", "exe", "notepad++"),
        new("putty", "PuTTY", "Simon Tatham",
            @"PuTTY release [0-9.]+(?: \((?:32|64)-bit\))?", "msi", "putty pageant pscp psftp plink puttygen", advanced: true),
        new("winscp", "WinSCP", "Martin Prikryl",
            @"WinSCP(?: [0-9.]+)?", "exe", "winscp"),
        new("winrar", "WinRAR", "win.rar GmbH|Alexander Roshal",
            @"WinRAR(?: [0-9.]+)? \((?:32|64)-bit\)", "exe", "winrar rar unrar", advanced: true, architecture: "x64"),
        new("git", "Git for Windows", "The Git Development Community",
            @"Git(?: version [0-9.]+(?: \(64-bit\))?)?", "exe", "git git-bash git-gui git-remote-https", advanced: true),
        new("sumatrapdf", "SumatraPDF", "Krzysztof Kowalczyk",
            @"SumatraPDF", "exe", "sumatrapdf"),
        new("winmerge", "WinMerge", "Thingamahoochie Software",
            @"WinMerge(?: [0-9.]+)?(?: x64| \((?:x64|x86)\))?", "exe", "winmergeu"),
        new("everything", "Everything", "voidtools",
            @"Everything(?: [0-9.]+)?(?: \((?:x64|x86)\))?", "exe", "everything everything64"),
        Reader("x86"), Reader("x64"),
        new("jre8", "Oracle Java 8", "Oracle Corporation",
            @"Java 8 Update [0-9]+(?: \(64-bit\))?", "exe", "java javaw javaws jp2launcher", advanced: true, major: 8),
        Runtime("x86"), Runtime("x64"),
        new("powershell7", "PowerShell 7", "Microsoft Corporation",
            @"PowerShell 7(?:\.[0-9]+){0,3}(?:-(?:x86|x64)| \((?:x86|x64)\))?", "msi", "pwsh", advanced: true, major: 7),
        new("pdfcreator", "PDFCreator", "pdfforge|pdfforge GmbH|pdfforge GmbH & Co. KG",
            "PDFCreator", "msi", "pdfcreator pdfarchitect", advanced: true, local: true),
        new("vmwaretools", "VMware Tools", "VMware, Inc.|VMware, Inc|VMware|Broadcom Inc.|Broadcom",
            "VMware Tools", "exe", "vmware-tools-upgrader", advanced: true, architecture: "x64", local: true)
    };

    private static Profile Reader(string arch) =>
        new("reader-" + arch, "Adobe Acrobat Reader", "Adobe|Adobe Inc.|Adobe Systems Incorporated",
            @"Adobe Acrobat Reader(?: DC)?(?: MUI)?(?: \(64-bit\))?(?: - [\p{L} .()-]+)?", "exe",
            "acrobat acrord32 acrocef rdrcef", advanced: true, architecture: arch);

    private static Profile Runtime(string arch) =>
        new("vcredist140-" + arch, "Visual C++ v14", "Microsoft Corporation",
            @"Microsoft Visual C\+\+ (?:2015(?:-20[0-9]{2})?|v14) Redistributable \(" + arch + @"\)(?: - [0-9.]+)?",
            "exe", "vc_redist.x86 vc_redist.x64", advanced: true, architecture: arch, major: 14);

    public static string[] ProcessNames(string productId) =>
        Profiles.Single(p => Id.Equals(p.Product, productId)).Processes.Split(' ');

    public static bool PublisherMatches(string productId, string publisher) =>
        Profiles.Any(p => Id.Equals(p.Product, productId) && p.Publisher.Split('|').Contains(publisher, Id));

    // Different installer formats and channels can replace the same application.
    // The two VC++ runtimes have separate identities and can coexist.
    private static string InstallationGroup(string productId) => productId switch
    {
        "firefox-esr" => "firefox",
        "reader-x86" or "reader-x64" => "reader",
        _ => productId
    };

    public static bool Conflicts(AppInfo variant, AppInfo installed)
    {
        var group = InstallationGroup(variant.ProductId);
        if (Id.Equals(variant.PackageId, installed.PackageId) ||
            Id.Equals(group, InstallationGroup(installed.ProductId))) return true;
        if (!string.IsNullOrEmpty(installed.ProductId)) return false;
        // Paid Acrobat and the unified Reader share an installation directory.
        if (group == "reader" && (installed.Name ?? "").StartsWith("Adobe Acrobat", StringComparison.OrdinalIgnoreCase))
            return true;

        // Per-user, ambiguous or unsupported registrations can have no resolved ID.
        // A matching display name blocks installation even when the publisher is unknown.
        return Profiles.Any(p => Id.Equals(group, InstallationGroup(p.Product)) &&
            (Id.Equals(p.Label, installed.Name) || p.Name.IsMatch(installed.Name ?? "")));
    }

    public static bool SupportsVersion(string productId, string version)
    {
        var profile = Profiles.SingleOrDefault(p => Id.Equals(p.Product, productId));
        if (profile == null || !Versions.Valid(version)) return false;
        return profile.Major == 0 || Versions.Parse(version).Major == profile.Major;
    }

    public static string VariantId(AppInfo item)
    {
        var profile = Profiles.Single(p => Id.Equals(p.Product, item.ProductId));
        var format = profile.Formats.Length == 1 ? profile.Formats[0] : item.Installer;
        var language = string.IsNullOrEmpty(item.Locale) ? "" : item.Locale + ".";
        return $"spm.{profile.Product}.{item.Architecture}.{language}{format}".ToLowerInvariant();
    }

    public static List<AppInfo> Catalog()
    {
        var catalog = new List<AppInfo>();
        foreach (var profile in Profiles)
        foreach (var arch in new[] { "x64", "x86" })
        foreach (var locale in profile.Locales)
        foreach (var format in profile.Formats)
        {
            if (profile.Architecture.Length > 0 && profile.Architecture != arch) continue;
            var variant = new AppInfo
            {
                ProductId = profile.Product,
                Name = profile.Label,
                Publisher = profile.Publisher.Split('|')[0],
                Architecture = arch,
                Installer = format,
                Channel = profile.Channel,
                Locale = locale,
                Advanced = profile.Advanced,
                LocalOnly = profile.Local
            };
            variant.Key = variant.PackageId = VariantId(variant);
            catalog.Add(variant);
        }
        return catalog;
    }

    // The OS adapter supplies the registry view and optional measured PE architecture.
    // A contradictory or inaccessible executable cannot be treated as a clean match.
    public static void Identify(AppInfo item, IReadOnlyDictionary<string, AppInfo> catalog,
        Func<string[], InstalledImage> inspectImages, bool unifiedReader = false)
    {
        item.ProductId = item.PackageId = item.Channel = item.Locale = "";
        item.LocalOnly = item.Advanced = false;
        if (item.PerUser)
        {
            item.Note = "Installazione per il solo utente corrente. Aggiornamento per tutti gli utenti disabilitato.";
            return;
        }
        var names = Profiles.Where(p => p.Publisher.Split('|').Contains(item.Publisher, Id)
            && (p.Name.IsMatch(item.Name) || (unifiedReader && p.Product == "reader-x64" &&
                item.Architecture == "x64" && item.Installer == "msi" && Id.Equals(item.Name, "Adobe Acrobat (64-bit)")))).ToList();
        if (names.Count == 0)
        {
            item.Note = "Solo inventario. Nessuna corrispondenza approvata per prodotto e produttore.";
            return;
        }

        // A VC++ bootstrapper can register either runtime in the 32-bit view.
        // Its own PE header is unrelated to the architecture of the runtime.
        bool runtime = names[0].Product.StartsWith("vcredist140-", StringComparison.Ordinal);
        var image = runtime ? new InstalledImage("") : inspectImages(ProcessNames(names[0].Product));
        var binaryArchitecture = image.Architecture;
        bool x86 = Regex.IsMatch(item.Name, @"\b(?:x86|32[- ]?bit)\b", MatchOptions);
        bool x64 = Regex.IsMatch(item.Name, @"\b(?:x64|64[- ]?bit)\b", MatchOptions);
        var arch = runtime ? names.Single().Architecture :
            binaryArchitecture.Length == 0 ? item.Architecture : binaryArchitecture;
        if ((arch != "x64" && arch != "x86") || (x86 && arch != "x86") || (x64 && arch != "x64"))
        {
            item.Architecture = "unknown";
            item.Note = "Le informazioni sull’architettura sono in conflitto o l’architettura non è supportata.";
            return;
        }
        item.Architecture = arch;
        var profile = names.SingleOrDefault(p => p.Architecture == "" || p.Architecture == arch);
        if (profile == null || binaryArchitecture == "" && (profile.Product == "googlechrome" ||
            profile.Product == "putty" && !x86 && !x64))
        {
            item.Note = "Impossibile confermare l’architettura del prodotto.";
            return;
        }
        if (!SupportsVersion(profile.Product, item.Version))
        {
            item.Note = "La versione installata o la famiglia di versioni non è supportata.";
            return;
        }
        if (profile.Product == "winrar" && (binaryArchitecture == "" || !profile.Locales.Contains(image.Locale)))
        {
            item.Note = "Impossibile verificare la lingua di WinRAR. Nessun cambio di lingua automatico.";
            return;
        }
        item.Locale = profile.Product == "winrar" ? image.Locale : profile.Name.Match(item.Name).Groups["language"].Value;
        item.ProductId = profile.Product;
        var id = VariantId(item);
        if (!catalog.TryGetValue(id, out var variant) || !Id.Equals(id, variant.PackageId))
        {
            item.ProductId = "";
            item.Note = "Nessuna variante approvata per questa installazione.";
            return;
        }
        item.Channel = profile.Channel;
        item.Advanced = profile.Advanced;
        item.LocalOnly = profile.Local;
        // The publisher's Reader EXE registers its contained MSI in Windows.
        // Use the approved outer format for discovery, never the embedded file.
        if (profile.Product is "reader-x86" or "reader-x64" or "googlechrome") item.Installer = variant.Installer;
        item.Locale = variant.Locale;
        item.PackageId = id;
        item.Note = runtime ? "Architettura rilevata dall’identificativo del runtime VC++." :
            binaryArchitecture.Length > 0 ? "Architettura verificata nell’eseguibile PE." : "Architettura rilevata dal registro di Windows.";
    }

    public static void ExcludeDuplicates(IEnumerable<AppInfo> inventory)
    {
        foreach (var group in inventory.Where(a => a.PackageId != "")
                     .GroupBy(a => new { a.ProductId, a.Architecture }).Where(g => g.Count() > 1))
        {
            foreach (var item in group)
            {
                item.PackageId = "";
                item.ProductId = "";
                item.Note = "Più installazioni sul server. Verifica manualmente.";
            }
        }
    }
}
