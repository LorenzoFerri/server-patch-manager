using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using ServerPatch.Core;

namespace ServerPatch.Windows;

/// <summary>Enumerate only signed-in users on this machine. Session names are localized.</summary>
internal static class HostSessions
{
    private const int SessionInfoLevel1 = 2;
    private const int ClientProtocolType = 16;
    private const int Disconnected = 4;
    private const short Rdp = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct SessionInfo
    {
        public uint EnvironmentId;
        public int State;
        public int SessionId;
        public IntPtr SessionName, HostName, UserName, DomainName, FarmName;
    }

    [DllImport("wtsapi32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool WTSEnumerateSessionsExW(
        IntPtr server, ref int level, int filter, out IntPtr sessions, out int count);

    [DllImport("wtsapi32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool WTSFreeMemoryExW(int type, IntPtr sessions, int count);

    [DllImport("wtsapi32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool WTSQuerySessionInformationW(
        IntPtr server, int session, int property, out IntPtr data, out int bytes);

    [DllImport("wtsapi32.dll", ExactSpelling = true)]
    private static extern void WTSFreeMemory(IntPtr data);

    private static short Protocol(int sessionId)
    {
        if (!WTSQuerySessionInformationW(IntPtr.Zero, sessionId, ClientProtocolType, out var data, out var bytes))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not check the session protocol.");

        try
        {
            if (bytes < sizeof(short) || data == IntPtr.Zero)
                throw new InvalidOperationException("The session protocol is missing.");
            return Marshal.ReadInt16(data);
        }
        finally
        {
            WTSFreeMemory(data);
        }
    }

    internal static bool IsDisconnectedRdp(int state, int protocol) => state == Disconnected && protocol == Rdp;

    public static void Read(HostSnapshot host)
    {
        int level = 1;
        if (!WTSEnumerateSessionsExW(IntPtr.Zero, ref level, 0, out var data, out var count))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not enumerate interactive sessions.");

        try
        {
            if (data == IntPtr.Zero || count < 1)
                throw new InvalidOperationException("Windows returned an empty session table.");

            int size = Marshal.SizeOf<SessionInfo>();
            int active = 0, disconnected = 0;
            for (int i = 0; i < count; i++)
            {
                var row = Marshal.PtrToStructure<SessionInfo>(IntPtr.Add(data, checked(i * size)));
                if (row.UserName == IntPtr.Zero || Marshal.ReadInt16(row.UserName) == 0)
                    continue;
                int protocol = row.State == Disconnected ? Protocol(row.SessionId) : -1;
                if (IsDisconnectedRdp(row.State, protocol))
                    disconnected++;
                else
                    active++;
            }
            host.ActiveSessions = active;
            host.DisconnectedRdp = disconnected;
        }
        finally
        {
            if (data != IntPtr.Zero) WTSFreeMemoryExW(SessionInfoLevel1, data, count);
        }
    }
}
