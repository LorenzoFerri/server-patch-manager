using System;
using System.Net;
using ServerPatch.Core;
using ServerPatch.Windows;

namespace ServerPatch;

// One composition root for the desktop, task workers and end-to-end Windows lab.
internal sealed class AppSession : IDisposable
{
    private readonly AcronisBackup backup;
    public WindowsScheduler Scheduler { get; }
    public Maintenance Maintenance { get; }
    public ConsoleService Service { get; }

    public static void ConfigureTransport()
    {
        // Older .NET installations default to TLS 1.0. Respect modern OS defaults.
        if ((int)ServicePointManager.SecurityProtocol != 0)
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
    }

    public AppSession(FileStore store, WindowsInventory inventory, OnlineUpdates online)
    {
        var clock = new SystemClock();
        var host = new WindowsHost();
        var updates = new WindowsUpdates();
        Scheduler = new WindowsScheduler(store.Root);
        var reports = new Reports(store.Root);
        var journal = new JobJournal(store, reports, clock);
        Maintenance = new Maintenance(store, clock, host, new HostReadiness(), Scheduler, updates,
            inventory, journal, online);
        backup = new AcronisBackup(clock);
        var logs = new SessionLogs(clock);
        var inspection = new ServerInspection(clock, host, inventory, updates, backup, journal);
        var library = new SoftwareLibrary(store, new ApplicationCatalog(inventory, online), journal);
        Service = new ConsoleService(inspection, library, Maintenance, store, reports, logs, logs);
    }

    public void Dispose() => backup.Dispose();
}
