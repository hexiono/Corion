using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using CefSharp;
using CefSharp.Handler;
using CefSharp.Wpf.HwndHost;

namespace Corion.Shell;

public partial class MainWindow
{
    private DispatcherTimer? findDebounce;
    private bool findLastHadMatches, findSelectFirst;
    private BrowserTab? findTab;
    private long findEpoch;
    private volatile bool findOpen;
    private string findSubmittedText = string.Empty;
    private bool findSubmittedCase;
    private Popup? zoomPopup;
    private TextBlock? zoomValue, zoomNotice;
    private Button? zoomMinus, zoomPlus;
    private static readonly int[] ZoomSteps = [50, 67, 75, 80, 90, 100, 110, 125, 150, 175, 200, 250, 300];

    private void InitializePageTools()
    {
        findDebounce = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(120) };
        findDebounce.Tick += (_, _) => { findDebounce.Stop(); SearchPage(false, true); };
        services.SiteZoom.Changed += SiteZoomChanged;
    }

    private bool CanUsePageTools(BrowserTab? tab) => tab is not null && !closed && !clearingBrowsingData &&
        tabs.Contains(tab) && !tab.IsBurning && !tab.IsTransferring && tab.BurnError is null && !tab.IsDormant &&
        !tab.BrowserClosing && !tab.Browser.IsDisposed && tab.Browser.IsBrowserInitialized;

    // Settings has its own search box with a "Ctrl F" hint, so Ctrl+F there goes to that box, not the find bar.
    private bool FocusSettingsSearch()
    {
        if (closed || clearingBrowsingData || activeTab is not { } tab || !IsSettingsPage(tab.Browser.Address) ||
            !CanUsePageTools(tab) || !tab.Browser.CorionCanRunScripts()) return false;
        if (findOpen) CloseFind(false);
        tab.Browser.Focus();
        tab.Browser.ExecuteScriptAsync("(() => { const box = document.getElementById('settings-search'); " +
            "if (box && /\\/settings\\.html$/i.test(decodeURIComponent(location.pathname))) { box.focus(); box.select(); } })();");
        return true;
    }

    private void ShowFind() => ShowFind(false);
    private void ShowFind(bool previous)
    {
        if (closed || clearingBrowsingData || activeTab is null) return;
        if (isFullscreen) ChangeFullscreen(false);
        CloseAllPopups();
        keyboardFocusTarget = null;
        addressEditing = false;
        if (findTab != activeTab) CloseFind(false);
        findTab = activeTab;
        var cover = findOpen ? null : ChromeSweep.Cover(this, MotionEnabled);
        findOpen = true;
        FindBar.Visibility = Visibility.Visible;
        FindRow.Height = new GridLength(42);
        cover?.Fade();
        if (System.Windows.Interop.HwndSource.FromVisual(FindBox) is System.Windows.Interop.HwndSource source) SetNativeFocus(source.Handle);
        FindBox.Focus(); Keyboard.Focus(FindBox); FindBox.SelectAll();
        SearchPage(previous, true);
    }

    private void CloseFind(bool focusPage = true)
    {
        findDebounce?.Stop();
        Interlocked.Increment(ref findEpoch);
        var previous = findTab;
        var cover = findOpen && !closed ? ChromeSweep.Cover(this, MotionEnabled) : null;
        findTab = null; findOpen = false;
        FindBar.Visibility = Visibility.Collapsed; FindRow.Height = new GridLength(0);
        cover?.Fade();
        findSubmittedText = string.Empty;
        if (CanUsePageTools(previous))
        {
            try { previous!.Browser.StopFinding(true); }
            catch (ObjectDisposedException) { }
        }
        FindCount.Text = "0 / 0";
        if (previous?.IsPrivate == true || previous?.IsBurning == true || clearingBrowsingData) FindBox.Clear();
        if (focusPage && CanUsePageTools(activeTab)) RequestSelectedPageFocus();
    }

    private void CloseFindClick(object sender, RoutedEventArgs e) => CloseFind();
    private void FindTextChanged(object sender, TextChangedEventArgs e) => QueueFind();
    private void FindCaseChanged(object sender, RoutedEventArgs e) => QueueFind();
    private void QueueFind()
    {
        if (!findOpen || findDebounce is null) return;
        Interlocked.Increment(ref findEpoch);
        FindCount.Text = FindBox.Text.Length == 0 ? "0 / 0" : "Searching…";
        findDebounce.Stop(); findDebounce.Start();
    }
    private void FindPrevious(object sender, RoutedEventArgs e) => SearchPage(true, false);
    private void FindNext(object sender, RoutedEventArgs e) => SearchPage(false, false);
    private void FindKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true; SearchPage(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift), false);
    }

    private void NextFindMatch(bool previous)
    {
        if (!findOpen) { ShowFind(previous); return; }
        SearchPage(previous, false);
    }

    private void SearchPage(bool previous, bool restart)
    {
        findDebounce?.Stop();
        if (!findOpen || findTab != activeTab || !CanUsePageTools(findTab))
        {
            if (findOpen) FindCount.Text = "Not ready";
            return;
        }
        var tab = findTab!;
        var query = FindBox.Text;
        var matchCase = FindMatchCase.IsChecked == true;
        try
        {
            if (query.Length == 0)
            {
                Interlocked.Increment(ref findEpoch);
                tab.Browser.StopFinding(true); findSubmittedText = string.Empty;
                FindCount.Text = "0 / 0"; return;
            }
            // Enter after a search that found nothing searched "next" in that empty result and stayed on "No matches"
            // even when the page had changed (a picture viewer closed, more content loaded); search the page again instead.
            var next = !restart && findSubmittedText == query && findSubmittedCase == matchCase && findLastHadMatches;
            // Chromium keeps its last result for the same words, so a fresh search for them is cleared first.
            var reset = !next && findSubmittedText == query && findSubmittedCase == matchCase;
            if (!next) { Interlocked.Increment(ref findEpoch); findLastHadMatches = false; findSelectFirst = true; }
            findSubmittedText = query; findSubmittedCase = matchCase;
            _ = ExecuteFindAsync(tab, tab.Browser, query, previous, matchCase, next, findEpoch, reset);
        }
        catch (ObjectDisposedException) { FindCount.Text = "Not ready"; }
    }

    private async Task ExecuteFindAsync(BrowserTab tab, ChromiumWebBrowser view, string query,
        bool previous, bool matchCase, bool next, long epoch, bool reset = false)
    {
        var navigation = (view as TabWebBrowser)?.NativeNavigationVersion;
        var handler = view.FindHandler as PageFindHandler;
        if (handler is null) return;
        try
        {
            await Cef.UIThreadTaskFactory.StartNew(() =>
            {
                if (closed || view.IsDisposed || Interlocked.Read(ref findEpoch) != epoch ||
                    (view as TabWebBrowser)?.NativeNavigationVersion != navigation) return;
                // Tag the request on the same CEF thread immediately before Find.
                // Earlier callbacks keep their old epoch; Chromium rejects older
                // query sessions after StartFinding advances its native session.
                var host = view.GetBrowser()?.GetHost();
                if (host is null || host.IsDisposed) return;
                if (reset) host.StopFinding(false);
                handler.BeginRequest(epoch, navigation);
                host.Find(query, !previous, matchCase, next);
            });
        }
        catch (Exception error) when (error is ObjectDisposedException or InvalidOperationException or TaskCanceledException)
        {
            if (findEpoch == epoch && findTab == tab && findOpen) FindCount.Text = "Not ready";
        }
    }

    private sealed class PageFindHandler(MainWindow window, BrowserTab tab, ChromiumWebBrowser view) : FindHandler
    {
        private int latestIdentifier;
        private long submittedEpoch = -1;
        private long? submittedNavigation;
        internal void BeginRequest(long epoch, long? navigation) { submittedEpoch = epoch; submittedNavigation = navigation; }
        protected override void OnFindResult(IWebBrowser chromiumWebBrowser, IBrowser browser, int identifier, int count,
            CefSharp.Structs.Rect selectionRect, int activeMatchOrdinal, bool finalUpdate)
        {
            // CEF owns the callback wrappers; copy primitives and never retain them.
            if (identifier < latestIdentifier) return;
            latestIdentifier = identifier;
            var epoch = submittedEpoch;
            var navigation = submittedNavigation;
            window.QueueUi(() =>
            {
                if (!window.findOpen || window.findTab != tab || window.activeTab != tab ||
                    !window.IsCurrentBrowser(tab, view) || window.findEpoch != epoch ||
                    window.FindBox.Text.Length == 0 || window.findSubmittedText != window.FindBox.Text ||
                    window.findSubmittedCase != (window.FindMatchCase.IsChecked == true) ||
                    (view as TabWebBrowser)?.NativeNavigationVersion != navigation || identifier != Volatile.Read(ref latestIdentifier)) return;
                if (finalUpdate) window.findLastHadMatches = count > 0;
                // A new search lit up every match but selected none ("0 / 58") until Enter. Go to the first one, as Chrome does.
                if (finalUpdate && count > 0 && activeMatchOrdinal <= 0 && window.findSelectFirst)
                {
                    window.findSelectFirst = false;
                    window.SearchPage(false, false);
                    return;
                }
                if (finalUpdate) window.findSelectFirst = false;
                window.FindCount.Text = count == 0 ? finalUpdate ? "No matches" : "Searching…" :
                    Math.Max(0, activeMatchOrdinal) + " / " + count;
            });
        }
    }

    private void OpenZoomPopover(object sender, RoutedEventArgs e)
    {
        if (zoomPopup is null)
        {
            // UI preview: round − and + around a big percentage, Reset as a small chip.
            var panel = new StackPanel(); panel.Children.Add(FlyoutText("Page zoom", true));
            var controls = new Grid { Margin = new Thickness(0, 4, 0, 4) };
            controls.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            controls.ColumnDefinitions.Add(new ColumnDefinition());
            controls.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Button Round(string glyph, Action action)
            {
                var path = new System.Windows.Shapes.Path { Data = System.Windows.Media.Geometry.Parse(glyph), Width = 12, Height = 12, Stretch = System.Windows.Media.Stretch.Uniform,
                    StrokeThickness = 1.7, StrokeStartLineCap = System.Windows.Media.PenLineCap.Round, StrokeEndLineCap = System.Windows.Media.PenLineCap.Round };
                path.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "ChromeText");
                var round = new Button { Content = path, Width = 36, Height = 36, Style = (Style)FindResource("AddressEndButton"), BorderThickness = new Thickness(1) };
                round.SetResourceReference(Control.BorderBrushProperty, "ChromeDivider");
                round.Click += (_, _) => action();
                return round;
            }
            zoomMinus = Round("M2,8 L14,8", () => ChangeZoom(-1));
            zoomPlus = Round("M2,8 L14,8 M8,2 L8,14", () => ChangeZoom(1));
            zoomValue = FlyoutText("100%"); zoomValue.Margin = new Thickness(0); zoomValue.FontSize = 22; zoomValue.FontWeight = FontWeights.SemiBold;
            zoomValue.SetResourceReference(TextBlock.ForegroundProperty, "ChromeText");
            zoomValue.TextAlignment = TextAlignment.Center; zoomValue.VerticalAlignment = VerticalAlignment.Center;
            AutomationProperties.SetName(zoomMinus, "Zoom out"); AutomationProperties.SetName(zoomPlus, "Zoom in");
            Grid.SetColumn(zoomValue, 1); Grid.SetColumn(zoomPlus, 2);
            controls.Children.Add(zoomMinus); controls.Children.Add(zoomValue); controls.Children.Add(zoomPlus);
            panel.Children.Add(controls);
            var reset = new Button { Content = "Reset to 100%", Style = (Style)FindResource("FlyoutRowButton"), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0) };
            reset.Click += (_, _) => ChangeZoom(0); AutomationProperties.SetName(reset, "Reset zoom");
            panel.Children.Add(reset);
            zoomNotice = FlyoutText(""); zoomNotice.Margin = new Thickness(0, 10, 0, 0); zoomNotice.TextAlignment = TextAlignment.Center; panel.Children.Add(zoomNotice);
            var find = FlyoutButton("Find in page · Ctrl+F", ShowFind); find.HorizontalContentAlignment = HorizontalAlignment.Center;
            panel.Children.Add(find);
            zoomPopup = CreateShellFlyout(ZoomButton, panel, 250);
        }
        ToggleToolbarPopup(zoomPopup, ZoomButton, RefreshZoomDisplay);
    }

    private void ChangeZoom(int direction)
    {
        if (!CanUsePageTools(activeTab)) return;
        var tab = activeTab!;
        var address = tab.Browser.Address;
        var current = tab.ZoomPercent;
        var percent = direction == 0 ? 100 : direction > 0 ?
            ZoomSteps.FirstOrDefault(value => value > current, 300) : ZoomSteps.LastOrDefault(value => value < current, 50);
        tab.ZoomPercent = percent;
        if (tab.IsPrivate) tab.PrivateZoomSite = SiteZoomStore.SiteKey(address) ?? address;
        ApplyZoom(tab, percent);
        if (!tab.IsPrivate && SiteZoomStore.SiteKey(address) is not null)
        {
            try { services.SiteZoom.Set(address, percent); }
            catch (System.IO.IOException error) { CrashLog.Write("Site zoom save unavailable", error); }
        }
        RefreshZoomDisplay();
    }

    private void ApplyZoom(BrowserTab tab, int percent)
    {
        if (!CanUsePageTools(tab)) return;
        try { tab.Browser.SetZoomLevel(Math.Log(percent / 100.0) / Math.Log(1.2)); }
        catch (ObjectDisposedException) { }
    }

    private void ApplyNavigationZoom(BrowserTab tab, ChromiumWebBrowser view)
    {
        if (!IsCurrentBrowser(tab, view) || !CanUsePageTools(tab)) return;
        var address = view.Address;
        var key = SiteZoomStore.SiteKey(address) ?? address;
        var percent = tab.IsPrivate ? tab.PrivateZoomSite == key ? tab.ZoomPercent : 100 : services.SiteZoom.Get(address);
        if (IsSettingsPage(address) || IsResearchPage(address)) percent = (int)Math.Round(100 * NativeToolAccessibility.TextScale);
        tab.ZoomPercent = percent;
        if (tab.IsPrivate) tab.PrivateZoomSite = key;
        ApplyZoom(tab, percent);
        if (activeTab == tab) RefreshZoomDisplay();
    }

    private void SiteZoomChanged(string key) => QueueUi(() =>
    {
        foreach (var tab in tabs.Where(entry => !entry.IsPrivate && SiteZoomStore.SiteKey(entry.Browser.Address) == key))
            ApplyNavigationZoom(tab, tab.Browser);
    });

    private void RefreshZoomDisplay()
    {
        var ready = CanUsePageTools(activeTab);
        var percent = activeTab?.ZoomPercent ?? 100;
        ZoomButton.IsEnabled = ready;
        ZoomButton.ToolTip = "Page zoom · " + percent + "% (Ctrl+plus/minus/0)";
        AutomationProperties.SetName(ZoomButton, "Page zoom " + percent + " percent");
        if (zoomValue is null || zoomNotice is null) return;
        zoomValue.Text = percent + "%";
        zoomMinus!.IsEnabled = ready && percent > 50; zoomPlus!.IsEnabled = ready && percent < 300;
        zoomNotice.Text = activeTab?.IsPrivate == true ? "Private tab: zoom is not saved." :
            services.SiteZoom.LoadError is not null || services.SiteZoom.SaveError is not null ? "Zoom changed; saving is unavailable. See crash.log." :
            SiteZoomStore.SiteKey(activeTab?.Address ?? "") is null ? "Internal page: zoom is temporary." : "Remembered for this site.";
    }

    private void RetirePageTools(BrowserTab tab)
    {
        if (findTab == tab) CloseFind(false);
        tab.ReaderRequestEpoch++;
        tab.ReaderExtractionPending = false;
    }

    private void DisposePageTools()
    {
        findDebounce?.Stop(); services.SiteZoom.Changed -= SiteZoomChanged;
        CloseFind(false);
        if (zoomPopup is not null) { zoomPopup.IsOpen = false; zoomPopup.Child = null; zoomPopup.PlacementTarget = null; }
    }
}
