using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace ServerPatch.Core;

/// <summary>Maps installed software to product variants shared by online and archive updates.
/// Upstream IDs are discovery hints only and never authorize installation.</summary>
public static class Products
{
    private const RegexOptions MatchOptions = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private const string FirefoxLocale = @"[a-z]{2,3}(?:-[a-z0-9]{2,8}){0,2}";
    private const string FirefoxSuffix = @"(?: [0-9.]+)? \((?:x64|x86) (?<language>" + FirefoxLocale + @")\)";
    private static readonly StringComparer Id = StringComparer.OrdinalIgnoreCase;

    private sealed class Profile
    {
        public readonly string Product, Label, Upstream, Publisher, Architecture, Channel, Processes;
        public readonly string[] Formats;
        public readonly Regex Name;
        public readonly int Major;
        public readonly bool Advanced, Local;

        public Profile(string product, string label, string upstream, string publisher, string pattern,
            string formats, string processes, bool advanced = false, string architecture = "",
            string channel = "stable", int major = 0, bool local = false)
        {
            Product = product;
            Label = label;
            Upstream = upstream;
            Publisher = publisher;
            Name = new Regex(@"\A" + pattern + @"\z", MatchOptions);
            Formats = formats.Split('|');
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
        new("7zip", "7-Zip", "7zip.install", "Igor Pavlov",
            @"7-Zip(?: [0-9.]+)?(?: \(?(?:x64|x86|64-bit|32-bit)(?: edition)?\)?)?", "exe|msi", "7z 7zg 7zfm"),
        new("googlechrome", "Google Chrome", "googlechrome", "Google LLC|Google Inc.",
            "Google Chrome", "msi", "chrome"),
        new("firefox", "Firefox", "firefox", "Mozilla|Mozilla Corporation",
            @"Mozilla Firefox" + FirefoxSuffix, "exe|msi", "firefox"),
        new("firefox-esr", "Firefox ESR", "firefoxesr", "Mozilla|Mozilla Corporation",
            @"Mozilla Firefox ESR" + FirefoxSuffix, "exe|msi", "firefox", channel: "esr"),
        new("vlc", "VLC", "vlc", "VideoLAN",
            @"VLC media player", "exe|msi", "vlc"),
        new("notepadplusplus", "Notepad++", "notepadplusplus.install", "Notepad++|Notepad++ Team",
            @"Notepad\+\+(?: \((?:32-bit(?: x86)?|64-bit(?: x64)?|x86|x64)\))?", "exe", "notepad++"),
        new("putty", "PuTTY", "putty.install", "Simon Tatham",
            @"PuTTY release [0-9.]+ \((?:32|64)-bit\)", "msi", "putty pageant pscp psftp plink"),
        new("winscp", "WinSCP", "winscp.install", "Martin Prikryl",
            @"WinSCP(?: [0-9.]+)?", "exe", "winscp"),
        new("winrar", "WinRAR", "winrar", "win.rar GmbH|Alexander Roshal",
            @"WinRAR(?: [0-9.]+)? \((?:32|64)-bit\)", "exe", "winrar rar unrar", advanced: true),
        new("git", "Git for Windows", "git.install", "The Git Development Community",
            @"Git(?: version [0-9.]+(?: \(64-bit\))?)?", "exe", "git git-bash git-gui git-remote-https", advanced: true),
        new("sumatrapdf", "SumatraPDF", "sumatrapdf.install", "Krzysztof Kowalczyk",
            @"SumatraPDF", "exe", "sumatrapdf"),
        new("winmerge", "WinMerge", "winmerge", "Thingamahoochie Software",
            @"WinMerge(?: [0-9.]+)?(?: x64| \((?:x64|x86)\))?", "exe", "winmergeu"),
        new("everything", "Everything", "everything", "voidtools",
            @"Everything(?: [0-9.]+)?(?: \((?:x64|x86)\))?", "exe", "everything everything64"),
        Reader("x86"), Reader("x64"),
        new("jre8", "Oracle Java 8", "jre8", "Oracle Corporation",
            @"Java 8 Update [0-9]+(?: \(64-bit\))?", "exe", "java javaw javaws jp2launcher", advanced: true, major: 8),
        Runtime("x86"), Runtime("x64"),
        new("powershell7", "PowerShell 7", "powershell-core", "Microsoft Corporation",
            @"PowerShell 7(?:\.[0-9]+){0,3}(?:-(?:x86|x64)| \((?:x86|x64)\))?", "msi", "pwsh", advanced: true, major: 7),
        new("pdfcreator", "PDFCreator", "pdfcreator", "pdfforge|pdfforge GmbH|pdfforge GmbH & Co. KG",
            "PDFCreator", "msi", "pdfcreator pdfarchitect", advanced: true, local: true),
        new("vmwaretools", "VMware Tools", "vmware-tools", "VMware, Inc.|VMware, Inc|VMware|Broadcom Inc.|Broadcom",
            "VMware Tools", "exe", "vmware-tools-upgrader", advanced: true, architecture: "x64", local: true)
    };

