namespace ServerPatch.Core;

// Build numbers are shared by some client and server editions. Safety also
// requires a verified server role, installation type and fresh machine checks.
public static class ServerCapabilities
{
    public const string FrameworkLimit =
        "Application upgrades need .NET Framework 4.8. Server 2008 SP2 supports 4.6.2. Windows updates are separate.";

    public static bool MaintenanceBuild(int build) =>
        build is 6002 or 6003 or 7601 or 9200 or 9600 or 14393 or 17763 or 20348 or 26100;

    // Windows workstations are also useful for package preparation.
    public static bool CanRunChocolatey(int build) => build >= 7601;

    public static string PackageIssue(int build, int frameworkRelease, int powerShellMajor, bool registered)
    {
        if (!CanRunChocolatey(build)) return FrameworkLimit;
        if (frameworkRelease < 528040) return "Chocolatey CLI 2.x requires .NET Framework 4.8 or later.";
        if (powerShellMajor < 2) return "Windows PowerShell 2.0 or later is required for Chocolatey packages.";
        if (!registered) return "Machine-wide Chocolatey CLI not detected. Check setup and ChocolateyInstall.";
        return "";
    }
}
