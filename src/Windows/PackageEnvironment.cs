using System;
using System.IO;
using System.Security;
using Microsoft.Win32;
using ServerPatch.Core;

namespace ServerPatch.Windows;

// This cheap inspection never launches an installer or CLI. The actual CLI and
// package versions are checked by the adapter only for application operations.
internal static class PackageEnvironment
{
    internal static string InstallRoot =>
        Environment.GetEnvironmentVariable("ChocolateyInstall", EnvironmentVariableTarget.Machine);

    internal static string Inspect(int build) => Inspect(build, out _);

    internal static string Inspect(int build, out bool canInstall)
    {
        canInstall = false;
        if (!ServerCapabilities.CanRunChocolatey(build)) return ServerCapabilities.FrameworkLimit;
        try
        {
            using var framework = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full");
            int release = framework?.GetValue("Release") as int? ?? 0;
            var root = InstallRoot;
            bool registered = !string.IsNullOrWhiteSpace(root) && root.Length >= 3 &&
                root[1] == ':' && root[2] == '\\' && Path.GetPathRoot(root)?.Length == 3 &&
                File.Exists(Path.Combine(root, "bin", "choco.exe"));
            int powerShell = PowerShellMajor();
            if (string.IsNullOrEmpty(root) && ServerCapabilities.PackageIssue(build, release, powerShell, true) == "")
            {
                // A missing registration is not permission to overwrite an orphaned installation.
                var parent = new DirectoryInfo(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData));
                canInstall = parent.GetFileSystemInfos("chocolatey").Length == 0;
            }
            return ServerCapabilities.PackageIssue(build, release, powerShell, registered);
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException
            or ArgumentException or NotSupportedException)
        {
            return $"Cannot confirm application prerequisites (0x{ex.HResult:X8}).";
        }
    }

    private static int PowerShellMajor()
    {
        if (!File.Exists(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe")))
            return 0;
        // Windows PowerShell stores 2.x and 3.x-5.x registrations under different engine keys.
        int major = 0;
        foreach (var engine in new[] { "1", "3" })
        {
            using var key = Registry.LocalMachine.OpenSubKey(
                $@"SOFTWARE\Microsoft\PowerShell\{engine}\PowerShellEngine");
            if (Version.TryParse(key?.GetValue("PowerShellVersion") as string, out var version))
                major = Math.Max(major, version.Major);
        }
        return major;
    }
}
