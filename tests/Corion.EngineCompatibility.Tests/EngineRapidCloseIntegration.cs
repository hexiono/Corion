using System.Collections;
using System.Diagnostics;
using System.Reflection;
using System.Windows;
using CefSharp.Wpf.HwndHost;
using Corion.Shell;

internal static class EngineRapidCloseIntegration
{
    const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    static object Get(object owner, string name)
    {
        for (var type = owner.GetType(); type is not null; type = type.BaseType)
        {
            if (type.GetField(name, All) is { } field) return field.GetValue(owner)!;
            if (type.GetProperty(name, All) is { } property) return property.GetValue(owner)!;
        }
        throw new InvalidOperationException(name);
    }
    internal static async Task Run()
    {
        var address = new Uri(System.IO.Path.Combine(AppContext.BaseDirectory, "Pages", "start.html")).AbsoluteUri;
        foreach (var isPrivate in new[] { false, true })
        foreach (var count in new[] { 1, 10, 30 })
        {
            var window = new MainWindow(address, restoreStartup: false, createInitialTab: false) { Left = -6000, ShowInTaskbar = false, ShowActivated = false, Opacity = 0 };
            ((IList)Get(Application.Current, "browserWindows")).Add(window);
            window.Show();
            var add = typeof(MainWindow).GetMethod("AddTab", All)!;
            for (var i = 0; i < count; i++)
            {
                var parameters = add.GetParameters().Select(p => p.DefaultValue).ToArray();
                parameters[0] = address; parameters[1] = i == 0; parameters[2] = isPrivate;
                add.Invoke(window, parameters);
            }
            window.UpdateLayout();
            var tabs = ((IList)Get(window, "tabs")).Cast<object>().ToArray();
            var views = tabs.Select(tab => (ChromiumWebBrowser)Get(tab, "Browser")).ToArray();
            var pending = views.Count(view => !view.IsBrowserInitialized);
            var native = views.Count(view => (bool)Get(view, "NativeCreationRequested"));
            var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            window.Closed += (_, _) => closed.TrySetResult();
            var closure = Task.WhenAll(tabs.Select(tab => (Task)Get(tab, "AllBrowsersClosed")));
            var clock = Stopwatch.StartNew();
            Console.WriteLine($"RAPID_CLOSE start count={count}; private={isPrivate}; pending={pending}; requested={native}");
            window.Close();
            await Task.WhenAll(closed.Task, closure).WaitAsync(TimeSpan.FromSeconds(35));
            if (views.Any(view => !view.IsDisposed)) throw new InvalidOperationException("Closed window retained browser controls");
            Console.WriteLine($"PASS: rapid close count={count}; private={isPrivate}; closed={views.Length}; elapsedMs={clock.ElapsedMilliseconds}");
        }
    }
}
