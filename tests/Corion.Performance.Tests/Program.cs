using System.Diagnostics;
using System.IO;
using Corion.Shell;

if (args.Contains("--fixture-worker"))
{
    while (Console.ReadLine() is { } line)
    {
        if (line == "exit") break;
        var clock = Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds < 400) { Thread.SpinWait(1000); }
        Console.WriteLine("burned");
    }
    return;
}
void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
Check(PerformanceSampler.CalculateCpuPercent(0, TimeSpan.TicksPerSecond, 1, 4) == 25, "CPU must divide by logical cores.");
Check(PerformanceSampler.CalculateCpuPercent(10, 10, 1, 4) == 0, "Real idle CPU must remain a measured zero.");
Check(PerformanceSampler.CalculateCpuPercent(10, 9, 1, 4) is null, "Counter regression cannot be a measured zero.");
Check(PerformanceSampler.CalculateCpuPercent(0, 10, 0, 4) is null, "Zero monotonic elapsed is unavailable.");
Check(PerformanceSampler.CalculateCpuPercent(0, TimeSpan.TicksPerSecond * 10, 1, 1) == 100, "CPU result is bounded by machine capacity.");
var root = new PerformanceProcessIdentity(10, 100);
var fixture = new[]
{
    new PerformanceProcessProbe(new(10, 100), 1, "Corion", "C:\\app\\Corion.exe", 0, 1, 1),
    new PerformanceProcessProbe(new(11, 110), 10, "CefSharp.BrowserSubprocess", "C:\\app\\CefSharp.BrowserSubprocess.exe", 0, 1, 1),
    new PerformanceProcessProbe(new(12, 120), 11, "CefSharp.BrowserSubprocess", "C:\\app\\CefSharp.BrowserSubprocess.exe", 0, 1, 1),
    new PerformanceProcessProbe(new(13, 90), 10, "CefSharp.BrowserSubprocess", "C:\\app\\CefSharp.BrowserSubprocess.exe", 0, 1, 1),
    new PerformanceProcessProbe(new(14, 130), 1, "CefSharp.BrowserSubprocess", "C:\\app\\CefSharp.BrowserSubprocess.exe", 0, 1, 1),
    new PerformanceProcessProbe(new(15, 130), 10, "Corion", "C:\\app\\Corion.exe", 0, 1, 1),
    new PerformanceProcessProbe(new(16, 130), 10, "CefSharp.BrowserSubprocess", "C:\\other\\CefSharp.BrowserSubprocess.exe", 0, 1, 1)
};
Check(PerformanceSampler.SelectOwnedProcesses(root, fixture, "C:\\app\\CefSharp.BrowserSubprocess.exe").Select(p => p.Identity.ProcessId).SequenceEqual(new[] { 10, 11, 12 }), "Process tree must reject independent, older/reused, foreign-path and separate browser processes.");
Check(PerformanceSampler.SelectOwnedProcesses(new(10, 101), fixture, "C:\\app\\CefSharp.BrowserSubprocess.exe").Count == 0, "Reused root PID cannot own a process tree.");
Check(PerformanceProcessRow.FormatBytes(1024 * 1024) == "1.0 MiB", "Working-set units must use binary MiB.");
Check(new PerformanceSnapshot(new[] { new PerformanceProcessRow(root, "Browser process", 15, 1048576, 1048576) }, 1, null, true).TotalCpuPercent is null,
    "A partial process snapshot cannot advertise its known rows as total CPU.");

var currentExe = Environment.ProcessPath ?? throw new InvalidOperationException("Fixture executable is unavailable.");
var childPath = Path.Combine(Path.GetDirectoryName(currentExe)!, "CefSharp.BrowserSubprocess.exe");
Check(!File.Exists(childPath), "Fixture subprocess filename already exists; refusing to overwrite it.");
File.Copy(currentExe, childPath);
Process? child = null;
try
{
    child = Process.Start(new ProcessStartInfo(childPath) { ArgumentList = { "--fixture-worker" }, UseShellExecute = false,
        RedirectStandardInput = true, RedirectStandardOutput = true, CreateNoWindow = true }) ?? throw new InvalidOperationException("Could not start process fixture.");
    var sampler = new PerformanceSampler();
    var first = await sampler.SampleAsync(CancellationToken.None);
    Check(first is not null && first.Processes.Any(p => p.ProcessId == Environment.ProcessId), "Actual browser root measurement missing.");
    Check(first!.Processes.All(p => p.CpuPercent is null && p.CpuText == "Sampling"), "First sample cannot invent a zero.");
    var childRow = first.Processes.Single(p => p.ProcessId == child.Id);
    Check(childRow.Label == "Chromium subprocess", "Unknown CEF process type must be labelled honestly.");
    Check(childRow.WorkingSetBytes > 0 && childRow.PrivateBytes > 0, "OS memory measurements are missing.");
    await child.StandardInput.WriteLineAsync("burn");
    await child.StandardInput.FlushAsync();
    Check(await child.StandardOutput.ReadLineAsync() == "burned", "CPU fixture did not execute.");
    await Task.Delay(1100);
    var second = await sampler.SampleAsync(CancellationToken.None);
    Check(second!.Processes.Single(p => p.ProcessId == child.Id).CpuPercent > 0, "Cumulative CPU delta did not measure actual child work.");
    var throttled = await sampler.SampleAsync(CancellationToken.None);
    Check(ReferenceEquals(second, throttled), "Sampler exceeded one refresh per second.");
    await Task.Delay(1100);
    var concurrent = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => sampler.SampleAsync(CancellationToken.None)));
    Check(concurrent.Where(snapshot => snapshot is not null).Distinct(ReferenceEqualityComparer.Instance).Count() == 1, "Concurrent sampling produced more than one measured snapshot.");
    await child.StandardInput.WriteLineAsync("exit"); await child.StandardInput.FlushAsync();
    await child.WaitForExitAsync(); await Task.Delay(1100);
    var retired = await sampler.SampleAsync(CancellationToken.None);
    Check(retired!.Processes.All(p => p.ProcessId != child.Id), "Exited process retained stale measurements.");
    using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
    try { await sampler.SampleAsync(cancellation.Token); throw new InvalidOperationException("Canceled sample was accepted."); }
    catch (OperationCanceledException) { }
    Console.WriteLine("PASS: CPU normalization/first sample/PID identity/ancestry/path/unit tests and actual Windows subprocess CPU, memory, throttle, exit and cancellation fixture.");
}
finally
{
    if (child is not null) { if (!child.HasExited) child.Kill(); child.Dispose(); }
    File.Delete(childPath);
}
NativeWindowFixture.Run();
