namespace Corion.Shell;

/// <summary>The application owns one instance. Persisted claims prevent restart and multi-window repeats.</summary>
internal sealed class ReminderScheduler(ReminderStore store, Func<DateTimeOffset>? utcNow = null) : IDisposable
{
    private bool disposed;
    private int checking;
    internal event Action<IReadOnlyList<ReminderItem>>? Due;
    internal void Tick()
    {
        if (disposed || Due is null || Interlocked.Exchange(ref checking,1) != 0) return;
        try
        {
            var due = store.ClaimDue(utcNow?.Invoke() ?? DateTimeOffset.UtcNow);
            if (due.Count > 0 && !disposed) Due?.Invoke(due);
        }
        finally { Volatile.Write(ref checking,0); }
    }
    public void Dispose() { disposed = true; Due = null; }
}