    private static Profile Reader(string arch) =>
        new("reader-" + arch, "Adobe Acrobat Reader", "adobereader", "Adobe|Adobe Inc.|Adobe Systems Incorporated",
            @"Adobe Acrobat Reader(?: DC)?(?: \(64-bit\))?(?: - [\p{L} .()-]+)?", "exe",
            "acrobat acrord32 acrocef rdrcef", advanced: true, architecture: arch);

    private static Profile Runtime(string arch) =>
        new("vcredist140-" + arch, "Visual C++ v14", "vcredist140", "Microsoft Corporation",
            @"Microsoft Visual C\+\+ (?:2015(?:-20[0-9]{2})?|v14) Redistributable \(" + arch + @"\)(?: - [0-9.]+)?",
            "exe", "vc_redist.x86 vc_redist.x64", advanced: true, architecture: arch, major: 14);

    public static string[] ProcessNames(string productId) =>
        Profiles.Single(p => Id.Equals(p.Product, productId)).Processes.Split(' ');

    public static bool SupportsVersion(string productId, string version)
    {
        var profile = Profiles.SingleOrDefault(p => Id.Equals(p.Product, productId));
        if (profile == null || !Versions.Valid(version)) return false;
        return profile.Major == 0 || Versions.Parse(version).Major == profile.Major;
    }

    // An upstream or previously mapped package may still own the installation.
    // Creating another Chocolatey record would leave two independent updaters.
    public static bool HasOtherOwner(AppInfo app, IEnumerable<PackageInfo> installed)
    {
        var variant = VariantId(app);
        return installed.Any(p => !Id.Equals(p.Id, app.PackageId) &&
            (Id.Equals(p.Id, variant) || Id.Equals(p.Id, app.UpstreamId)));
    }

    public static string VariantId(AppInfo item)
    {
        var profile = Profiles.Single(p => Id.Equals(p.Product, item.ProductId));
        var format = profile.Formats.Length == 1 ? profile.Formats[0] : item.Installer;
        var language = profile.Upstream.StartsWith("firefox", StringComparison.Ordinal) ? item.Locale + "." : "";
        return $"spm.{profile.Product}.{item.Architecture}.{language}{format}".ToLowerInvariant();
    }

    private static IEnumerable<string> Locales(Profile profile, IEnumerable<string> keys)
    {
        if (!profile.Upstream.StartsWith("firefox", StringComparison.Ordinal))
            return new[] { "" };

        // Additional Firefox languages require explicit, variant-specific feed approval.
        var pattern = new Regex(@"\Aspm\." + Regex.Escape(profile.Product) +
            @"\.x(?:64|86)\.(" + FirefoxLocale + @")\.(?:exe|msi)\z", MatchOptions);
        return new[] { "it", "en-US" }.Concat(keys.Select(k => pattern.Match(k))
            .Where(m => m.Success).Select(m => m.Groups[1].Value)).Distinct(Id);
    }

