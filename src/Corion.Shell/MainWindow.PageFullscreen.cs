using System.Windows.Threading;
using CefSharp;
using CefSharp.Wpf.HwndHost;

namespace Corion.Shell;

// Full screen asked for by a page (the full screen button on a video), 1 Dec 2026.
// Chromium's Chrome-style child view moves its own window to the monitor's coordinates, which inside Corion's
// window put the page off screen: blank grey on a second monitor, and still blank after leaving. Corion now makes
// its own window full screen, hides the tabs and toolbar and keeps Chromium's window filling its place.
public partial class MainWindow
{
    private BrowserTab? pageFullscreenTab;
    private bool pageFullscreenOwnsWindow;
    private int pageFullscreenRevision;

    private void PageFullscreenChanged(BrowserTab tab, ChromiumWebBrowser browser, bool on)
    {
        if (closed || !IsCurrentBrowser(tab, browser)) return;
        if (on)
        {
            if (pageFullscreenTab == tab) return;
            if (activeTab != tab || windowStateChanging || WindowState == System.Windows.WindowState.Minimized)
            { ExitPageFullscreenScript(tab); KeepNativeViewPlaced(tab); return; }
            CloseAllPopups();
            pageFullscreenTab = tab;
            pageFullscreenOwnsWindow = !isFullscreen;
            if (pageFullscreenOwnsWindow)
            {
                windowStateChanging = true;
                try { ApplyFullscreenChange(); }
                finally { windowStateChanging = false; }
            }
            ApplyBrowserLayout();
            RefreshBookmarksBar();
        }
        else if (pageFullscreenTab == tab) EndPageFullscreen(tellPage: false);
        KeepNativeViewPlaced(tab);
        UpdateSidePeekWatch();
    }

    /// <summary>Back to the window as it was before the page asked for full screen. True if there was anything to end.</summary>
    private bool EndPageFullscreen(bool tellPage)
    {
        if (pageFullscreenTab is not { } tab) return false;
        pageFullscreenTab = null;
        if (tellPage) ExitPageFullscreenScript(tab);
        var restore = pageFullscreenOwnsWindow && isFullscreen;
        pageFullscreenOwnsWindow = false;
        if (restore)
        {
            var nested = windowStateChanging;
            windowStateChanging = true;
            try { ApplyFullscreenChange(); }
            finally { windowStateChanging = nested; }
        }
        else { ApplyBrowserLayout(); RefreshBookmarksBar(); }
        KeepNativeViewPlaced(tab);
        UpdateSidePeekWatch();
        return restore;
    }

    private static void ExitPageFullscreenScript(BrowserTab tab)
    {
        if (tab.Browser is { IsDisposed: false, IsBrowserInitialized: true } view && view.CorionCanRunScripts())
            view.ExecuteScriptAsync("if (document.fullscreenElement) document.exitFullscreen().catch(() => {});");
    }

    // Chromium moves its window a moment after it reports the change, so correct it a few times.
    private async void KeepNativeViewPlaced(BrowserTab tab)
    {
        var revision = ++pageFullscreenRevision;
        foreach (var wait in new[] { 0, 40, 80, 160, 320, 600 })
        {
            await Task.Delay(wait);
            if (closed || revision != pageFullscreenRevision) return;
            if (tab.Browser is TabWebBrowser { IsDisposed: false } view) view.FitNativeView();
        }
    }
}
