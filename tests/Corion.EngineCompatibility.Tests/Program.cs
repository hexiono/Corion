using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using CefSharp;
using CefSharp.Handler;
using CefSharp.Wpf.HwndHost;

internal static class Program
{
    static readonly Stopwatch Clock = Stopwatch.StartNew();
    static void Log(string message) => Console.WriteLine($"{Clock.ElapsedMilliseconds,7}ms {message}");
    [STAThread] static int Main(string[] args)
    {
        var count = args.Length == 0 ? 10 : int.Parse(args[0]);
        if (count is not (1 or 10 or 30)) throw new ArgumentException("Use 1, 10 or 30 browsers.");
        var root = Path.Combine(Path.GetTempPath(), "Corion-engine-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        Log($"PROFILE {root}; COUNT {count}; CefSharp {typeof(Cef).Assembly.GetName().Version}");
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        CefSharpSettings.ShutdownOnExit = false;
        Cef.EnableWaitForBrowsersToClose();
        using var settings = new CefSettings { RootCachePath = Path.Combine(root, "CEF"), CachePath = Path.Combine(root, "CEF", "Default"), LogFile = Path.Combine(root, "cef.log"), LogSeverity = LogSeverity.Warning };
        Log("INITIALIZE start");
        if (!Cef.Initialize(settings, performDependencyCheck: true)) throw new InvalidOperationException("CEF initialization failed " + Cef.GetExitCode());
        Log("INITIALIZE end; Chromium " + Cef.ChromiumVersion);
        var result = 0;
        app.Dispatcher.BeginInvoke(new Action(async () =>
        {
            var windows = new List<Window>();
            var browsers = new List<(ChromiumWebBrowser Browser, ClosedHandler Handler)>();
            long lastTick = Clock.ElapsedMilliseconds, maxGap = 0;
            var timer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(25) };
            timer.Tick += (_, _) => { var now = Clock.ElapsedMilliseconds; maxGap = Math.Max(maxGap, now - lastTick); lastTick = now; };
            timer.Start();
            try
            {
                var html = Path.Combine(root, "fixture.html");
                File.WriteAllText(html, "<!doctype html><title>Engine fixture</title><h1>Engine compatibility</h1><input value='retained'><script>window.nonce=crypto.randomUUID();window.ready=true</script>");
                for (var i = 0; i < (count == 1 ? 1 : 2); i++)
                {
                    var window = new Window { Title = "Corion isolated engine fixture", Width = 600, Height = 400, Left = -6000, ShowActivated = false, ShowInTaskbar = false, Content = new Grid() };
                    windows.Add(window); window.Show();
                }
                for (var i = 0; i < count; i++)
                {
                    var handler = new ClosedHandler();
                    var browser = new FixtureBrowser(new Uri(html).AbsoluteUri, args.Contains("chrome")) { LifeSpanHandler = handler };
                    browsers.Add((browser, handler));
                    ((Grid)windows[i % windows.Count].Content).Children.Add(browser);
                    await Wait(() => browser.IsBrowserInitialized && browser.CanExecuteJavascriptInMainFrame, "browser initialized " + i);
                    var script = await browser.EvaluateScriptAsync("window.ready===true && document.querySelector('input').value==='retained'").WaitAsync(TimeSpan.FromSeconds(10));
                    if (!script.Success || script.Result is not true) throw new InvalidOperationException("Script failed " + i + ": " + script.Message);
                    Log("READY " + (i + 1));
                }
                await Task.Delay(1000);
                foreach (var (browser, _) in browsers)
                {
                    var value = await browser.EvaluateScriptAsync("window.nonce.length>10 && document.querySelector('input').value==='retained'").WaitAsync(TimeSpan.FromSeconds(10));
                    if (!value.Success || value.Result is not true) throw new InvalidOperationException("Retained document failed");
                }
                using var process = Process.GetCurrentProcess();
                Log($"READY_ALL {count}; windows {windows.Count}; workingSet {process.WorkingSet64}; privateBytes {process.PrivateMemorySize64}; maxDispatcherGapMs {maxGap}");
            }
            catch (Exception error) { result = 1; Log("FAIL " + error); }
            finally
            {
                foreach (var (browser, _) in browsers) browser.Dispose();
                try { await Task.WhenAll(browsers.Select(b => b.Handler.Closed.Task)).WaitAsync(TimeSpan.FromSeconds(15)); Log("ALL_NATIVE_CLOSED " + browsers.Count); }
                catch (Exception error) { result = 1; Log("CLOSE_FAIL " + error); }
                foreach (var window in windows) window.Close();
                timer.Stop();
                app.Shutdown(result);
            }
        }));
        app.Run();
        Log("SHUTDOWN start"); Cef.PreShutdown(); Cef.WaitForBrowsersToClose(); Cef.Shutdown(); Log("SHUTDOWN end");
        return result;
    }
    static async Task Wait(Func<bool> ready, string name)
    {
        var clock = Stopwatch.StartNew();
        while (!ready()) { if (clock.Elapsed > TimeSpan.FromSeconds(20)) throw new TimeoutException(name); await Task.Delay(20); }
    }
    sealed class ClosedHandler : LifeSpanHandler
    {
        public TaskCompletionSource Closed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override void OnBeforeClose(IWebBrowser chromiumWebBrowser, IBrowser browser) => Closed.TrySetResult();
    }
    sealed class FixtureBrowser(string address, bool chrome) : ChromiumWebBrowser(address)
    {
        protected override IWindowInfo CreateBrowserWindowInfo(IntPtr handle)
        {
            var info = base.CreateBrowserWindowInfo(handle);
            info.RuntimeStyle = chrome ? CefRuntimeStyle.Chrome : CefRuntimeStyle.Alloy;
            return info;
        }
    }
}
