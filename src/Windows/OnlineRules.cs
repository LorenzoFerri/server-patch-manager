using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using ServerPatch.Core;

namespace ServerPatch.Windows;

// This table is application policy. Metadata can supply a URL and a version,
// never executable instructions, a command line, or a different product family.
internal static class OnlineRules
{
    // Pin a fixed VideoLAN mirror so the reviewed URL cannot redirect to an arbitrary regional host.
    private const string VlcMirror = "https://ftp.fau.de/videolan/vlc/";
    private const string Inno = "/SP- /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /RESTARTEXITCODE=3010 /NOCLOSEAPPLICATIONS /NORESTARTAPPLICATIONS";
    private sealed class Rule
    {
        public readonly string Id, Origin, Arguments;
        public readonly int Build;
        public Rule(string id, int build, string origin, string arguments = null)
        {
            Id = id;
            Build = build;
            Origin = "https://" + origin;
            Arguments = arguments;
        }
    }

    private static readonly Dictionary<string, Rule> Rules = new(StringComparer.Ordinal)
    {
        ["7zip"] = new("7zip.7zip", 6002, "github.com/ip7z/7zip/releases/download/", "/S"),
        ["everything"] = new("voidtools.Everything", 6002, "www.voidtools.com/Everything-", "/S"),
        ["winmerge"] = new("WinMerge.WinMerge", 6002, "github.com/WinMerge/winmerge/releases/download/", Inno),
        ["notepadplusplus"] = new("Notepad++.Notepad++", 7601, "github.com/notepad-plus-plus/notepad-plus-plus/releases/download/", "/S"),
        ["sumatrapdf"] = new("SumatraPDF.SumatraPDF", 7601, "www.sumatrapdfreader.org/dl/rel/", "-s -install -all-users"),
        ["winscp"] = new("WinSCP.WinSCP", 7601, "sourceforge.net/projects/winscp/files/WinSCP/", Inno + " /ALLUSERS"),
        ["vlc"] = new("VideoLAN.VLC", 7601, "download.videolan.org/pub/videolan/vlc/", "/S"),
        ["putty"] = new("PuTTY.PuTTY", 7601, "the.earth.li/~sgtatham/putty/"),
        ["winrar"] = new("RARLab.WinRAR", 7601, "www.rarlab.com/rar/", "-s1"),
        ["git"] = new("Git.Git", 14393, "github.com/git-for-windows/git/releases/download/", Inno + " /ALLUSERS"),
        ["firefox"] = new("Mozilla.Firefox", 14393, "download-installer.cdn.mozilla.net/pub/firefox/releases/", "/S /PreventRebootRequired=true"),
        ["firefox-esr"] = new("Mozilla.Firefox.ESR", 14393, "download-installer.cdn.mozilla.net/pub/firefox/releases/", "/S /PreventRebootRequired=true"),
        ["googlechrome"] = new("Google.Chrome", 14393, "dl.google.com/dl/chrome/install/"),
        ["reader-x86"] = new("Adobe.Acrobat.Reader.32-bit", 14393, "ardownload3.adobe.com/pub/adobe/reader/win/AcrobatDC/", "-sfx_nu /sAll /rs /msi"),
        ["reader-x64"] = new("Adobe.Acrobat.Reader.64-bit", 14393, "ardownload3.adobe.com/pub/adobe/acrobat/win/AcrobatDC/", "-sfx_nu /sAll /rs /msi"),
        ["vcredist140-x86"] = new("Microsoft.VCRedist.2015+.x86", 14393, "download.visualstudio.microsoft.com/download/pr/", "/install /quiet /norestart"),
        ["vcredist140-x64"] = new("Microsoft.VCRedist.2015+.x64", 14393, "download.visualstudio.microsoft.com/download/pr/", "/install /quiet /norestart"),
        ["powershell7"] = new("Microsoft.PowerShell", 17763, "download.microsoft.com/download/")
    };

    internal static string Arguments(AppInfo app)
    {
        if (app.Installer == "msi") return "/qn /norestart";
        return Rules[app.ProductId].Arguments ?? throw new InvalidOperationException("È necessaria un’installazione MSI.");
    }

