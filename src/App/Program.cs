using System;
using System.Net;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Forms;
using ServerPatch.Core;
using ServerPatch.Desktop;
using ServerPatch.Windows;

namespace ServerPatch;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT ||
                Environment.Is64BitOperatingSystem != Environment.Is64BitProcess) return 2;
            if (args.Length == 1 && args[0] == "portable-check")
            {
                // Load the actual assemblies without opening a window, creating state or contacting a service.
                foreach (var assembly in new[] { typeof(MainWindow).Assembly, typeof(WindowsHost).Assembly, typeof(Job).Assembly })
                    if (assembly.GetName().Version != Assembly.GetExecutingAssembly().GetName().Version) return 1;
                return Products.Catalog().Count > 0 ? 0 : 1;
            }
            // .NET 4.6.2 on older servers can default to TLS 1.0. Respect OS defaults on modern hosts.
            if ((int)ServicePointManager.SecurityProtocol != 0)
                ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            bool provision = args.Length == 3 && args[0] == "provision";
            if (!provision && args.Length > 0 && !(args.Length == 1 && args[0] == "audit") &&
                !(args.Length == 2 && args[0] is "run" or "boot" or "restart" or "show")) return 2;

            var clock = new SystemClock();
            var store = new FileStore(StoreDirectory.OpenMachine());
            var host = new WindowsHost();
            var updates = new WindowsUpdates();
            var inventory = new WindowsInventory(() => store.ReadSettings().Mappings);
            var runner = new ChocolateyRunner();
            var packages = new ChocolateyPackages(runner, inventory);
            using var online = new OnlineUpdates(inventory, store.Root);
            var feed = new FeedArchive(store, runner);
            if (provision)
            {
                Deployment.ProvisionAsync(store, feed, args[1], args[2]).GetAwaiter().GetResult();
                return 0;
            }
            var scheduler = new WindowsScheduler(store.Root);
            var reports = new Reports(store.Root);
            var journal = new JobJournal(store, reports, clock);
            var maintenance = new Maintenance(store, clock, host, new HostReadiness(), scheduler, packages,
                updates, feed, inventory, journal, online);
            if (args.Length == 2 && args[0] != "show")
            {
                var job = Task.Run(() => maintenance.WorkerAsync(args[0], args[1])).GetAwaiter().GetResult();
                return job.Phase is Phase.Failed or Phase.ReviewRequired ? 1 : 0;
            }

            using var backup = new AcronisBackup(clock);
            var logs = new SessionLogs(clock);
            var inspection = new ServerInspection(clock, host, inventory, updates, backup, journal);
            if (args.Length == 1)
                return inspection.AuditAsync().GetAwaiter().GetResult().Phase == Phase.Completed ? 0 : 1;

            var catalog = new ApplicationCatalog(inventory, packages, feed, online);
            var library = new SoftwareLibrary(store, catalog, journal);
            var service = new ConsoleService(inspection, library, maintenance, store, reports, logs, logs);

            string id = null;
            if (args.Length == 2)
            {
                var job = store.Load(args[1]);
                scheduler.ValidateWorker(job, "show");
                id = job.Id;
                if (!Safety.Active(job.Phase)) scheduler.Remove(job, false);
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using var window = new MainWindow(service, id);
            window.FormClosing += (_, e) =>
            {
                if (maintenance.Completion.IsCompleted) return;
                e.Cancel = true;
                MessageBox.Show(window, "Attendi la fine della manutenzione prima di chiudere la finestra.",
                    window.Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            };
            Application.Run(window);
            maintenance.Completion.GetAwaiter().GetResult();
            return 0;
        }
        catch (Exception ex)
        {
            if (args.Length == 0 && Environment.UserInteractive)
                MessageBox.Show(ex.Message, "Server Patch Manager", MessageBoxButtons.OK, MessageBoxIcon.Error);
            else Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }
}
