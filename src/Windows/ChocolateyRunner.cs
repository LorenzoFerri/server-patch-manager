using System;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace ServerPatch.Windows;

public interface IChocolateyRunner
{
    CliResult Run(params string[] args);
}

public sealed class CliResult
{
    public int ExitCode { get; }
    public string Output { get; }
    public string Error { get; }

    public CliResult(int exitCode, string output = "", string error = "")
    {
        ExitCode = exitCode;
        Output = output;
        Error = error;
    }
}

public sealed class ChocolateyRunner : IChocolateyRunner
{
    private readonly Lazy<string> installRoot = new(ResolveRoot);

    // .NET Framework has no ProcessStartInfo.ArgumentList. A quoted Windows
    // argument must double the backslashes immediately before its closing quote.
    internal static string Quote(string arg)
    {
        if (arg.Any(char.IsControl) || arg.Contains("\""))
            throw new ArgumentException("Invalid Chocolatey argument.");
        return "\"" + arg + new string('\\', arg.Length - arg.TrimEnd('\\').Length) + "\"";
    }

    public CliResult Run(params string[] args) => Execute(installRoot.Value, args);

    private static string ResolveRoot()
    {
        var root = Environment.GetEnvironmentVariable("ChocolateyInstall", EnvironmentVariableTarget.Machine);
        if (string.IsNullOrWhiteSpace(root) || Path.GetPathRoot(root)?.Length != 3 || root[1] != ':')
            throw new InvalidOperationException("Install Chocolatey CLI 2.x for this machine before managing applications.");

        // In CLI 1.x, 'list' can search a remote feed. Reject it before querying inventory.
        var result = Execute(root, "--version");
        if (result.ExitCode != 0 || !Version.TryParse(result.Output.Trim(), out var version) || version.Major != 2)
            throw new InvalidOperationException("Chocolatey CLI 2.x is required for application management.");
        return root;
    }

    private static CliResult Execute(string root, params string[] args)
    {
        var binary = Path.Combine(root, "bin", "choco.exe");
        if (!File.Exists(binary)) throw new FileNotFoundException("Chocolatey CLI was not found.", binary);
        var start = new ProcessStartInfo
        {
            FileName = binary,
            WorkingDirectory = root,
            Arguments = string.Join(" ", args.Select(Quote)),
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true
        };
        start.EnvironmentVariables["ChocolateyInstall"] = root;
        using var process = Process.Start(start);
        process.StandardInput.Close();
        // Drain both pipes concurrently and retain the maintenance lock until exit.
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        return new CliResult(process.ExitCode, output.GetAwaiter().GetResult(), error.GetAwaiter().GetResult());
    }
}