    internal static string Identifier(AppInfo app, int build, bool os64)
    {
        if (app.PerUser || app.LocalOnly || !Rules.TryGetValue(app.ProductId, out var rule))
            throw new NotSupportedException(app.ProductId switch
            {
                "jre8" => "Per Java verifica separatamente licenza e procedura di installazione.",
                _ => "Nessun programma di installazione online approvato per questo prodotto."
            });
        int floor = app.ProductId == "winmerge" && app.Architecture == "x64" ? 7601 : rule.Build;
        if (build < floor || !os64 && app.Architecture == "x64")
            throw new NotSupportedException("La versione corrente non è approvata per questo sistema operativo o questa architettura.");
        if (app.Installer is not ("exe" or "msi") || app.Installer == "exe" && rule.Arguments == null)
            throw new NotSupportedException("Nessun aggiornamento nel formato del programma installato.");
        if (app.ProductId is "firefox" or "firefox-esr")
        {
            if (app.Locale == "" || app.Locale.Any(c => !("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-".Contains(c))))
                throw new NotSupportedException("Impossibile identificare la lingua del browser installato.");
            return rule.Id + (app.Locale == "en-US" ? "" : "." + app.Locale);
        }
        if (app.ProductId == "putty") PuttyMsi.CheckVariant(app);
        if (app.ProductId == "winrar" && (app.Architecture != "x64" || app.Locale is not ("it" or "en")))
            throw new NotSupportedException("Lingua di WinRAR non verificabile. Nessun cambio di lingua automatico.");
        return rule.Id;
    }

    internal static bool AllowedUri(AppInfo app, Uri uri, bool redirect)
    {
        if (!uri.IsAbsoluteUri || uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort ||
            uri.HostNameType != UriHostNameType.Dns || uri.UserInfo != "" || uri.Fragment != "" ||
            !Rules.TryGetValue(app.ProductId, out var rule)) return false;
        string path = uri.GetLeftPart(UriPartial.Path);
        if (app.ProductId == "putty") return !redirect && PuttyMsi.AllowedUri(app, uri);
        if (app.ProductId == "winrar")
            return !redirect && app.Architecture == "x64" && app.Installer == "exe" &&
                app.Locale is "it" or "en" && uri.Query == "" && uri.Host == "www.rarlab.com" &&
                Regex.IsMatch(uri.AbsolutePath, @"\A/rar/winrar-x64-[0-9]+" + (app.Locale == "it" ? "it" : "") + @"\.exe\z");
        if (app.ProductId == "vlc") return path.StartsWith(VlcMirror, StringComparison.Ordinal);
        if (path.StartsWith(rule.Origin, StringComparison.Ordinal) ||
            app.ProductId == "7zip" && (path.StartsWith("https://www.7-zip.org/a/", StringComparison.Ordinal) ||
            path.StartsWith("https://7-zip.org/a/", StringComparison.Ordinal))) return true;
        // Earlier manifests use these publisher paths. Only the matching product's
        // machine installer can be selected, never another asset on the same host.
        if (app.ProductId == "reader-x64" && app.Architecture == "x64" && app.Installer == "exe" &&
            uri.Host == "ardownload2.adobe.com" && uri.Query == "")
            return Regex.IsMatch(uri.AbsolutePath,
                @"\A/pub/adobe/acrobat/win/AcrobatDC/([0-9]{10})/AcroRdrDCx64\1_MUI\.exe\z");
        if (app.ProductId == "powershell7" && app.Architecture is "x86" or "x64" && app.Installer == "msi")
        {
            if (uri.Host == "github.com" && uri.Query == "")
                return Regex.IsMatch(uri.AbsolutePath,
                    @"\A/PowerShell/PowerShell/releases/download/v(7\.6\.[0-9]+)/PowerShell-\1-win-" +
                    app.Architecture + @"\.msi\z");
            // GitHub scopes signed asset redirects by the PowerShell/PowerShell repository ID.
            return redirect && path.StartsWith(
                "https://release-assets.githubusercontent.com/github-production-release-asset/49609581/",
                StringComparison.Ordinal);
        }
        if (!redirect) return false;
        var host = uri.Host;
        if (rule.Origin.StartsWith("https://github.com/", StringComparison.Ordinal))
            return host == "release-assets.githubusercontent.com";
        return app.ProductId switch
        {
            "winscp" => host == "downloads.sourceforge.net" || host.EndsWith(".dl.sourceforge.net", StringComparison.Ordinal),
            "sumatrapdf" => host == "files.sumatrapdfreader.org",
            _ => false
        };
    }

