using System.Collections;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using Corion.Shell;

// Reflection keeps this fixture runnable against the retained pre-change app binary.
internal static class SpeedBenchmark
{
    const BindingFlags All = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    static object Get(object target, string name)
    {
        for (var type = target.GetType(); type is not null; type = type.BaseType)
        {
            if (type.GetProperty(name, All) is { } property) return property.GetValue(target)!;
            if (type.GetField(name, All) is { } field) return field.GetValue(target)!;
        }
        throw new InvalidOperationException(name);
    }
    static object? Call(object target, string name, params object?[] args)
    {
        var method = target.GetType().GetMethods(All).Single(m => m.Name == name && m.GetParameters().Length >= args.Length && m.GetParameters().Skip(args.Length).All(p => p.HasDefaultValue));
        return method.Invoke(target, method.GetParameters().Select((p, i) => i < args.Length ? args[i] : p.DefaultValue).ToArray());
    }
    internal static async Task Run(MainWindow owner, object? services = null)
    {
        var assembly = typeof(MainWindow).Assembly;
        var address = new Uri(System.IO.Path.Combine(AppContext.BaseDirectory, "Pages", "start.html")).AbsoluteUri;
        foreach (var count in new[] { 1, 10, 30 })
        {
            var rows = Enumerable.Range(0, count).Select(i => new { EntryId = Guid.NewGuid().ToString("N"), Tab = new { Address = address, SessionId = Guid.NewGuid().ToString("N"), IsSelected = i == count - 1 }, Title = "Controlled tab " + i }).ToArray();
            var snapshot = JsonSerializer.Deserialize(JsonSerializer.Serialize(new { WindowId = Guid.NewGuid().ToString("N"), Order = 0, Tabs = rows }), assembly.GetType("Corion.Shell.RecoveryWindowSnapshot")!)!;
            var window = new MainWindow(address, restoreStartup: false, createInitialTab: false) { ShowInTaskbar = false, ShowActivated = false, Left = -6000, Opacity = 0 };
            ((IList)Get(Application.Current, "browserWindows")).Add(window);
            window.Show();
            try
            {
                var clock = Stopwatch.StartNew();
                await (Task)Call(window, "RestoreRecoveryWindowAsync", snapshot, rows.Select(r => r.EntryId).ToHashSet(StringComparer.Ordinal), null, CancellationToken.None)!;
                var preparationMs = clock.ElapsedMilliseconds;
                var tabs = ((IList)Get(window, "tabs")).Cast<object>().ToArray();
                while (!((CefSharp.Wpf.HwndHost.ChromiumWebBrowser)Get(Get(window, "activeTab"), "Browser")).CanExecuteJavascriptInMainFrame)
                { if (clock.ElapsedMilliseconds > 30000) throw new TimeoutException("Controlled restore first document"); await Task.Delay(50); }
                var firstDocumentMs = clock.ElapsedMilliseconds;
                await Task.Delay(1500);
                var sampler = Activator.CreateInstance(assembly.GetType("Corion.Shell.PerformanceSampler")!, All, null, [], null)!;
                await (Task)Call(sampler, "SampleAsync", CancellationToken.None)!;
                await Task.Delay(2000);
                var sampling = (Task)Call(sampler, "SampleAsync", CancellationToken.None)!; await sampling;
                var metrics = Get(sampling, "Result");
                Console.WriteLine("SPEED_BENCHMARK " + JsonSerializer.Serialize(new { tabs = count, preparationMs, firstDocumentMs,
                    nativeViews = tabs.Count(t => ((CefSharp.Wpf.HwndHost.ChromiumWebBrowser)Get(t, "Browser")).IsBrowserInitialized),
                    dormant = tabs.Count(t => (bool)Get(t, "IsDormant")), idleCpuPercent = Get(metrics, "TotalCpuPercent"),
                    processPrivateBytes = Get(metrics, "TotalPrivateBytes"), processes = Get(metrics, "Processes") }));
            }
            finally
            {
                var closing = ((IList)Get(window, "tabs")).Cast<object>().Select(t => (Task)Get(t, "AllBrowsersClosed")).ToArray();
                var windowClosed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                window.Closed += (_, _) => windowClosed.TrySetResult();
                window.Close(); await windowClosed.Task.WaitAsync(TimeSpan.FromSeconds(25));
                await Task.WhenAll(closing).WaitAsync(TimeSpan.FromSeconds(25));
                // Keep the closed window registered until App.OnExit completes
                // the global native close wait before releasing its contexts.
            }
        }
    }
}