    public static List<AppInfo> Catalog(IReadOnlyDictionary<string, string> mappings = null)
    {
        var aliases = new Dictionary<string, string>(Id);
        if (mappings != null)
            foreach (var pair in mappings)
            {
                if (!Input.PackageId(pair.Key) || !Input.PackageId(pair.Value))
                    throw new ArgumentException("Associazione del pacchetto non valida.");
                aliases.Add(pair.Key, pair.Value);
            }

        var catalog = new List<AppInfo>();
        var used = new HashSet<string>(Id);
        foreach (var profile in Profiles)
        foreach (var arch in new[] { "x64", "x86" })
        foreach (var locale in Locales(profile, aliases.Keys))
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
                UpstreamId = profile.Upstream,
                Advanced = profile.Advanced,
                LocalOnly = profile.Local
            };
            variant.Key = VariantId(variant);
            bool mapped = aliases.TryGetValue(variant.Key, out var target);
            if (!mapped && locale != "" && locale != "it" && locale != "en-US") continue;
            if (mapped && target.StartsWith("spm.", StringComparison.OrdinalIgnoreCase) && !Id.Equals(target, variant.Key))
                throw new ArgumentException("Non puoi associare un pacchetto a un’altra variante riservata.");
            if (mapped && Profiles.Any(p => Id.Equals(target, p.Upstream)) && !Id.Equals(target, profile.Upstream))
                throw new ArgumentException("Non puoi usare l’ID di origine di un altro prodotto per questa associazione.");
            variant.PackageId = mapped ? target : variant.Key;
            if (!used.Add(variant.PackageId))
                throw new ArgumentException("Un pacchetto può essere associato a una sola variante del prodotto.");
            catalog.Add(variant);
        }

        if (aliases.Keys.Except(catalog.Select(v => v.Key), Id).Any())
            throw new ArgumentException("Le associazioni dei pacchetti contengono una variante di prodotto sconosciuta.");
        return catalog;
    }

    // The OS adapter supplies the registry view and optional measured PE architecture.
    // A contradictory or inaccessible executable cannot be treated as a clean match.
    public static void Identify(AppInfo item, IReadOnlyDictionary<string, AppInfo> catalog,
        Func<string[], string> inspectImages)
    {
        item.ProductId = item.PackageId = item.UpstreamId = item.Channel = item.Locale = "";
        item.LocalOnly = item.Advanced = false;
        if (item.PerUser)
        {
            item.Note = "Installazione per il solo utente corrente. Aggiornamento per tutti gli utenti disabilitato.";
            return;
        }
        var names = Profiles.Where(p => p.Publisher.Split('|').Contains(item.Publisher, Id)
            && p.Name.IsMatch(item.Name)).ToList();
        if (names.Count == 0)
        {
            item.Note = "Solo inventario. Nessuna corrispondenza approvata per prodotto e produttore.";
            return;
        }

        // A VC++ bootstrapper can register either runtime in the 32-bit view.
        // Its own PE header is unrelated to the architecture of the runtime.
        bool runtime = names[0].Product.StartsWith("vcredist140-", StringComparison.Ordinal);
        var binaryArchitecture = runtime ? "" : inspectImages(ProcessNames(names[0].Product));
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
        if (profile == null || (profile.Product == "googlechrome" && binaryArchitecture == ""))
        {
            item.Note = "Impossibile confermare l’architettura del prodotto.";
            return;
        }
        if (!SupportsVersion(profile.Product, item.Version))
        {
            item.Note = "La versione installata o la famiglia di versioni non è supportata.";
            return;
        }
        item.Locale = profile.Name.Match(item.Name).Groups["language"].Value;
        item.ProductId = profile.Product;
        if (!catalog.TryGetValue(VariantId(item), out var variant))
        {
            item.ProductId = "";
            item.Note = "Non ci sono varianti di pacchetto approvate per questa installazione.";
            return;
        }
        item.Channel = profile.Channel;
        item.Advanced = profile.Advanced;
        item.LocalOnly = profile.Local;
        item.UpstreamId = profile.Upstream;
        item.PackageId = variant.PackageId;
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
