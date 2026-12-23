using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace ServerPatch.Windows;

// WUA accepts an Automation object with a default (DISPID 0) callback for Begin*.
[ComVisible(true)]
[Guid("a53004bc-021d-42ab-b4a2-b911118bd99f")]
[InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
public interface IUpdateNotification
{
    [DispId(0)]
    void Invoke(object job, object args);
}

[ComVisible(true)]
[ClassInterface(ClassInterfaceType.None)]
[ComDefaultInterface(typeof(IUpdateNotification))]
public sealed class UpdateNotification : IUpdateNotification
{
    private readonly Action<object> receive;

    internal UpdateNotification(Action<object> receive) => this.receive = receive;
    public void Invoke(object job, object args) => receive(args);
}

internal static class WindowsUpdateJob
{
    public static object Run(
        string operation,
        Func<UpdateNotification, UpdateNotification, object> begin,
        Func<dynamic, object> end,
        TimeSpan limit,
        Action<int, int> progress)
    {
        if (limit <= TimeSpan.Zero)
            throw new TimeoutException($"Tempo esaurito prima dell’avvio dell’operazione «{operation}».");

        var observerLock = new object();
        var completed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var finished = new UpdateNotification(_ => completed.TrySetResult(true));
        var changed = new UpdateNotification(args =>
        {
            try
            {
                dynamic snapshot = ((dynamic)args).Progress;
                int percent = snapshot.PercentComplete;
                int index = snapshot.CurrentUpdateIndex;
                lock (observerLock)
                    progress?.Invoke(percent is >= 0 and <= 100 ? percent : -1, index);
            }
            catch (Exception ex)
            {
                // An observer error must never cross the COM callback boundary.
                Trace.TraceWarning("Impossibile comunicare lo stato di avanzamento dell’agente di Windows Update. {0}", ex.Message);
            }
        });

        try
        {
            object job = begin(changed, finished);
            // End and CleanUp must run outside the callback. CleanUp blocks until the job
            // actually finishes, even if our deadline has already elapsed.
            var result = completed.Task.ContinueWith(_ =>
            {
                try { return end(job); }
                finally { ((dynamic)job).CleanUp(); }
            }, TaskScheduler.Default);

            if (Task.WaitAny(new Task[] { result }, limit) < 0)
            {
                result.ContinueWith(t => Trace.TraceError("{0}", t.Exception),
                    CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
                throw new TimeoutException($"Tempo massimo superato per l’operazione «{operation}». Verificare Windows Update prima di continuare. L’operazione potrebbe essere ancora in corso.");
            }
            return result.GetAwaiter().GetResult();
        }
        finally
        {
            // Drain the current observer before handing the journal back to the caller.
            // A callback arriving after a timeout must not overwrite its review state.
            lock (observerLock) progress = null;
        }
    }
}
