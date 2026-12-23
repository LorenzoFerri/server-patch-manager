using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using ServerPatch.Core;

namespace ServerPatch.Windows;

// Oracle's WinGet EXE may require removing the existing runtime. Only compare
// versions. Keep installer URLs and hashes out of the result and install policy.
internal static class OracleJre
{
    internal static string Identifier(AppInfo app, bool os64)
    {
        if (app.ProductId != "jre8" || app.PerUser || app.LocalOnly || string.IsNullOrWhiteSpace(app.Key) ||
            app.Key == app.PackageId || app.Channel != "stable" || app.Locale != "" ||
            app.Architecture is not ("x86" or "x64") || !os64 && app.Architecture == "x64" ||
            app.PackageId != Products.VariantId(app) || !Products.PublisherMatches(app.ProductId, app.Publisher) ||
            !Products.SupportsVersion(app.ProductId, app.Version))
            throw new NotSupportedException("Il confronto richiede Oracle JRE 8 installato per tutti gli utenti. Verifica la licenza Oracle.");
        return "Oracle.JavaRuntimeEnvironment";
    }

    internal static PackageInfo VersionInfo(AppInfo app, string version, List<InstallerManifest> entries)
    {
        var matches = entries.Where(e => e.Architecture == app.Architecture && e.Scope == "machine" &&
            e.InstallerType == "exe" && e.InstallerLocale == "").ToList();
        if (matches.Count != 1)
            throw new InvalidDataException("Nessuna variante univoca di Oracle JRE 8 per l’architettura installata.");
        var entry = matches[0];
        if (!Products.SupportsVersion("jre8", version) ||
            entry.DisplayVersion != "" && !Versions.Same(version, entry.DisplayVersion) ||
            !Regex.IsMatch(entry.InstallerUrl,
                @"\Ahttps://javadl\.oracle\.com/webapps/download/AutoDL\?BundleId=[0-9]+_[a-fA-F0-9]{32}\z"))
            throw new InvalidDataException("Versione o indirizzo del pacchetto Oracle JRE 8 non riconosciuto.");
        return new PackageInfo { Id = app.PackageId, Version = version, CatalogVersion = version };
    }
}
