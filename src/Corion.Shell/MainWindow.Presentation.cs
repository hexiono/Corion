using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CefSharp;
using CefSharp.Wpf.HwndHost;

namespace Corion.Shell;

public partial class MainWindow
{
    private static Brush WarmBackground = CreateWarmBackground();
    private static readonly Lazy<Task<Brush?>> WarmWallpaperBackground = new(() => Task.Run(CreateWarmWallpaperBackground));
    private static Brush PrivateWarmBackground = Brushes.Black;
    private static readonly Lazy<Task<Brush?>> PrivateWallpaperBackground = new(() => Task.Run(() =>
        CreateWarmWallpaperBackground("private-cave.jpg", Color.FromArgb(179, 5, 9, 14))));

    private void InitializeBrowserPresentationBackground()
    {
        BrowserHost.Background = IsPrivateWindow ? PrivateWarmBackground : WarmBackground;
        _ = ApplyWarmWallpaperBackgroundAsync();
    }

    private async Task ApplyWarmWallpaperBackgroundAsync()
    {
        try
        {
            var brush = await WarmWallpaperBackground.Value.ConfigureAwait(false);
            var privateBrush = await PrivateWallpaperBackground.Value.ConfigureAwait(false);
            if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
            // The shared decode happens off the UI thread. Frozen WPF resources may
            // cross threads; only assignments to live controls use this dispatcher.
            await Dispatcher.InvokeAsync(() =>
            {
                if (closed) return;
                if (brush is not null) WarmBackground = brush;
                if (privateBrush is not null) PrivateWarmBackground = privateBrush;
                BrowserHost.Background = IsPrivateWindow ? PrivateWarmBackground : WarmBackground;
                foreach (var tab in tabs)
                    if (IsStartPage(tab.PendingAddress ?? tab.Browser.Address) && tab.Container.Background is not null)
                        tab.Container.Background = StartPagePlaceholder(tab.PendingAddress ?? tab.Browser.Address);
            });
        }
        catch (OperationCanceledException) when (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
        {
            // A pending dispatcher assignment is canceled during normal shutdown.
        }
        catch (Exception error)
        {
            // Observe worker and dispatcher failures from this fire-and-forget
            // operation. The frozen warm color remains available as fallback.
            Trace.TraceWarning("Start-page placeholder preparation failed: {0}", error.Message);
        }
    }

    private static Brush CreateWarmBackground()
    {
        var brush = new SolidColorBrush(Color.FromRgb(26, 23, 21));
        brush.Freeze();
        return brush;
    }

    private static Brush? CreateWarmWallpaperBackground() =>
        CreateWarmWallpaperBackground("bhimbetka-hunt.jpg", Color.FromArgb(102, 0, 0, 0));

    private static Brush? CreateWarmWallpaperBackground(string filename, Color overlay)
    {
        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            // 5.0-Chromium lean: it is shown at 1280 px, so decode the 1920 copy, not the 3840 original (faster startup).
            var smaller = Path.Combine(AppContext.BaseDirectory, "assets", "backgrounds", Path.GetFileNameWithoutExtension(filename) + "-1920.jpg");
            bitmap.UriSource = new Uri(File.Exists(smaller) ? smaller : Path.Combine(AppContext.BaseDirectory, "assets", "backgrounds", filename), UriKind.Absolute);
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.DecodePixelWidth = 1280;
            bitmap.EndInit();
            bitmap.Freeze();
            var bounds = new Rect(0, 0, bitmap.PixelWidth, bitmap.PixelHeight);
            var drawing = new DrawingGroup();
            drawing.Children.Add(new GeometryDrawing(new ImageBrush(bitmap), null, new RectangleGeometry(bounds)));
            drawing.Children.Add(new GeometryDrawing(new SolidColorBrush(overlay), null,
                new RectangleGeometry(bounds)));
            var brush = new DrawingBrush(drawing) { Stretch = Stretch.UniformToFill };
            brush.Freeze();
            return brush;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
        {
            Trace.TraceWarning("Start-page placeholder image unavailable: {0}", error.Message);
            return null;
        }
    }

    // The wallpaper behind every tab (BrowserHost) already is this window's start-page picture: a start page in
    // its own kind of window needs no copy (software WPF drew each copy on every repaint). Null shows BrowserHost.
    private Brush? StartPagePlaceholder(string? address) => NewTabSnapshotFor(address) ??
        (IsPrivateStartPage(address) ? (IsPrivateWindow ? null : PrivateWarmBackground) : (IsPrivateWindow ? WarmBackground : null));

    private static bool IsBootstrapAddress(string? address) => BrowserBootstrap.IsBootstrapAddress(address);

    private void PrepareBrowserPresentation(BrowserTab tab, ChromiumWebBrowser browser, string address)
    {
        if (browser is not TabWebBrowser view) return;
        view.Presentation.Begin(address);
        tab.Container.Background = IsStartPage(address) ? StartPagePlaceholder(address) : Brushes.Black;
        tab.ParkedBackground = null;
        // HwndHost cannot alpha-blend or sit below a WPF overlay. Hidden keeps
        // its HWND attached and loading while the warm native shell is visible.
        if (IsStartPage(address) || IsSettingsPage(address) || browser.Visibility != Visibility.Visible)
            browser.Visibility = Visibility.Hidden;
        _ = RevealFallbackAsync(tab, browser, view.Presentation.Version);
    }

    private async Task RevealFallbackAsync(BrowserTab tab, ChromiumWebBrowser browser, int version)
    {
        // One delayed check handles a failed readiness post. No render/poll loop.
        await Task.Delay(TimeSpan.FromSeconds(3));
        if (IsCurrentBrowser(tab, browser) && browser is TabWebBrowser view && view.Presentation.Version == version &&
            (IsStartPage(browser.Address) || IsSettingsPage(browser.Address)))
            await TryRevealBrowserAsync(tab, browser, allowDegradedReveal: true);
    }

    private async Task TryRevealBrowserAsync(BrowserTab tab, ChromiumWebBrowser browser,
        string? announcedDocumentId = null, string? completedAddress = null, bool allowDegradedReveal = false,
        bool committedNavigation = false)
    {
        if (!IsCurrentBrowser(tab, browser) || tab.IsBurning || browser is not TabWebBrowser view ||
            !view.Presentation.IsWaiting || IsBootstrapAddress(browser.Address)) return;
        var presentation = view.Presentation;
        var version = presentation.Version;
        var address = browser.Address;
        if (!SamePresentationAddress(address, presentation.ExpectedAddress)) return;
        if (completedAddress is not null && !SamePresentationAddress(address, completedAddress)) return;

        if (!IsStartPage(address) && !IsSettingsPage(address))
        {
            // WebUI and network pages must be allowed to paint once their main
            // document commits. Slow scripts/subframes must not hide the HWND
            // until the whole page finishes. Bundled pages keep their veil.
            if (!committedNavigation && completedAddress is null) return;
            if (presentation.TryComplete(version, "external"))
            {
                browser.Visibility = Visibility.Visible;
                view.RecordPresentationReady();
            QueueDefaultSpeedMaintenance();
                ScheduleTabPreview(tab);
                if(tab==modsEditTab) PublishModsEditor();
            }
            return;
        }

        if (!presentation.TryBeginProbe(version, allowDegradedReveal)) return;
        try
        {
            if (!browser.IsBrowserInitialized || !browser.CorionCanRunScripts()) return;
            // Verify the ID in the current renderer context, rather than trusting
            // an earlier ready message queued before a same-URL reload.
            var snapshot = await browser.CorionEvaluateAsync(
                "JSON.stringify({ href: location.href, documentId: window.corionPresentation?.documentId ?? null, " +
                "ready: window.corionPresentation?.ready === true, domReady: document.readyState !== 'loading' })", timeout: TimeSpan.FromSeconds(2));
            if (!IsCurrentBrowser(tab, browser) || tab.IsBurning || presentation.Version != version ||
                !SamePresentationAddress(browser.Address, address) || !snapshot.Success || snapshot.Result is not string json)
                return;
            using var payload = JsonDocument.Parse(json);
            var root = payload.RootElement;
            if (!root.TryGetProperty("href", out var href) || href.ValueKind != JsonValueKind.String ||
                !SamePresentationAddress(href.GetString()!, address))
                return;
            var documentId = root.TryGetProperty("documentId", out var idValue) && idValue.ValueKind == JsonValueKind.String
                ? idValue.GetString() : null;
            var isReady = root.TryGetProperty("ready", out var ready) && ready.ValueKind == JsonValueKind.True;
            var domReady = root.TryGetProperty("domReady", out var dom) && dom.ValueKind == JsonValueKind.True;
            var degraded = !isReady && domReady && (documentId is null || allowDegradedReveal);
            if ((!isReady && !degraded) || (announcedDocumentId is not null && announcedDocumentId != documentId) ||
                !presentation.TryComplete(version, documentId ?? "script-unavailable")) return;

            browser.Visibility = Visibility.Visible;
            view.RecordPresentationReady();
            QueueDefaultSpeedMaintenance();
            ScheduleTabPreview(tab);
            if(tab==modsEditTab) PublishModsEditor();
            if (IsNormalStartPage(address))
            {
                // UiOptions.NewTabSnapshot: the page now covers its picture; drop it so WPF stops drawing it.
                if (ReferenceEquals(tab.Container.Background, startPageSnapshot) && startPageSnapshot is not null) tab.Container.Background = null;
                QueueStartPageSnapshot(tab, browser);
            }
            var animate = SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast ? "true" : "false";
            // Start renders its usable page before posting readiness. Settings
            // still starts its short cover transition after HWND visibility.
            var reveal = degraded
                ? "document.getElementById('presentation-veil')?.remove(); document.documentElement.classList.add('presentation-revealed');"
                : "window.corionPresentation?.reveal(" + JsonSerializer.Serialize(documentId) + "," + animate + ");";
            // Check again inside the renderer: the WPF Address property may lag
            // a navigation, and queued scripts can enter a newer same-URL page.
            browser.ExecuteScriptAsync("(() => { const expected = new URL(" + JsonSerializer.Serialize(address) + "); " +
                "const current = new URL(location.href); if (current.protocol === expected.protocol && " +
                "current.hostname.toLowerCase() === expected.hostname.toLowerCase() && " +
                "decodeURIComponent(current.pathname).toLowerCase() === decodeURIComponent(expected.pathname).toLowerCase() && " +
                "(window.corionPresentation?.documentId ?? null) === " + JsonSerializer.Serialize(documentId) + ") { " + reveal + " } })();");
            RefreshStartPageVisibility();
            if (activeTab == tab)
            {
                UpdateAddressIndicators();
                if (IsNormalStartPage(address) && dashboardDocumentId is null && dashboardPendingRequestId is null)
                    UpdateDashboard(tab); // on a cold start the load-end update can come before the page can take it
                    PublishDashboardPreferences(tab);
            }
        }
        catch (Exception error)
        {
            Trace.TraceWarning("Page reveal skipped: {0}", error.Message);
        }
        finally
        {
            // Coalesce repeated selection/ready messages, while retaining a
            // readiness signal that arrived during an earlier renderer probe.
            if (presentation.EndProbe(version, out var degradedRetry))
                _ = TryRevealBrowserAsync(tab, browser, allowDegradedReveal: degradedRetry);
        }
    }

    private static bool SamePresentationAddress(string first, string second) =>
        SameLocalPage(first, second) || string.Equals(first, second, StringComparison.Ordinal);

    private async Task RefreshBackAvailabilityAsync(BrowserTab tab, ChromiumWebBrowser browser)
    {
        if (activeTab != tab || !IsCurrentBrowser(tab, browser)) return;
        var address = browser.Address;
        var version = (browser as TabWebBrowser)?.Presentation.Version;
        BackButton.IsEnabled = !tab.IsBurning && !IsBootstrapAddress(address) &&
            browser.IsBrowserInitialized && (IsSettingsPage(address) || IsErrorPage(address) || browser.CanGoBack);
        if (!BackButton.IsEnabled || IsSettingsPage(address) || IsErrorPage(address)) return;
        try
        {
            using var client = browser.GetDevToolsClient();
            var history = await client.Page.GetNavigationHistoryAsync().WaitObservedAsync(TimeSpan.FromSeconds(2));
            if (activeTab != tab || !IsCurrentBrowser(tab, browser) || browser.Address != address || tab.IsBurning ||
                (browser as TabWebBrowser)?.Presentation.Version != version) return;
            BackButton.IsEnabled = history.Entries.Take(history.CurrentIndex)
                .Any(entry => !IsBootstrapAddress(entry.Url) && !IsErrorPage(entry.Url));
        }
        catch (Exception error)
        {
            if (activeTab == tab && IsCurrentBrowser(tab, browser) && browser.Address == address &&
                (browser as TabWebBrowser)?.Presentation.Version == version) BackButton.IsEnabled = false;
            Trace.TraceWarning("Back history unavailable: {0}", error.Message);
        }
    }

    private async void NavigateBack(object sender, RoutedEventArgs e) => await NavigateBackAsync();

    private async Task NavigateBackAsync()
    {
        if(!GuardModsIntent(()=>_ = NavigateBackAsync()))return;
        if (activeTab is not { } tab || !IsCurrentBrowser(tab, tab.Browser) || tab.IsBurning ||
            clearingBrowsingData || !tab.Browser.IsBrowserInitialized) return;
        var browser = tab.Browser;
        var address = browser.Address;
        var version = (browser as TabWebBrowser)?.Presentation.Version;
        CloseAllPopups();
        if (IsSettingsPage(address))
        {
            if (!browser.CorionCanRunScripts()) return;
            var homepage = StartAddressFor(tab);
            PrepareBrowserPresentation(tab, browser, homepage);
            // Replace only the settings entry. Preserve earlier real websites
            // and avoid a Settings -> Start -> Settings Back loop.
            var expected = JsonSerializer.Serialize(settingsAddress);
            browser.ExecuteScriptAsync("(() => { const expected = new URL(" + expected + "); const current = new URL(location.href); " +
                "if (current.protocol === expected.protocol && current.hostname.toLowerCase() === expected.hostname.toLowerCase() && " +
                "decodeURIComponent(current.pathname).toLowerCase() === decodeURIComponent(expected.pathname).toLowerCase()) " +
                "location.replace(" + JsonSerializer.Serialize(homepage) + "); })();");
            return;
        }
        try
        {
            using var client = browser.GetDevToolsClient();
            var history = await client.Page.GetNavigationHistoryAsync().WaitObservedAsync(TimeSpan.FromSeconds(2));
            if (activeTab != tab || !IsCurrentBrowser(tab, browser) || browser.Address != address || tab.IsBurning ||
                (browser as TabWebBrowser)?.Presentation.Version != version) return;
            var previous = history.Entries.Take(history.CurrentIndex).LastOrDefault(entry => !IsBootstrapAddress(entry.Url) && !IsErrorPage(entry.Url) &&
                (!IsErrorPage(address) || entry.Url != tab.FailedAddress));
            if (previous is null) { if (IsErrorPage(address)) Navigate(tab, startAddress); else BackButton.IsEnabled = false; return; }
            await client.Page.NavigateToHistoryEntryAsync(previous.Id).WaitObservedAsync(TimeSpan.FromSeconds(2));
        }
        catch (Exception error)
        {
            Trace.TraceWarning("Back navigation skipped: {0}", error.Message);
        }
    }
}
