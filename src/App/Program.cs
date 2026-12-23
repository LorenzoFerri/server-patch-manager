using System;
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
            AppSession.ConfigureTransport();
            if (args.Length > 0 && !(args.Length == 1 && args[0] == "audit") &&
                !(args.Length == 2 && args[0] is "run" or "boot" or "restart" or "show")) return 2;

            var store = new FileStore(StoreDirectory.OpenMachine());
            var inventory = new WindowsInventory();
            using var online = new OnlineUpdates(inventory, store.Root);
            using var session = new AppSession(store, inventory, online);
            var maintenance = session.Maintenance;
            if (args.Length == 2 && args[0] != "show")
            {
                var job = Task.Run(() => maintenance.WorkerAsync(args[0], args[1])).GetAwaiter().GetResult();
                return job.Phase is Phase.Failed or Phase.ReviewRequired ? 1 : 0;
            }

            if (args.Length == 1)
                return session.Service.AuditAsync().GetAwaiter().GetResult().Phase == Phase.Completed ? 0 : 1;

            string id = null;
            if (args.Length == 2)
            {
                var job = store.Load(args[1]);
                session.Scheduler.ValidateWorker(job, "show");
                id = job.Id;
                if (!Safety.Active(job.Phase)) session.Scheduler.Remove(job, false);
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using var window = new MainWindow(session.Service, id);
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
