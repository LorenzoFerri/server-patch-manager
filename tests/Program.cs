using System;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using System.Reflection;
using System.Threading.Tasks;

namespace ServerPatch.Tests;

internal static class Check
{
    public static int Count { get; private set; }

    public static void True(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
        Count++;
    }

    public static void Equal<T>(T expected, T actual, string message)
    {
        True(EqualityComparer<T>.Default.Equals(expected, actual),
            $"{message}. Expected {expected}, received {actual}");
    }

    public static T Throws<T>(Action action, string message) where T : Exception
    {
        try { action(); }
        catch (T error) { Count++; return error; }
        throw new Exception(message + " (missing " + typeof(T).Name + ")");
    }
}

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length == 2 && args[0] == "--export-archive-2008" ||
            args.Length == 4 && args[0] == "--desktop-archive-2008")
        {
            try { OnlineFixture.LegacyArchive(args); return 0; }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
        if (args.Length == 2 && args[0] is "--launch-test-child" or "--signal-test-event")
            return PublisherInstallerTests.RunProcessFixture(args[0] == "--launch-test-child", args[1]);
        if (args.Length == 2 && args[0] == "--desktop-candidates")
        {
            OnlineFixture.Candidates(args[1]);
            return 0;
        }
        if (args.Length == 2 && args[0] is "--online-fixture" or "--online-current" or "--desktop-install" or
            "--desktop-upgrade-existing" or "--desktop-lab-2008" or "--desktop-archive")
        {
            try { OnlineFixture.Run(args[1], args[0]); return 0; }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
        if (args.Length > 0)
        {
            CultureInfo.DefaultThreadCurrentCulture = CultureInfo.DefaultThreadCurrentUICulture =
                CultureInfo.GetCultureInfo(args[0]);
            Console.WriteLine("Test culture " + CultureInfo.CurrentCulture.Name);
        }
        if (args.Length == 2 && args[1] == "--windows") WindowsSmoke.Run();
        var failed = 0;
        var suites = Assembly.GetExecutingAssembly().GetTypes()
            .Where(t => t.IsClass && t.Name.EndsWith("Tests", StringComparison.Ordinal))
            .OrderBy(t => t.Name);
        foreach (var suite in suites)
        {
            try
            {
                var before = Check.Count;
                var method = suite.GetMethod("Run", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                    ?? throw new MissingMethodException(suite.Name, "Run");
                if (method.Invoke(null, null) is Task task) task.GetAwaiter().GetResult();
                Console.WriteLine($"PASS {suite.Name} ({Check.Count - before} checks)");
            }
            catch (Exception error)
            {
                failed++;
                Console.Error.WriteLine($"FAIL {suite.Name} {error.GetBaseException()}");
            }
        }
        Console.WriteLine($"{Check.Count} checks, {failed} failed suites");
        return failed == 0 && Check.Count > 0 ? 0 : 1;
    }
}
