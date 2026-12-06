using System.Runtime.CompilerServices;
using Corion.Shell;

// Regression checks for abandoned CEF/DevTools calls (crash.log, 7 November 2026:
// TaskScheduler.UnobservedTaskException "DevTools Client Error :Script not found").
TaskScheduler.UnobservedTaskException += (_, args) => { Interlocked.Increment(ref Leaks.Count); args.SetObserved(); };
var failures = 0;
void Check(bool condition, string name)
{
    Console.WriteLine((condition ? "PASS " : "FAIL ") + name);
    if (!condition) failures++;
}

// Control: the original pattern really does surface on the finalizer thread.
var plain = await Leaks.MeasureAsync(observed: false);
Check(plain > 0, $"plain WaitAsync leaks late DevTools faults as UnobservedTaskException (control: {plain}/{Leaks.Calls})");

var observed = await Leaks.MeasureAsync(observed: true);
Check(observed == 0, $"WaitObservedAsync observes late faults after its timeout ({observed}/{Leaks.Calls} leaked)");

var cancelled = await Leaks.MeasureAsync(observed: true, cancel: true);
Check(cancelled == 0, $"a fault after cancellation is observed ({cancelled}/{Leaks.Calls} leaked)");

var value = await Task.FromResult(42).WaitObservedAsync(TimeSpan.FromSeconds(1));
Check(value == 42, "completed results pass through unchanged");

try
{
    await Task.FromException<int>(new InvalidOperationException("direct")).WaitObservedAsync(TimeSpan.FromSeconds(1));
    Check(false, "an immediate fault still reaches the caller");
}
catch (InvalidOperationException error) { Check(error.Message == "direct", "an immediate fault still reaches the caller"); }

var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var running = pending.Task.WaitObservedAsync(TimeSpan.FromSeconds(5));
pending.SetException(new InvalidOperationException("in time"));
try { await running; Check(false, "a fault within the timeout reaches the caller"); }
catch (InvalidOperationException error) { Check(error.Message == "in time", "a fault within the timeout reaches the caller"); }

using (var cancellation = new CancellationTokenSource())
{
    var source = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
    var wait = source.Task.WaitObservedAsync(TimeSpan.FromSeconds(30), cancellation.Token);
    cancellation.Cancel();
    try { await wait; Check(false, "cancellation stops waiting"); }
    catch (OperationCanceledException) { Check(true, "cancellation stops waiting"); }
    source.SetResult("late");
}

Console.WriteLine(failures == 0 ? "7/7 observed-task checks passed." : $"{failures} observed-task check(s) failed.");
return failures == 0 ? 0 : 1;

static class Leaks
{
    internal const int Calls = 20;
    internal static int Count;

    internal static async Task<int> MeasureAsync(bool observed, bool cancel = false)
    {
        var late = new List<TaskCompletionSource<int>>();
        var cancellations = new List<CancellationTokenSource>();
        Count = 0;
        for (var i = 0; i < Calls; i++) Start(late, cancellations, observed, cancel);
        await Task.Delay(200);
        // The waits have timed out (or been cancelled); now the abandoned calls fail.
        foreach (var source in late) source.SetException(new InvalidOperationException("Script not found"));
        late.Clear();
        foreach (var source in cancellations) source.Dispose();
        cancellations.Clear();
        await Task.Delay(100);
        for (var i = 0; i < 5; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            await Task.Delay(20);
        }
        return Volatile.Read(ref Count);
    }

    // Kept out of the async state machine so nothing roots the abandoned task.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Start(List<TaskCompletionSource<int>> late, List<CancellationTokenSource> cancellations, bool observed, bool cancel)
    {
        var source = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<int> wait;
        if (cancel)
        {
            var cancellation = new CancellationTokenSource();
            cancellations.Add(cancellation);
            wait = source.Task.WaitObservedAsync(TimeSpan.FromSeconds(30), cancellation.Token);
            cancellation.Cancel();
        }
        else wait = observed ? source.Task.WaitObservedAsync(TimeSpan.FromMilliseconds(5)) : source.Task.WaitAsync(TimeSpan.FromMilliseconds(5));
        _ = Swallow(wait);
        late.Add(source);
    }

    private static async Task Swallow(Task wait)
    {
        try { await wait; }
        catch (TimeoutException) { }
        catch (OperationCanceledException) { }
    }
}
