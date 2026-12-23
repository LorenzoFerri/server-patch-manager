using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;

namespace ServerPatch.Windows;

internal static class HostFiles
{
    [DllImport("netapi32.dll", ExactSpelling = true)]
    private static extern int NetFileEnum(IntPtr server, IntPtr path, IntPtr user, int level,
        out IntPtr buffer, uint preferredLength, out uint read, out uint total, IntPtr resume);

    [DllImport("netapi32.dll", ExactSpelling = true)]
    private static extern int NetApiBufferFree(IntPtr buffer);

    internal static int OpenCount()
    {
        // Local server, all resources and users, FILE_INFO_2 (IDs only), MAX_PREFERRED_LENGTH.
        int status = NetFileEnum(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 2, out var buffer,
            uint.MaxValue, out var read, out var total, IntPtr.Zero);
        try { return CompleteCount(status, buffer, read, total); }
        finally { if (buffer != IntPtr.Zero) NetApiBufferFree(buffer); }
    }

    internal static int CompleteCount(int status, IntPtr buffer, uint read, uint total)
    {
        // The total is only an estimate. Never authorize a restart from a partial response.
        if (status != 0) throw new Win32Exception(status, "Impossibile elencare tutti i file aperti in rete.");
        if ((read != 0 && buffer == IntPtr.Zero) || (read == 0 && total != 0))
            throw new InvalidDataException("Windows ha restituito dati incoerenti sui file aperti.");
        return checked((int)read);
    }
}
