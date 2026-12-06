namespace Corion.Shell;

/// <summary>
/// Serializes immutable snapshots on a worker. New snapshots replace queued
/// ones; explicit deletions use the same I/O gate and cannot be undone by an
/// older queued write. Enqueue never waits for disk I/O.
/// </summary>
internal sealed class CoalescingSnapshotWriter<T>(Action<T> write, string diagnosticName)
{
    private readonly object stateGate = new(), ioGate = new();
    private T? pending;
    private bool hasPending;
    private Task? worker;
    private Exception? lastError;
    internal Exception? LastError { get { lock (stateGate) return lastError; } }
    internal event Action? StatusChanged;

    internal void Enqueue(T snapshot)
    {
        lock (stateGate)
        {
            pending = snapshot;
            hasPending = true;
            worker ??= Task.Run(Drain);
        }
    }

    internal void WriteImmediately(T snapshot)
    {
        lock (ioGate)
        {
            write(snapshot);
            lock (stateGate)
            {
                pending = default;
                hasPending = false;
                lastError = null;
            }
        }
    }

    internal Task FlushAsync()
    {
        lock (stateGate) return worker ?? Task.CompletedTask;
    }

    private void Drain()
    {
        while (true)
        {
            Exception? failure = null;
            var recovered = false;
            lock (ioGate)
            {
                T snapshot;
                lock (stateGate)
                {
                    if (!hasPending) { worker = null; return; }
                    snapshot = pending!;
                    pending = default;
                    hasPending = false;
                }
                try
                {
                    write(snapshot);
                    lock (stateGate)
                    {
                        recovered = lastError is not null;
                        lastError = null;
                    }
                }
                catch (Exception error)
                {
                    lock (stateGate) lastError = error;
                    failure = error;
                }
            }
            if (failure is not null)
            {
                CrashLog.Write(diagnosticName + " save failed", failure);
                try { StatusChanged?.Invoke(); }
                catch (Exception error) { CrashLog.Write(diagnosticName + " save observer failed", error); }
            }
            else if (recovered)
            {
                try { StatusChanged?.Invoke(); }
                catch (Exception error) { CrashLog.Write(diagnosticName + " recovery observer failed", error); }
            }
        }
    }
}
