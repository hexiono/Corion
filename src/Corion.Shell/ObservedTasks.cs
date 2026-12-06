namespace Corion.Shell;

/// <summary>
/// <see cref="Task.WaitAsync(TimeSpan)"/> stops waiting on timeout or cancellation but leaves
/// the source task running. A CEF/DevTools call that fails afterwards (for example
/// "Script not found" once a navigation retired the script, or a disposed DevTools client)
/// would otherwise be rethrown on the finalizer thread as
/// <see cref="TaskScheduler.UnobservedTaskException"/>. These overloads behave exactly like
/// <c>WaitAsync</c> and additionally observe such a late fault.
/// </summary>
internal static class ObservedTasks
{
    internal static Task WaitObservedAsync(this Task task, TimeSpan timeout)
    {
        ObserveLateFault(task);
        return task.WaitAsync(timeout);
    }

    internal static Task WaitObservedAsync(this Task task, CancellationToken cancellation)
    {
        ObserveLateFault(task);
        return task.WaitAsync(cancellation);
    }

    internal static Task WaitObservedAsync(this Task task, TimeSpan timeout, CancellationToken cancellation)
    {
        ObserveLateFault(task);
        return task.WaitAsync(timeout, cancellation);
    }

    internal static Task<T> WaitObservedAsync<T>(this Task<T> task, TimeSpan timeout)
    {
        ObserveLateFault(task);
        return task.WaitAsync(timeout);
    }

    internal static Task<T> WaitObservedAsync<T>(this Task<T> task, CancellationToken cancellation)
    {
        ObserveLateFault(task);
        return task.WaitAsync(cancellation);
    }

    internal static Task<T> WaitObservedAsync<T>(this Task<T> task, TimeSpan timeout, CancellationToken cancellation)
    {
        ObserveLateFault(task);
        return task.WaitAsync(timeout, cancellation);
    }

    private static void ObserveLateFault(Task task)
    {
        // A task that has already completed is observed by the caller's await.
        if (task.IsCompleted) return;
        _ = task.ContinueWith(static completed => _ = completed.Exception, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }
}
