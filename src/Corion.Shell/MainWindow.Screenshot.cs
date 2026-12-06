using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using CefSharp;
using CefSharp.DevTools.Page;

namespace Corion.Shell;

public partial class MainWindow
{
    // Full-page captures are capped so one huge page cannot exhaust memory.
    internal const int MaximumScreenshotWidth = 8000;
    internal const int MaximumScreenshotHeight = 16000;
    private bool screenshotBusy;

    internal bool CanTakeScreenshot => CanUsePageTools(activeTab) && !screenshotBusy;

    internal async void TakeScreenshot(bool fullPage)
    {
        if (!CanTakeScreenshot || activeTab is not { } tab) return;
        CloseAllPopups();
        screenshotBusy = true;
        var browser = tab.Browser;
        try
        {
            using var client = browser.GetDevToolsClient();
            Viewport? clip = null;
            var cut = false;
            if (fullPage)
            {
                var metrics = await client.Page.GetLayoutMetricsAsync().WaitObservedAsync(TimeSpan.FromSeconds(3));
                var content = metrics.CssContentSize;
                var width = Math.Max(1, Math.Min(content.Width, MaximumScreenshotWidth));
                var height = Math.Max(1, Math.Min(content.Height, MaximumScreenshotHeight));
                cut = content.Height > MaximumScreenshotHeight || content.Width > MaximumScreenshotWidth;
                clip = new Viewport { X = 0, Y = 0, Width = width, Height = height, Scale = 1 };
            }
            var capture = await client.Page.CaptureScreenshotAsync(CaptureScreenshotFormat.Png, clip: clip, fromSurface: true,
                captureBeyondViewport: fullPage).WaitObservedAsync(TimeSpan.FromSeconds(20));
            if (closed || !tabs.Contains(tab)) return;
            var bytes = capture.Data;
            var bitmap = await Task.Run(() =>
            {
                using var stream = new MemoryStream(bytes, writable: false);
                var image = new BitmapImage(); image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = stream; image.EndInit(); image.Freeze();
                return (BitmapSource)image;
            });
            if (closed) return;
            var window = new ScreenshotWindow(this, bitmap, tab.DisplayTitle);
            window.Show();
            if (cut) CorionMessageBox.Show(window, "This page is very long, so the screenshot stops at " + MaximumScreenshotHeight.ToString("N0") + " pixels.",
                "Corion", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception error) when (IsPageScriptFailure(error) || error is NotSupportedException or FileFormatException)
        {
            if (!closed) CorionMessageBox.Show(this, "Corion couldn't take a screenshot of this page. Try again once it has finished loading.",
                "Corion", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        finally { screenshotBusy = false; }
    }
}
