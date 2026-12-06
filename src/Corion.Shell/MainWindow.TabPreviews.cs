using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using CefSharp;
using CefSharp.DevTools.Page;

namespace Corion.Shell;

public partial class MainWindow
{
    // RAM only: no screenshots of private tabs, no continuous capture timer.
    private const int MaximumTabPreviews = 24;
    private readonly LinkedList<BrowserTab> previewCache = new();
    private readonly HashSet<BrowserTab> previewRequests = [];
    private readonly SemaphoreSlim previewCaptureGate = new(1, 1);
    private long previewRevision;

    private void TabPreviewOpened(object sender, RoutedEventArgs e)
    {
        if (sender is not ToolTip { Tag: BrowserTab tab }) return;
        ScheduleTabPreview(tab);
        if (!tab.IsDormant && !tab.IsPrivate) _ = MeasureTabHeapAsync(tab);
    }

    private void ScheduleTabPreview(BrowserTab tab)
    {
        if (!CanPreviewTab(tab) || previewRequests.Count >= 4 || !previewRequests.Add(tab)) return;
        _ = CaptureTabPreviewAsync(tab);
    }

    private async Task CaptureTabPreviewAsync(BrowserTab tab)
    {
        var browser = tab.Browser;
        var address = browser.Address;
        var presentation = (browser as TabWebBrowser)?.Presentation.Version;
        var navigation = (browser as TabWebBrowser)?.NativeNavigationVersion;
        var revision = previewRevision;
        var epoch = tab.PreviewEpoch;
        var acquired = false;
        bool StillCurrent() => revision == previewRevision && epoch == tab.PreviewEpoch &&
            CanPreviewTab(tab) && ReferenceEquals(tab.Browser, browser) && browser.Address == address &&
            (browser as TabWebBrowser)?.Presentation.Version == presentation &&
            (browser as TabWebBrowser)?.NativeNavigationVersion == navigation;
        try
        {
            // Let the newly revealed view paint. Tab selection never awaits this.
            await Task.Delay(150);
            acquired = await previewCaptureGate.WaitAsync(TimeSpan.FromSeconds(1));
            if (!acquired || !StillCurrent()) return;
            using var client = browser.GetDevToolsClient();
            var metrics = await client.Page.GetLayoutMetricsAsync().WaitObservedAsync(TimeSpan.FromSeconds(1));
            if (!StillCurrent()) return;
            var viewport = metrics.CssVisualViewport;
            var scale = Math.Min(1, Math.Min(320 / viewport.ClientWidth, 180 / viewport.ClientHeight));
            if (!double.IsFinite(scale) || scale <= 0) return;
            // Scaling a CDP screenshot temporarily resizes Chromium's live
            // compositor, exposing a gray frame during native tab switches.
            // Capture its existing viewport and shrink only the decoded image.
            var capture = await client.Page.CaptureScreenshotAsync(CaptureScreenshotFormat.Jpeg, quality: 60, fromSurface: true,
                captureBeyondViewport: false, optimizeForSpeed: true).WaitObservedAsync(TimeSpan.FromSeconds(1));
            if (!StillCurrent() || capture.Data.Length > 768 * 1024) return;
            var bytes = capture.Data;
            var bitmap = await Task.Run(() =>
            {
                using var stream = new MemoryStream(bytes, writable: false);
                var result = new BitmapImage(); result.BeginInit(); result.CacheOption = BitmapCacheOption.OnLoad;
                result.DecodePixelWidth = Math.Clamp((int)Math.Ceiling(viewport.ClientWidth * scale), 1, 320);
                result.DecodePixelHeight = Math.Clamp((int)Math.Ceiling(viewport.ClientHeight * scale), 1, 180);
                result.StreamSource = stream; result.EndInit(); result.Freeze();
                return result;
            });
            if (!StillCurrent()) return;
            previewCache.Remove(tab);
            previewCache.AddLast(tab);
            tab.PreviewImage = bitmap;
            while (previewCache.Count > MaximumTabPreviews)
            {
                var oldest = previewCache.First!.Value;
                previewCache.RemoveFirst();
                oldest.PreviewImage = null;
            }
        }
        catch (Exception) { /* Unavailable compositor/protocol leaves useful text details intact. */ }
        finally
        {
            if (acquired) previewCaptureGate.Release();
            previewRequests.Remove(tab);
        }
    }

    private bool CanPreviewTab(BrowserTab tab) => !closed && WindowState != WindowState.Minimized &&
        !clearingBrowsingData && AppearancePreferences.ShowTabPreviews &&
        !tab.IsPrivate && !tab.IsDormant && !tab.IsLoading && !tab.IsBurning && !tab.IsTransferring &&
        IsCurrentBrowser(tab, tab.Browser) && tab.Browser.IsBrowserInitialized && !tab.Browser.IsLoading &&
        tab.Browser is TabWebBrowser { Presentation.IsWaiting: false } &&
        (IsStartPage(tab.Browser.Address) || IsHuntingPage(tab.Browser.Address) || IsErrorPage(tab.Browser.Address) ||
         // Settings too, except its Search History page: a locked history must not show in a picture.
         IsSettingsPage(tab.Browser.Address) && !tab.IsHistorySection || Uri.TryCreate(tab.Browser.Address, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https");

    private void InvalidateTabPreview(BrowserTab tab)
    {
        tab.PreviewEpoch++;
        tab.PreviewImage = null;
        previewCache.Remove(tab);
    }

    private void ClearTabPreviews()
    {
        previewRevision++;
        previewCache.Clear();
        foreach (var tab in tabs) InvalidateTabPreview(tab);
    }
}
