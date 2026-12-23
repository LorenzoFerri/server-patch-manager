using System;
using System.Linq;
using ServerPatch.Core;
using ServerPatch.Windows;

namespace ServerPatch.Tests;

internal static class OriginTests
{
    public static void Run()
    {
        var catalog = Products.Catalog();
        var reader = catalog.Single(a => a.ProductId == "reader-x64");
        var reader32 = catalog.Single(a => a.ProductId == "reader-x86");
        var shell = catalog.Single(a => a.ProductId == "powershell7" && a.Architecture == "x64");
        var shell32 = catalog.Single(a => a.ProductId == "powershell7" && a.Architecture == "x86");

        static bool Allowed(AppInfo app, string url, bool redirect = false) =>
            OnlineRules.AllowedUri(app, new Uri(url), redirect);

        const string adobe = "https://ardownload2.adobe.com/pub/adobe/acrobat/win/AcrobatDC/9900199999/AcroRdrDCx649900199999_MUI.exe";
        Check.True(Allowed(reader, adobe), "Reader x64 publisher installer");
        Check.True(!Allowed(reader32, adobe) && !Allowed(shell, adobe), "Original product and architecture required");
        Check.True(!Allowed(reader, adobe.Replace("/acrobat/", "/reader/")), "Different Adobe product path");
        Check.True(!Allowed(reader, adobe.Replace("99999_MUI", "99998_MUI")), "Installer and directory versions disagree");
        Check.True(!Allowed(reader, adobe.Replace("ardownload2.", "ardownload1.")), "Unknown Adobe domain");
        Check.True(!Allowed(reader, adobe.Replace("https:", "http:")), "No unencrypted Reader download");

        const string github = "https://github.com/PowerShell/PowerShell/releases/download/v7.6.999/PowerShell-7.6.999-win-x64.msi";
        Check.True(Allowed(shell, github) && Allowed(shell32, github.Replace("x64", "x86")), "PowerShell MSI variants");
        Check.True(!Allowed(shell32, github) && !Allowed(reader, github), "No architecture or product substitution");
        Check.True(!Allowed(shell, github.Replace("7.6.", "7.7.")), "Different PowerShell release line");
        Check.True(!Allowed(shell, github.Replace("v7.6.999", "v7.6.998")), "Tag and installer must match");
        Check.True(!Allowed(shell, github.Replace("/PowerShell/", "/Other/")), "No third-party repository");
        Check.True(!Allowed(shell, github.Replace(".msi", ".msixbundle")), "Only the selected MSI installer");
        Check.True(!Allowed(shell, github + "?asset=other"), "No custom publisher query");
        Check.True(!Allowed(shell, github.Replace("github.com", "github.com.example.org")), "Exact GitHub authority");

        const string cdn = "https://release-assets.githubusercontent.com/github-production-release-asset/49609581/asset?signature=example";
        Check.True(Allowed(shell, cdn, true) && !Allowed(shell, cdn), "Signed GitHub URL is redirect-only");
        Check.True(!Allowed(shell, cdn.Replace("/49609581/", "/496095810/"), true), "Exact repository ID");
        Check.True(!Allowed(reader, cdn, true), "Reader downloads cannot redirect to GitHub");
    }
}
