using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;
using ServerPatch.Core;

namespace ServerPatch.Windows;

/// <summary>Watch the local Service Control Manager at boot without modifying any service.</summary>
public sealed class HostReadiness : IReadiness
{
    private const int ScManagerConnect = 1;
    private const int ServiceQueryStatus = 4;
    private const int Running = 4;
    private const uint NotifyRunning = 0x08;
    private const uint NotifyDeletePending = 0x200;
    private const uint WaitIoCompletion = 0xC0;

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void OnStatus(IntPtr notification);

    private sealed class ServiceHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        private ServiceHandle() : base(true) { }
        protected override bool ReleaseHandle() => CloseServiceHandle(handle);
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct ServiceStatus
    {
        public uint Type, State, Accepted, ExitCode, ServiceExitCode, Checkpoint, WaitHint;
    }

    // SERVICE_NOTIFY_2W. SERVICE_STATUS_PROCESS adds two DWORDs after SERVICE_STATUS.
    [StructLayout(LayoutKind.Sequential)]
    internal struct Notification
    {
        public uint Version;
        public IntPtr Callback, Context;
        public int Error;
        public ServiceStatus Status;
        public uint ProcessId, ServiceFlags, Triggered;
        public IntPtr ServiceNames;
    }

    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern ServiceHandle OpenSCManagerW(IntPtr computer, IntPtr database, int access);

    [DllImport("advapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ServiceHandle OpenServiceW(ServiceHandle manager, string name, int access);

    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool QueryServiceStatus(ServiceHandle service, out ServiceStatus status);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern bool CloseServiceHandle(IntPtr handle);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern int NotifyServiceStatusChangeW(ServiceHandle service, uint mask, IntPtr notification);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern uint SleepEx(uint milliseconds, bool alertable);

    public void WaitForServices(Job job)
    {
        string[] names = CriticalServices(job.Baseline.RunningServices);
        if (names.Length == 0) return;
        using var services = new ServiceReader();
        WaitUntilRunning(() => names.Where(name => !services.IsRunning(name)).ToArray(),
            services.AwaitRunning, TimeSpan.FromMinutes(5));
    }

    internal static string[] CriticalServices(IEnumerable<string> baseline)
    {
        var selected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string name in baseline)
        {
            if (string.IsNullOrWhiteSpace(name) || name.Length > 256 || name.Contains("/") ||
                name.Contains("\\") || name.Any(char.IsControl))
                throw new InvalidOperationException("Nome di servizio non valido nell’elenco di riferimento per l’avvio.");
            if (Safety.Critical(name)) selected.Add(name);
        }
        return selected.ToArray();
    }

    internal static void WaitUntilRunning(Func<string[]> pending, Func<string, TimeSpan, bool> awaitRunning, TimeSpan limit)
    {
        var elapsed = Stopwatch.StartNew();
        var missing = pending();
        while (missing.Length != 0)
        {
            // All must run. Watch just one missing service, then recheck the entire set
            // since another service could have started or stopped during the wait.
            var remaining = limit - elapsed.Elapsed;
            if (remaining <= TimeSpan.Zero || !awaitRunning(missing[0], remaining))
            {
                if (remaining > TimeSpan.Zero) missing = pending();
                if (missing.Length == 0) return;
                throw new TimeoutException("Servizi ancora non disponibili dopo l’avvio · " + string.Join(", ", missing));
            }
            missing = pending();
        }
    }

    internal sealed class ServiceReader : IDisposable
    {
        private readonly ServiceHandle manager;

        internal ServiceReader()
        {
            manager = OpenSCManagerW(IntPtr.Zero, IntPtr.Zero, ScManagerConnect);
            if (manager.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        public void Dispose() => manager.Dispose();

        private ServiceHandle Open(string name)
        {
            var handle = OpenServiceW(manager, name, ServiceQueryStatus);
            if (handle.IsInvalid)
                throw new Win32Exception(Marshal.GetLastWin32Error(), $"Impossibile aprire il servizio {name}.");
            return handle;
        }

        internal bool IsRunning(string name)
        {
            using var service = Open(name);
            if (!QueryServiceStatus(service, out var status))
                throw new Win32Exception(Marshal.GetLastWin32Error(), $"Impossibile leggere lo stato del servizio {name}.");
            return status.State == Running;
        }

        internal bool AwaitRunning(string name, TimeSpan timeout)
        {
            var elapsed = Stopwatch.StartNew();
            bool fired = false;
            // APCs execute on this thread, possibly inside another SCM call. Never call SCM here.
            OnStatus signal = _ => fired = true;
            var data = new Notification[1];
            data[0].Version = 2;
            data[0].Callback = Marshal.GetFunctionPointerForDelegate(signal);
            Thread.BeginThreadAffinity();
            try
            {
                var pin = GCHandle.Alloc(data, GCHandleType.Pinned);
                try
                {
                    // A fresh registration queues an immediate APC if the service already
                    // reached RUNNING between the previous query and this call.
                    using var service = Open(name);
                    int error = NotifyServiceStatusChangeW(service, NotifyRunning | NotifyDeletePending, pin.AddrOfPinnedObject());
                    if (error != 0) throw new Win32Exception(error, $"Impossibile monitorare il servizio {name}.");

                    while (!fired)
                    {
                        var left = timeout - elapsed.Elapsed;
                        if (left <= TimeSpan.Zero) return false;
                        uint result = SleepEx((uint)Math.Ceiling(left.TotalMilliseconds), true);
                        if (result == 0) return false;
                        if (result != WaitIoCompletion) throw new InvalidOperationException("Esito imprevisto durante l’attesa di una notifica dal gestore dei servizi (SCM).");
                    }

                    if (data[0].Error != 0)
                        throw new Win32Exception(data[0].Error, $"Notifica non riuscita per il servizio {name}.");
                    if ((data[0].Triggered & NotifyDeletePending) != 0)
                        throw new InvalidOperationException($"Il servizio {name} è contrassegnato per l’eliminazione.");
                    return true;
                }
                finally
                {
                    // The service handle has closed, cancelling any outstanding request.
                    // Drain APCs queued before cancellation while the buffer and thunk are live.
                    SleepEx(0, true);
                    GC.KeepAlive(signal);
                    pin.Free();
                }
            }
            finally { Thread.EndThreadAffinity(); }
        }
    }
}
