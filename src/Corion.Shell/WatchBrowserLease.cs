using System.Windows;
using System.Windows.Threading;
using CefSharp;
using CefSharp.Handler;
using CefSharp.Wpf.HwndHost;

namespace Corion.Shell;

// A temporary, nonpersistent renderer; never reparent a tab's HWND or record its navigation.
internal sealed class WatchBrowserLease
{
    private readonly TabSession session; private readonly Window host;
    internal readonly ChromiumWebBrowser View;
    private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource painted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource nativeClosed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly BravePageFilter filter; private int closing; private int cleaned;
    internal WatchBrowserLease(MainWindow owner, BrowserServices services)
    {
        session = services.Sessions.Create(true);
        View = new ChromiumWebBrowser { RequestContext = session.Context };
        View.RequestHandler = services.Protection.CreateRequestHandler();
        View.PermissionHandler = new CorionPermissionHandler(services.SitePermissions, session.SessionId, BrowserPurpose.Watch, (_, _, _, _) => Task.FromResult(PermissionPromptAnswer.BlockOnce), () => 0);
        View.FocusHandler = new QuietFocus();
        View.DownloadHandler = new RejectDownloads(); View.LifeSpanHandler = new QuietLifeSpan(this);
        filter = new BravePageFilter(View, services.Protection, null);
        View.IsBrowserInitializedChanged += Initialized; View.LoadingStateChanged += Loaded;
        host = new Window { Width = 1000, Height = 800, Left = -32000, Top = -32000, ShowActivated = false, ShowInTaskbar = false,
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, Content = View };
        host.Closing += (_, e) => { if (!nativeClosed.Task.IsCompleted) { e.Cancel = true; RequestClose(); } };
        host.Show();
    }
    private void Initialized(object? sender, EventArgs e)
    {
        if (!View.IsBrowserInitialized || Volatile.Read(ref closing) != 0) return;
        try { View.GetBrowser().GetHost().SetAudioMuted(true); ready.TrySetResult(); _ = filter.InitializeAsync(); }
        catch (Exception error) { ready.TrySetException(error); }
    }
    // CefSharp raises LoadingStateChanged on the CEF UI thread. View.Address is a WPF property and
    // throws there, which ended the whole app; the frame's own URL is safe to read on this thread.
    private void Loaded(object? sender, LoadingStateChangedEventArgs e)
    {
        try
        {
            if (!e.IsLoading && e.Browser is { IsDisposed: false } browser && browser.MainFrame?.Url is { Length: > 0 } address && address != "about:blank")
                painted.TrySetResult();
        }
        catch (Exception error) { painted.TrySetException(error); }
    }
    internal async Task OpenAsync(string address, CancellationToken token)
    {
        await ready.Task.WaitAsync(token); if (token.IsCancellationRequested) return;
        View.Load(address); await painted.Task.WaitAsync(token);
        // Bounded settling for pages which insert the selected region after their load event.
        await Task.Delay(500, token);
    }
    internal void RequestClose()
    {
        if (Interlocked.Exchange(ref closing, 1) != 0) return;
        filter.Dispose(); (View.PermissionHandler as IDisposable)?.Dispose();
        View.IsBrowserInitializedChanged -= Initialized; View.LoadingStateChanged -= Loaded;
        // Dispose closes the native browser and still raises OnBeforeClose (tabs close the same way);
        // CloseBrowser(true) alone never reached OnBeforeClose here, so the hidden host stayed open.
        try { if (View.IsBrowserInitialized && !View.IsDisposed) View.Dispose(); else { View.Dispose(); nativeClosed.TrySetResult(); session.Dispose(); host.Close(); } }
        catch (Exception error) { CrashLog.Write("Watch renderer close failed", error); if (!View.IsDisposed) View.Dispose(); }
    }
    internal async Task CloseAsync()
    {
        RequestClose(); await nativeClosed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        QueueCleanup();
    }
    private void QueueCleanup()
    {
        if (Interlocked.Exchange(ref cleaned, 1) != 0 || host.Dispatcher.HasShutdownStarted) return;
        host.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => { host.Content = null; if (!View.IsDisposed) View.Dispose(); host.Close(); }));
    }
    private sealed class QuietFocus : CefSharp.Handler.FocusHandler
    { protected override bool OnSetFocus(IWebBrowser control, IBrowser browser, CefFocusSource source) => true; }
    private sealed class RejectDownloads : DownloadHandler
    {
        protected override bool CanDownload(IWebBrowser view, IBrowser browser, string url, string method) => false;
        protected override bool OnBeforeDownload(IWebBrowser view, IBrowser browser, DownloadItem item, IBeforeDownloadCallback callback) { callback.Dispose(); return true; }
    }
    private sealed class QuietLifeSpan(WatchBrowserLease lease) : LifeSpanHandler
    {
        protected override void OnAfterCreated(IWebBrowser view, IBrowser browser) { if (Volatile.Read(ref lease.closing) != 0) browser.CloseBrowser(true); }
        protected override bool OnBeforePopup(IWebBrowser view, IBrowser browser, IFrame frame, string url, string name, WindowOpenDisposition disposition, bool gesture, IPopupFeatures features, IWindowInfo info, IBrowserSettings settings, ref bool access, out IWebBrowser newBrowser) { newBrowser = null!; return true; }
        protected override void OnBeforeClose(IWebBrowser view, IBrowser browser)
        { lease.session.Dispose(); lease.nativeClosed.TrySetResult(); lease.QueueCleanup(); }
    }
}
