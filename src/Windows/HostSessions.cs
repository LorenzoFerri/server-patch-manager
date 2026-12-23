using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using ServerPatch.Core;

namespace ServerPatch.Windows;

/// <summary>Read local WTS users without relying on station names or display language.</summary>
internal static class HostSessions
{
    internal enum Field { UserName = 5, ConnectState = 8, ClientProtocolType = 16 }

    private const int Disconnected = 4, Listen = 6, Rdp = 2;

    // WTS_SESSION_INFOW. The station name pointer is part of the native layout only.
    [StructLayout(LayoutKind.Sequential)]
    internal struct SessionInfo
    {
        public int SessionId;
        public IntPtr StationName;
        public int State;
    }

    [DllImport("wtsapi32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool WTSEnumerateSessionsW(
        IntPtr server, int reserved, int version, out IntPtr sessions, out int count);

    [DllImport("wtsapi32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool WTSQuerySessionInformationW(
        IntPtr server, int session, Field property, out IntPtr data, out int bytes);

    [DllImport("wtsapi32.dll", ExactSpelling = true)]
    private static extern void WTSFreeMemory(IntPtr data);

    private static IEnumerable<SessionInfo> Enumerate()
    {
        if (!WTSEnumerateSessionsW(IntPtr.Zero, 0, 1, out var data, out var count))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Impossibile elencare le sessioni interattive.");
        try
        {
            if (data == IntPtr.Zero || count < 1)
                throw new InvalidDataException("Windows ha restituito una tabella delle sessioni vuota.");

            int size = Marshal.SizeOf<SessionInfo>();
            for (int i = 0; i < count; i++)
                yield return Marshal.PtrToStructure<SessionInfo>(IntPtr.Add(data, checked(i * size)));
        }
        finally
        {
            if (data != IntPtr.Zero) WTSFreeMemory(data);
        }
    }

    private static int Query(int id, Field field)
    {
        if (!WTSQuerySessionInformationW(IntPtr.Zero, id, field, out var data, out var bytes))
            throw new Win32Exception(Marshal.GetLastWin32Error(), $"Impossibile leggere il campo WTS {field}.");
        try { return Decode(field, data, bytes); }
        finally { if (data != IntPtr.Zero) WTSFreeMemory(data); }
    }

    internal static int Decode(Field field, IntPtr data, int bytes)
    {
        if (data == IntPtr.Zero) throw new InvalidDataException($"Dati WTS assenti per il campo {field}.");
        // Test for a nonempty, terminated UTF-16 name without retaining account names.
        return field switch
        {
            Field.UserName when bytes >= 2 && bytes % 2 == 0 && Marshal.ReadInt16(data, bytes - 2) == 0 =>
                Marshal.ReadInt16(data) == 0 ? 0 : 1,
            Field.ClientProtocolType when bytes == 2 => (ushort)Marshal.ReadInt16(data),
            Field.ConnectState when bytes == 4 => Marshal.ReadInt32(data),
            _ => throw new InvalidDataException($"Dati WTS non validi per il campo {field}.")
        };
    }

    internal static bool IsDisconnectedRdp(int state, int protocol) => state == Disconnected && protocol == Rdp;

    public static void Read(HostSnapshot host) => Read(host, Enumerate(), Query);

    internal static void Read(HostSnapshot host, IEnumerable<SessionInfo> sessions, Func<int, Field, int> query)
    {
        host.ActiveSessions = host.DisconnectedRdp = -1;
        int active = 0, disconnected = 0;
        foreach (var row in sessions)
        {
            // Session zero is reserved for services on every supported system.
            if (row.SessionId == 0 || row.State == Listen) continue;
            if (row.SessionId < 0 || row.State is < 0 or > 9)
                throw new InvalidDataException("Sessione WTS non riconosciuta.");

            if (query(row.SessionId, Field.UserName) == 0)
            {
                if (row.State is 0 or Disconnected)
                    throw new InvalidDataException("Impossibile identificare l’utente di una sessione autenticata.");
                continue;
            }
            // Only a confirmed RDP session that is still disconnected can use the exception.
            if (row.State == Disconnected &&
                IsDisconnectedRdp(row.State, query(row.SessionId, Field.ClientProtocolType)) &&
                query(row.SessionId, Field.ConnectState) == Disconnected)
                disconnected++;
            else
                active++;
        }
        host.ActiveSessions = active;
        host.DisconnectedRdp = disconnected;
    }
}
