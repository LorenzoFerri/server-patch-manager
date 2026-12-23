namespace ServerPatch.Core;

// Build numbers are shared by some client and server editions. Safety also
// requires a verified server role, installation type and fresh machine checks.
public static class ServerCapabilities
{
    public const string FrameworkLimit =
        "Gli archivi Chocolatey richiedono .NET Framework 4.8. Gli aggiornamenti online usano direttamente il programma di installazione del produttore.";

    public static bool MaintenanceBuild(int build) =>
        build is 6002 or 6003 or 7601 or 9200 or 9600 or 14393 or 17763 or 20348 or 26100;

    // Windows workstations are also useful for package preparation.
    public static bool CanRunChocolatey(int build) => build >= 7601;

    public static string PackageIssue(int build, int frameworkRelease, int powerShellMajor, bool registered)
    {
        if (!CanRunChocolatey(build)) return FrameworkLimit;
        if (frameworkRelease < 528040) return "Chocolatey CLI 2.x richiede .NET Framework 4.8 o successivo.";
        if (powerShellMajor < 2) return "I pacchetti Chocolatey richiedono Windows PowerShell 2.0 o successivo.";
        if (!registered) return "Chocolatey CLI non risulta installato per tutti gli utenti. Controlla l’installazione e la variabile ChocolateyInstall.";
        return "";
    }
}
