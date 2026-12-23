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

/// <summary>Wait for SCM events at boot. Never start or modify a service.</summary>
public sealed class HostReadiness : IReadiness
{
    private const int ScManagerConnect = 1;
    private const int ServiceQueryStatus = 4;
    private const int StatusChange = 2;
    private const int Running = 4;

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void OnStatus(uint notification, IntPtr context);

    private sealed class ServiceHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        private ServiceHandle() : base(true) { }
        protected override bool ReleaseHandle() => CloseServiceHandle(handle);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatus
    {
        public uint Type, State, Accepted, ExitCode, ServiceExitCode, Checkpoint, WaitHint;
    }

    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern ServiceHandle OpenSCManagerW(IntPtr computer, IntPtr database, int access);

    [DllImport("advapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ServiceHandle OpenServiceW(ServiceHandle manager, string name, int access);

    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool QueryServiceStatus(ServiceHandle service, out ServiceStatus status);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern bool CloseServiceHandle(IntPtr handle);

    [DllImport("sechost.dll", ExactSpelling = true)]
    private static extern int SubscribeServiceChangeNotifications(
        ServiceHandle service, int type, OnStatus callback, IntPtr context, out IntPtr subscription);

    [DllImport("sechost.dll", ExactSpelling = true)]
    private static extern void UnsubscribeServiceChangeNotifications(IntPtr subscription);

    public void WaitForServices(Job job)
    {
        var critical = job.Baseline.RunningServices.Where(Safety.Critical)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (critical.Length == 0) return;

        using var manager = OpenSCManagerW(IntPtr.Zero, IntPtr.Zero, ScManagerConnect);
        if (manager.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());

        using var changed = new AutoResetEvent(false);
        OnStatus signal = (_, _) => changed.Set();
        var handles = new Dictionary<string, ServiceHandle>();
        var subscriptions = new List<IntPtr>();
        try
        {
            foreach (var name in critical)
            {
                var service = OpenServiceW(manager, name, ServiceQueryStatus);
                if (service.IsInvalid)
                    throw new Win32Exception(Marshal.GetLastWin32Error(), $"Cannot open service {name}.");
                handles.Add(name, service);
                int error = SubscribeServiceChangeNotifications(service, StatusChange, signal, IntPtr.Zero, out var token);
                if (error != 0) throw new Win32Exception(error, $"Cannot monitor service {name}.");
                subscriptions.Add(token);
            }

            // Subscribe before reading the first snapshot, so a transition cannot be lost.
            WaitUntilRunning(() => handles.Where(pair =>
            {
                if (!QueryServiceStatus(pair.Value, out var status))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), $"Cannot query service {pair.Key}.");
                return status.State != Running;
            }).Select(pair => pair.Key).ToArray(), changed, TimeSpan.FromMinutes(5));
        }
        finally
        {
            // Unsubscribe drains native callbacks before the event and delegate are released.
            foreach (var token in subscriptions) UnsubscribeServiceChangeNotifications(token);
            GC.KeepAlive(signal);
            foreach (var handle in handles.Values) handle.Dispose();
        }
    }

    internal static void WaitUntilRunning(Func<string[]> pending, WaitHandle changed, TimeSpan limit)
    {
        var elapsed = Stopwatch.StartNew();
        while (true)
        {
            var missing = pending();
            if (missing.Length == 0) return;
            var remaining = limit - elapsed.Elapsed;
            if (remaining <= TimeSpan.Zero || !changed.WaitOne(remaining))
                throw new TimeoutException("Services still unavailable after boot: " + string.Join(", ", missing));
        }
    }
}
