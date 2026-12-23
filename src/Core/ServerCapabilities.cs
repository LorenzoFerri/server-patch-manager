namespace ServerPatch.Core;

// Build numbers are shared by some client and server editions. Safety also
// requires a verified server role, installation type and fresh machine checks.
public static class ServerCapabilities
{
    public static bool MaintenanceBuild(int build) =>
        build is 6002 or 6003 or 7601 or 9200 or 9600 or 14393 or 17763 or 20348 or 26100;
}
