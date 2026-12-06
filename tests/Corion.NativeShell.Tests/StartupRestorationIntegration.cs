using System.Collections;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using CefSharp.Wpf.HwndHost;
using Corion.Shell;

internal static class StartupRestorationIntegration
{
    const BindingFlags All = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    static object Get(object target, string name)
    {
        for (var type = target.GetType(); type is not null; type = type.BaseType)
        {
            if (type.GetProperty(name, All) is { } property) return property.GetValue(target)!;
            if (type.GetField(name, All) is { } field) return field.GetValue(target)!;
        }
        throw new Exception(name);
    }
    static object? Call(object target, string name, params object?[] args) => target.GetType().GetMethods(All)
        .Single(m => m.Name == name && m.GetParameters().Length == args.Length).Invoke(target, args);
    static void Check(bool value, string message) { if (!value) throw new Exception(message); Console.WriteLine("PASS: " + message); }
    internal static async Task Run(MainWindow owner)
    {
        var assembly = typeof(MainWindow).Assembly;
        var start = new Uri(System.IO.Path.Combine(AppContext.BaseDirectory, "Pages", "start.html")).AbsoluteUri;
        foreach (var split in new[] { false, true })
        {
            var ids = Enumerable.Range(0, 10).Select(_ => Guid.NewGuid().ToString("N")).ToArray();
            var group = Guid.NewGuid().ToString("N");
            var rows = ids.Select((id, i) => new { EntryId = id, Tab = new { Address = start + "#restore-" + i, SessionId = id,
                IsSelected = i == 7, GroupId = i is >= 5 and <= 7 ? group : null, GroupName = "Retained group", IsVertical = i >= 8,
                SplitPosition = split ? i == 7 ? 1 : i == 8 ? 2 : 0 : 0 }, Title = "Saved " + i }).ToArray();
            var generationType = assembly.GetType("Corion.Shell.RecoveryGeneration")!;
            var generation = JsonSerializer.Deserialize(JsonSerializer.Serialize(new { SchemaVersion = 1, GenerationId = Guid.NewGuid().ToString("N"),
                RunId = Guid.NewGuid().ToString("N"), Timestamp = DateTimeOffset.UtcNow,
                Windows = new[] { new { WindowId = Guid.NewGuid().ToString("N"), Order = 0, Tabs = rows } } }), generationType)!;
            var normalize = typeof(SessionSnapshotStore).GetMethod("Normalize", All)!;
            generation = normalize.Invoke(null, [generation])!;
            var fixturePath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "Corion-startup-roundtrip-" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                typeof(SessionSnapshotStore).GetMethod("WriteAtomic", All)!.MakeGenericMethod(generationType).Invoke(null, [fixturePath, generation]);
                generation = normalize.Invoke(null, [JsonSerializer.Deserialize(System.IO.File.ReadAllText(fixturePath), generationType)!])!;
            }
            finally { System.IO.File.Delete(fixturePath); }
            var snapshot = ((IEnumerable)Get(generation, "Windows")).Cast<object>().Single();
            var window = new MainWindow(start, restoreStartup: false, createInitialTab: false) { ShowInTaskbar = false, ShowActivated = false, Left = -6000, Opacity = 0 };
            ((IList)Get(System.Windows.Application.Current, "browserWindows")).Add(window);
            window.Show();
            try
            {
                await (Task)Call(window, "RestoreRecoveryWindowAsync", snapshot, ids.ToHashSet(StringComparer.Ordinal), null, CancellationToken.None, true)!;
                var tabs = ((IList)Get(window, "tabs")).Cast<object>().ToArray();
                var active = Get(window, "activeTab");
                Check(tabs.Length == 10 && (string)Get(Get(active, "Session"), "SessionId") == ids[7], "startup restores saved selection and ownership identity");
                Check(tabs.Count(t => !(bool)Get(t, "IsDormant")) == (split ? 2 : 1), "only selected and visible split views wake on restore");
                Check(tabs.Where(t => (bool)Get(t, "IsDormant")).All(t => !((ChromiumWebBrowser)Get(t, "Browser")).IsBrowserInitialized), "background startup headers never initialize native browsers");
                var grouped = tabs.Where(t => ids.Skip(5).Take(3).Contains((string)Get(Get(t, "Session"), "SessionId"))).ToArray();
                Check(grouped.Length == 3 && grouped.All(t => (string)Get(Get(t, "Group"), "Id") == group), "startup preserves persisted horizontal group identity");
                Check(tabs.Count(t => (bool)Get(t, "IsVertical")) == 2, "startup preserves separate vertical rows through snapshot normalization");
                var exported = ((IEnumerable)Call(window, "ExportSessionTabs")!).Cast<object>().ToArray();
                Check(exported.Count(t => (int)Get(t, "SplitPosition") != 0) == (split ? 2 : 0), "split positions survive session export");
                var ready = Stopwatch.StartNew();
                while (tabs.Where(t => !(bool)Get(t, "IsDormant")).Any(t =>
                    Get(t, "Browser") is not ChromiumWebBrowser { IsBrowserInitialized: true, CanExecuteJavascriptInMainFrame: true }))
                {
                    if (ready.Elapsed > TimeSpan.FromSeconds(30)) throw new TimeoutException("All restored visible browsers ready before fixture close");
                    await Task.Delay(50);
                }
            }
            finally
            {
                var closures = ((IList)Get(window, "tabs")).Cast<object>().Select(t => (Task)Get(t, "AllBrowsersClosed")).ToArray();
                var windowClosed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                window.Closed += (_, _) => windowClosed.TrySetResult();
                window.Close(); await windowClosed.Task.WaitAsync(TimeSpan.FromSeconds(25));
                await Task.WhenAll(closures).WaitAsync(TimeSpan.FromSeconds(25));
            }
        }
    }
}