    // An explicitly approved release line avoids accidental migrations to MSIX or preview releases.
    internal static bool VersionInChannel(AppInfo app, string version) =>
        Products.SupportsVersion(app.ProductId, version) &&
        (app.ProductId != "winrar" || Versions.Parse(version).Major >= 7) &&
        (app.ProductId != "powershell7" || version.StartsWith("7.6.", StringComparison.Ordinal));

    internal static PackageInfo Select(AppInfo app, string version, int build, bool os64, string yaml)
    {
        string id = Identifier(app, build, os64);
        if (!VersionInChannel(app, version)) throw new InvalidDataException("Versione del catalogo non valida.");
        return Select(app, version, build, os64, InstallerManifest.Read(yaml, id, version));
    }

    internal static PackageInfo Select(AppInfo app, string version, int build, bool os64, List<InstallerManifest> installers)
    {
        string id = Identifier(app, build, os64);
        if (!VersionInChannel(app, version)) throw new InvalidDataException("Versione del catalogo non valida.");
        var matches = installers.Where(entry =>
            entry.Architecture == app.Architecture && entry.Scope == "machine" &&
            (entry.InstallerType is "msi" or "wix") == (app.Installer == "msi") &&
            (entry.UpgradeBehavior is "" or "install" ||
                app.ProductId == "putty" && entry.UpgradeBehavior == "uninstallPrevious") && !entry.HasDependencies &&
            !entry.UnsupportedOSArchitectures.Contains(os64 ? "x64" : "x86", StringComparer.OrdinalIgnoreCase) &&
            MatchesLocale(app, entry)).ToList();
        if (matches.Count != 1)
            throw new NotSupportedException("Non è stato trovato un aggiornamento univoco per formato, architettura e lingua.");
        var selected = matches[0];
        if (selected.MinimumOSVersion != "" && (!Version.TryParse(selected.MinimumOSVersion, out var minimum) ||
            minimum.Build < 0 || minimum.Build > build || minimum.Build == build && minimum.Revision > 0))
            throw new NotSupportedException("Il pacchetto richiede Windows " + selected.MinimumOSVersion + " o versioni successive.");
        var source = selected.InstallerUrl;
        if (app.ProductId == "vlc")
        {
            string origin = Rules[app.ProductId].Origin;
            if (!source.StartsWith(origin, StringComparison.Ordinal))
                throw new InvalidDataException("Indirizzo di VideoLAN non riconosciuto.");
            source = VlcMirror + source.Substring(origin.Length);
        }
        var url = new Uri(source);
        if (!AllowedUri(app, url, false))
            throw new InvalidDataException("L’indirizzo di download non è tra quelli autorizzati per il prodotto.");
        if (!url.AbsolutePath.EndsWith("." + app.Installer, StringComparison.OrdinalIgnoreCase) &&
            !(app.ProductId == "winscp" && url.AbsolutePath.EndsWith("." + app.Installer + "/download", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("Formato del file del produttore inatteso.");

        if (app.ProductId == "winrar")
        {
            var release = Versions.Parse(version);
            var digits = FormattableString.Invariant($"{release.Major}{release.Minor:00}");
            if (release.Build != 0 || release.Revision != 0 || selected.InstallerType != "exe" ||
                url.AbsolutePath != "/rar/winrar-x64-" + digits + (app.Locale == "it" ? "it" : "") + ".exe")
                throw new InvalidDataException("La versione o la lingua del file WinRAR non corrisponde al manifesto.");
        }
        string display = selected.DisplayVersion == "" ? version : selected.DisplayVersion;
        if (!Products.SupportsVersion(app.ProductId, display))
            throw new NotSupportedException("Versione non confrontabile con quella registrata in Windows.");
        return new PackageInfo
        {
            Id = app.PackageId, Version = display, CatalogVersion = version, FileName = "installer." + app.Installer,
            Source = source, Hash = selected.InstallerSha256,
            Notes = app.ProductId == "putty" ? PuttyMsi.Approval(app, selected, version) : id
        };
    }

    private static bool MatchesLocale(AppInfo app, InstallerManifest entry)
    {
        if (entry.InstallerLocale != "" &&
            !string.Equals(entry.InstallerLocale, app.Locale, StringComparison.OrdinalIgnoreCase)) return false;
        if (app.ProductId is "firefox" or "firefox-esr")
            return entry.InstallerUrl.IndexOf("/" + app.Locale + "/", StringComparison.OrdinalIgnoreCase) >= 0;
        return app.ProductId != "winrar" || entry.InstallerLocale != "";
    }
}
