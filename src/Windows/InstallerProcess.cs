using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace ServerPatch.Windows;

// A self-extractor can return before its setup program has finished. Track the
// verified executable and its descendants from their first instruction.
internal static class InstallerProcess
{
    internal sealed class PendingException : IOException
    {
        internal PendingException(string directory, Exception cause) : base(
            "Chiusura dei processi di installazione non confermata. " +
            "Verifica l’intervento e la cartella protetta " + directory + ".", cause) { }
    }

    internal static int Run(ProcessStartInfo command)
    {
        const int associateCompletionPort = 7;
        const uint suspended = 0x4, noWindow = 0x08000000;
        using var port = CreateIoCompletionPort(new IntPtr(-1), IntPtr.Zero, UIntPtr.Zero, 1);
        if (port.IsInvalid) throw new Win32Exception();
        using var job = CreateJobObjectW(IntPtr.Zero, null);
        if (job.IsInvalid) throw new Win32Exception();
        var association = new CompletionPort { Key = new IntPtr(1), Port = port.DangerousGetHandle() };
        if (!SetInformationJobObject(job, associateCompletionPort, ref association, Marshal.SizeOf<CompletionPort>()))
            throw new Win32Exception();

        var startup = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>() };
        var arguments = new StringBuilder($"\"{command.FileName}\" {command.Arguments}");
        if (!CreateProcessW(command.FileName, arguments, IntPtr.Zero, IntPtr.Zero, false, suspended | noWindow,
            IntPtr.Zero, command.WorkingDirectory, ref startup, out var child))
            throw new Win32Exception();
        using var process = new SafeFileHandle(child.Process, true);
        using var thread = new SafeFileHandle(child.Thread, true);
        // Nested jobs can be refused, notably on Server 2008 R2. Never run untracked.
        if (!AssignProcessToJobObject(job, process) || ResumeThread(thread) == uint.MaxValue)
        {
            int error = Marshal.GetLastWin32Error();
            // Only the newly created, still-suspended process can reach this call.
            if (!TerminateProcess(process, 1) || WaitForSingleObject(process, 5000) != 0)
                throw new PendingException(command.WorkingDirectory, new Win32Exception(error));
            throw new Win32Exception(error, $"Impossibile avviare l’installazione controllata (Windows {error}).");
        }

        // No kill-on-close. On loss of the completion notification, leave the
        // installer and its protected staging directory intact for manual review.
        try { WaitForCompletion(port, process); }
        catch (Exception e) when (e is Win32Exception or TimeoutException)
        {
            throw new PendingException(command.WorkingDirectory, e);
        }
        if (!GetExitCodeProcess(process, out int code)) throw new Win32Exception();
        return code;
    }

    private static void WaitForCompletion(SafeFileHandle port, SafeFileHandle process)
    {
        const uint activeProcessZero = 4, waitTimeout = 258;
        var clock = Stopwatch.StartNew();
        uint Remaining()
        {
            long remaining = 300000 - clock.ElapsedMilliseconds;
            return remaining > 0 ? (uint)remaining : throw new TimeoutException();
        }
        while (true)
        {
            if (!GetQueuedCompletionStatus(port, out uint message, out _, out _, Remaining()))
                throw new Win32Exception();
            if (message == activeProcessZero) break;
        }
        uint status = WaitForSingleObject(process, Remaining());
        if (status == waitTimeout) throw new TimeoutException();
        if (status != 0) throw new Win32Exception();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CompletionPort { internal IntPtr Key, Port; }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        internal int Size;
        internal IntPtr Reserved, Desktop, Title;
        internal int X, Y, Width, Height, Columns, Rows, Fill, Flags;
        internal short ShowWindow, ReservedSize;
        internal IntPtr ReservedData, Input, Output, Error;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInfo { internal IntPtr Process, Thread; internal int ProcessId, ThreadId; }

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateIoCompletionPort(IntPtr file, IntPtr port, UIntPtr key, uint threads);
    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateJobObjectW(IntPtr attributes, string name);
    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool SetInformationJobObject(SafeFileHandle job, int type, ref CompletionPort port, int size);
    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CreateProcessW(string file, StringBuilder commandLine, IntPtr processAttributes,
        IntPtr threadAttributes, bool inheritHandles, uint flags, IntPtr environment, string directory,
        ref StartupInfo startup, out ProcessInfo child);
    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job, SafeFileHandle process);
    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern uint ResumeThread(SafeFileHandle thread);
    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool TerminateProcess(SafeFileHandle process, uint exitCode);
    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool GetQueuedCompletionStatus(SafeFileHandle port, out uint message,
        out UIntPtr key, out IntPtr overlapped, uint milliseconds);
    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern uint WaitForSingleObject(SafeFileHandle handle, uint milliseconds);
    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool GetExitCodeProcess(SafeFileHandle process, out int exitCode);
}
