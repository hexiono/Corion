using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CefSharp;
using CefSharp.DevTools.Page;
using CefSharp.Wpf.HwndHost;

namespace Corion.Shell;

// UiOptions.NewTabSnapshot: a new tab shows a picture of the last start page while its own start page loads,
// instead of the bare wallpaper (~0.35 s). One picture per window, half resolution (~2 MB), RAM only.
public partial class MainWindow
{
    private Brush? startPageSnapshot;
    private Size startPageSnapshotSize;
    private DateTime startPageSnapshotUtc;
    private bool startPageSnapshotBusy;

    private void QueueStartPageSnapshot(BrowserTab tab, ChromiumWebBrowser browser)
    {
        if (!UiOptions.NewTabSnapshot || IsPrivateWindow || tab.IsPrivate || startPageSnapshotBusy || splitLeft is not null) return;
        if (startPageSnapshot is not null && SameSnapshotSize() && DateTime.UtcNow - startPageSnapshotUtc < TimeSpan.FromSeconds(5)) return;
        startPageSnapshotBusy = true;
        _ = CaptureStartPageSnapshotAsync(tab, browser);
    }

    private async Task CaptureStartPageSnapshotAsync(BrowserTab tab, ChromiumWebBrowser browser)
    {
        try
        {
            await Task.Delay(700); // after the page's own reveal fade
            bool Current() => IsCurrentBrowser(tab, browser) && activeTab == tab && splitLeft is null &&
                IsNormalStartPage(browser.Address) && browser.Visibility == Visibility.Visible && WindowState != WindowState.Minimized;
            if (!Current() || !browser.IsBrowserInitialized) return;
            var size = new Size(BrowserHost.ActualWidth, BrowserHost.ActualHeight);
            using var client = browser.GetDevToolsClient();
            var capture = await client.Page.CaptureScreenshotAsync(CaptureScreenshotFormat.Jpeg, quality: 75, fromSurface: true,
                captureBeyondViewport: false, optimizeForSpeed: true).WaitObservedAsync(TimeSpan.FromSeconds(1));
            if (!Current() || capture.Data.Length > 4 * 1024 * 1024) return;
            var bytes = capture.Data;
            var brush = await Task.Run(() =>
            {
                using var stream = new MemoryStream(bytes, writable: false);
                var bitmap = new BitmapImage();
                bitmap.BeginInit(); bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.DecodePixelWidth = Math.Clamp((int)(size.Width / 2), 320, 1280);
                bitmap.StreamSource = stream; bitmap.EndInit(); bitmap.Freeze();
                var result = new ImageBrush(bitmap) { Stretch = Stretch.Fill };
                result.Freeze();
                return result;
            });
            if (!Current()) return;
            startPageSnapshot = brush;
            startPageSnapshotSize = size;
            startPageSnapshotUtc = DateTime.UtcNow;
        }
        catch (Exception) { /* No picture: new tabs keep the wallpaper. */ }
        finally { startPageSnapshotBusy = false; }
    }

    private bool SameSnapshotSize() =>
        Math.Abs(BrowserHost.ActualWidth - startPageSnapshotSize.Width) < 2 && Math.Abs(BrowserHost.ActualHeight - startPageSnapshotSize.Height) < 2;

    // Only for a normal start page in a normal window, at the size it was taken, outside split view.
    private Brush? NewTabSnapshotFor(string? address) =>
        UiOptions.NewTabSnapshot && !IsPrivateWindow && splitLeft is null && startPageSnapshot is not null &&
        IsNormalStartPage(address) && SameSnapshotSize() ? startPageSnapshot : null;

    private void ForgetStartPageSnapshot() => startPageSnapshot = null;

    // The Mods "CORION letters picture" (not GIFs, not in private windows), else the cave horse.
    internal Uri? CorionLettersPicture()
    {
        if (IsPrivateWindow) return null;
        var picture = AppearancePreferences.Customization?.WordmarkPicture;
        return string.IsNullOrEmpty(picture) ? null : ModsMediaStore.Resolve(picture);
    }
}
