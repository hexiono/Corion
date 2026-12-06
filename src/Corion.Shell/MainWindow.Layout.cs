using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shell;
using System.Windows.Threading;
using CefSharp.Wpf.HwndHost;

namespace Corion.Shell;

// Window shape from Settings → Corion Mods → Window shape (26 Nov 2026):
// classic "Tabs on top", dynamic "Toolbar first", compact "One row", vertical "Tabs left", right "Tabs right"
// (the side tab panel on the right edge), plus narrow address bar, site name only, loading line,
// hide the bars (chrome hides until the pointer touches the top edge) and rounded pages.
public partial class MainWindow
{
    private string appliedBrowserLayout = "classic";
    private bool layoutPartsReady;
    private StackPanel? navigationCaptionHost;
    private Border? navigationDragGap;
    private Border? addressProgressBar;
    private ScaleTransform? addressProgressScale;
    private bool addressProgressRunning;
    private string addressFullText = string.Empty;
    private bool addressShowsMinimal;
    private DispatcherTimer? framelessTimer;
    private bool framelessRevealed;
    private DateTime framelessLeftAt = DateTime.MaxValue;
    private readonly HashSet<ChromiumWebBrowser> framedBrowsers = [];
    // One row in a narrow window: the toolbar column is capped at 45% of the window, the buttons and tools keep
    // their width, and the address field shrank to nothing. Below that width One row is shown as Tabs on top
    // (the saved setting stays One row) and comes back once the window is wide enough again.
    private bool compactTooNarrow;
    private const double CompactAddressMin = 120, CompactAddressRestore = 160;

    private void EnsureLayoutParts()
    {
        if (layoutPartsReady) return;
        layoutPartsReady = true;
        var shell = (Grid)ShellFrame.Child;
        shell.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        shell.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0) });
        foreach (UIElement child in shell.Children) Grid.SetColumnSpan(child, 2);

        // A home for the window buttons when the tab strip is not the top row (Dynamic and Vertical).
        var navigation = (Grid)NavigationToolbar.Child;
        navigation.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        navigationDragGap = new Border { Width = 44, Background = Brushes.Transparent, ToolTip = null };
        WindowChrome.SetIsHitTestVisibleInChrome(navigationDragGap, false);
        navigationDragGap.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2) ToggleMaximizeWindow(this, new RoutedEventArgs());
            else try { DragMove(); } catch (InvalidOperationException) { }
            e.Handled = true;
        };
        navigationCaptionHost = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, -5, -8, -6), Visibility = Visibility.Collapsed };
        navigationCaptionHost.Children.Add(navigationDragGap);
        Grid.SetColumn(navigationCaptionHost, navigation.ColumnDefinitions.Count - 1);
        navigation.Children.Add(navigationCaptionHost);

        // Loading progress: a thin line along the bottom of the address pill.
        var addressGrid = (Grid)AddressSurface.Child;
        addressProgressScale = new ScaleTransform(0, 1);
        addressProgressBar = new Border
        {
            Height = 2, CornerRadius = new CornerRadius(1), VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(14, 0, 14, 0), Opacity = 0, IsHitTestVisible = false,
            RenderTransform = addressProgressScale, RenderTransformOrigin = new Point(0, 0.5)
        };
        addressProgressBar.SetResourceReference(Border.BackgroundProperty, "ChromeText");
        Grid.SetColumnSpan(addressProgressBar, Math.Max(1, addressGrid.ColumnDefinitions.Count));
        addressGrid.Children.Add(addressProgressBar);

        AddressBar.GotKeyboardFocus += (_, _) =>
        {
            if (!addressShowsMinimal) return;
            addressShowsMinimal = false;
            updatingAddressText = true;
            try { AddressBar.Text = addressFullText; AddressBar.SelectAll(); }
            finally { updatingAddressText = false; }
        };
        AddressBar.LostKeyboardFocus += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (closed || AddressBar.IsKeyboardFocusWithin || !settings.Current.MinimalUrl || AddressBar.Text != addressFullText) return;
            UpdateAddressText(force: true);
        });
        BrowserHost.SizeChanged += (_, _) => QueueWebFrameRegions();
        SizeChanged += (_, _) => CheckCompactWidth();
        Activated += (_, _) => { UpdateFramelessTimer(); UpdateSidePeekWatch(); };
        Deactivated += (_, _) => { UpdateFramelessTimer(); UpdateSidePeekWatch(); };
    }

    private static bool IsSideTabsLayout(string layout) => layout is "vertical" or "right";

    private static (double Top, double Second) LayoutRowHeights(string layout) => layout switch
    {
        "right" => (40, 0),
        "dynamic" => (40, 36),
        "compact" => (42, 0),
        "vertical" => (40, 0),
        _ => (42, 42)
    };

    private bool addressWidthWatched, centeredAddress;
    private const double AddressBarMaxWidth = 900;
    /// <summary>The address bar stops at a comfortable width, next to the buttons on its left (like Brave), instead of running to the right-hand icons.</summary>
    private void FitAddressWidth()
    {
        if (centeredAddress || AddressSurface.Parent is not Grid row) { AddressSurface.HorizontalAlignment = HorizontalAlignment.Stretch; AddressSurface.Width = double.NaN; return; }
        var available = row.ColumnDefinitions[Grid.GetColumn(AddressSurface)].ActualWidth;
        AddressSurface.HorizontalAlignment = HorizontalAlignment.Left;
        AddressSurface.Width = available > 0 ? Math.Min(available, AddressBarMaxWidth) : double.NaN;
    }

    private void ApplyBrowserLayout(bool force = false)
    {
        if (!Dispatcher.CheckAccess()) { QueueUi(() => ApplyBrowserLayout(force)); return; }
        if (closed) return;
        EnsureLayoutParts();
        var preferences = settings.Current;
        var layout = preferences.BrowserLayout;
        if (layout != "compact") compactTooNarrow = false;
        else if (compactTooNarrow) layout = "classic";
        var previous = appliedBrowserLayout;
        appliedBrowserLayout = layout;
        UpdateAddressText();
        UpdateAddressProgress();
        AddressSurface.MaxWidth = preferences.CenteredAddressBar ? 720 : double.PositiveInfinity;
        centeredAddress = preferences.CenteredAddressBar;
        if (!addressWidthWatched && AddressSurface.Parent is Grid addressRow) { addressWidthWatched = true; addressRow.SizeChanged += (_, _) => FitAddressWidth(); }
        FitAddressWidth();
        UpdateFramelessTimer();
        UpdateSidePeekWatch();
        RefreshWorkspaceViews();
        ApplySideTabsEdge(layout == "right");
        if (IsSideTabsLayout(previous) != IsSideTabsLayout(layout)) ApplyVerticalLayoutTabs(IsSideTabsLayout(layout), IsSideTabsLayout(previous));
        var compact = layout == "compact";
        var shell = (Grid)ShellFrame.Child;
        shell.ColumnDefinitions[0].Width = compact ? new GridLength(45, GridUnitType.Star) : new GridLength(1, GridUnitType.Star);
        shell.ColumnDefinitions[0].MinWidth = compact ? 380 : 0;
        shell.ColumnDefinitions[0].MaxWidth = compact ? 760 : double.PositiveInfinity;
        shell.ColumnDefinitions[1].Width = compact ? new GridLength(55, GridUnitType.Star) : new GridLength(0);
        Grid.SetRow(TabStrip, layout == "dynamic" ? 1 : 0);
        Grid.SetRow(NavigationToolbar, layout is "dynamic" or "compact" or "vertical" or "right" ? 0 : 1);
        Grid.SetColumn(NavigationToolbar, 0); Grid.SetColumnSpan(NavigationToolbar, compact ? 1 : 2);
        Grid.SetColumn(TabStrip, compact ? 1 : 0); Grid.SetColumnSpan(TabStrip, compact ? 1 : 2);
        TabStrip.BorderThickness = compact ? new Thickness(0, 0, 0, 1) : new Thickness(0);

        // Window buttons stay at the top right: in the tab strip for Classic/Compact, in the toolbar otherwise.
        var buttonsInToolbar = layout is "dynamic" or "vertical" or "right";
        var tabGrid = (Grid)TabStrip.Child;
        if (buttonsInToolbar && CaptionButtons.Parent == tabGrid)
        {
            tabGrid.Children.Remove(CaptionButtons);
            navigationCaptionHost!.Children.Add(CaptionButtons);
        }
        else if (!buttonsInToolbar && CaptionButtons.Parent == navigationCaptionHost)
        {
            navigationCaptionHost.Children.Remove(CaptionButtons);
            Grid.SetColumn(CaptionButtons, 3);
            tabGrid.Children.Add(CaptionButtons);
        }
        tabGrid.ColumnDefinitions[3].Width = new GridLength(buttonsInToolbar ? 0 : 138);
        navigationCaptionHost!.Visibility = buttonsInToolbar ? Visibility.Visible : Visibility.Collapsed;
        navigationDragGap!.Visibility = IsSideTabsLayout(layout) ? Visibility.Visible : Visibility.Collapsed;

        // F11 keeps tabs and toolbar like a normal window (29 Nov); only frameless mode hides them.
        var chromeShown = pageFullscreenTab is null && (!preferences.FramelessMode || framelessRevealed);
        var (top, second) = LayoutRowHeights(layout);
        TabRow.Height = new GridLength(chromeShown ? top : 0);
        NavigationRow.Height = new GridLength(chromeShown ? second : 0);
        TabStrip.Visibility = chromeShown && !IsSideTabsLayout(layout) ? Visibility.Visible : Visibility.Collapsed;
        NavigationToolbar.Visibility = chromeShown ? Visibility.Visible : Visibility.Collapsed;
        // Dynamic: the empty part of the tab strip (second row) must still drag the window.
        try { if (!normalChrome.IsFrozen) normalChrome.CaptionHeight = layout == "dynamic" ? 72 : compact ? 36 : 30; }
        catch (InvalidOperationException) { }
        if (preferences.BrowserLayout == "compact") Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(CheckCompactWidth));
    }

    // One row: switch to Tabs on top when the address field gets narrower than CompactAddressMin, and back when
    // One row would give it at least CompactAddressRestore (the gap stops it flipping at one width).
    private void CheckCompactWidth()
    {
        if (closed || !layoutPartsReady || settings.Current.BrowserLayout != "compact" ||
            WindowState == WindowState.Minimized || !NavigationToolbar.IsVisible) return;
        var address = AddressBar.ActualWidth;
        if (!compactTooNarrow)
        {
            if (appliedBrowserLayout != "compact" || address >= CompactAddressMin) return;
            compactTooNarrow = true;
        }
        else
        {
            var fixedParts = NavigationToolbar.ActualWidth - address;
            var oneRowToolbar = Math.Clamp(((Grid)ShellFrame.Child).ActualWidth * 0.45, 380, 760);
            if (oneRowToolbar - fixedParts < CompactAddressRestore) return;
            compactTooNarrow = false;
        }
        ApplyBrowserLayout();
    }

    // Tabs right: the side tab panel moves to the right edge of the page area (its divider flips to its left side).
    private void ApplySideTabsEdge(bool right)
    {
        var columns = BrowserWorkspace.ColumnDefinitions;
        columns[0].Width = right ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
        columns[1].Width = right ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
        Grid.SetColumn(VerticalSidebar, right ? 1 : 0);
        Grid.SetColumn(BrowserToolsGrid, right ? 0 : 1);
        VerticalSidebar.BorderThickness = right ? new Thickness(1, 0, 0, 0) : new Thickness(0, 0, 1, 0);
    }

    private void ApplyVerticalLayoutTabs(bool vertical, bool leavingVertical)
    {
        if (!vertical && !leavingVertical) return;
        foreach (var tab in tabs.ToArray())
            if (tab.IsVertical != vertical && CanUseWorkspaceTab(tab)) { tab.IsVertical = vertical; tab.Group = null; }
        SetVerticalSidebarOpen(vertical);
        RefreshTabGroupStrip();
        RefreshVerticalTabs();
        SaveSessionSnapshot();
    }

    private static string MinimalAddress(string text)
    {
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) || uri.Host.Length == 0) return text;
        return uri.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? uri.Host[4..] : uri.Host;
    }

    private void UpdateAddressProgress()
    {
        if (!layoutPartsReady || addressProgressBar is null || addressProgressScale is null) return;
        var loading = settings.Current.AddressLoadingProgress && activeTab is { IsLoading: true, IsDormant: false };
        if (loading == addressProgressRunning) return;
        addressProgressRunning = loading;
        if (!MotionEnabled)
        {
            addressProgressScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            addressProgressBar.BeginAnimation(OpacityProperty, null);
            addressProgressScale.ScaleX = loading ? 0.6 : 0;
            addressProgressBar.Opacity = loading ? 0.7 : 0;
            return;
        }
        if (loading)
        {
            addressProgressBar.BeginAnimation(OpacityProperty, null);
            addressProgressBar.Opacity = 0.75;
            // Chromium gives no real percentage here, so it eases towards 90% and jumps to the end when loading stops.
            addressProgressScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.06, 0.9, TimeSpan.FromSeconds(7))
            { EasingFunction = new ExponentialEase { EasingMode = EasingMode.EaseOut, Exponent = 4 } });
        }
        else
        {
            var from = addressProgressScale.ScaleX;
            addressProgressScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(from, 1, TimeSpan.FromMilliseconds(180)));
            addressProgressBar.BeginAnimation(OpacityProperty, new DoubleAnimation(addressProgressBar.Opacity, 0, TimeSpan.FromMilliseconds(260)) { BeginTime = TimeSpan.FromMilliseconds(170) });
        }
    }

    // ----- Frameless mode -----
    private void UpdateFramelessTimer()
    {
        var on = settings.Current.FramelessMode && !closed;
        if (!on)
        {
            framelessTimer?.Stop();
            if (framelessRevealed) { framelessRevealed = false; }
            return;
        }
        if (framelessTimer is null)
        {
            framelessTimer = new DispatcherTimer(DispatcherPriority.Input, Dispatcher) { Interval = TimeSpan.FromMilliseconds(90) };
            framelessTimer.Tick += (_, _) => FramelessTick();
        }
        if (IsActive) framelessTimer.Start(); else framelessTimer.Stop();
    }

    private void FramelessTick()
    {
        if (closed || !settings.Current.FramelessMode || !IsLoaded || PresentationSource.FromVisual(this) is null) return;
        if (!LayoutGetCursorPos(out var cursor)) return;
        var point = PointFromScreen(new Point(cursor.X, cursor.Y));
        var inside = point.X >= 0 && point.X <= ActualWidth && point.Y >= -2 && point.Y <= ActualHeight;
        var (top, second) = LayoutRowHeights(appliedBrowserLayout);
        var chromeHeight = top + second + (BookmarksRow.Height.Value);
        if (!framelessRevealed)
        {
            if (inside && point.Y <= 4 && pageFullscreenTab is null) SetFramelessRevealed(true);
            return;
        }
        var busy = AddressBar.IsKeyboardFocusWithin || HasOpenToolbarFlyout || ContextMenuIsOpen();
        if (busy || (inside && point.Y <= chromeHeight + 18)) { framelessLeftAt = DateTime.MaxValue; return; }
        if (framelessLeftAt == DateTime.MaxValue) framelessLeftAt = DateTime.UtcNow;
        else if (DateTime.UtcNow - framelessLeftAt > TimeSpan.FromMilliseconds(450)) SetFramelessRevealed(false);
    }

    private bool ContextMenuIsOpen() => TabStrip.ContextMenu?.IsOpen == true || NavigationToolbar.ContextMenu?.IsOpen == true;

    private void SetFramelessRevealed(bool revealed)
    {
        if (framelessRevealed == revealed) return;
        framelessRevealed = revealed;
        framelessLeftAt = DateTime.MaxValue;
        ApplyBrowserLayout();
    }

    // ----- Rounded frame around web contents -----
    private void ApplyWebFrame(bool split)
    {
        var rounded = settings.Current.RoundedWebFrame && !isFullscreen;
        foreach (var tab in tabs)
        {
            var visible = split ? IsSplitTab(tab) : tab == activeTab;
            if (!split) tab.Container.Margin = rounded && visible ? new Thickness(6, 4, 6, 6) : new Thickness(0);
        }
        QueueWebFrameRegions();
    }

    private void QueueWebFrameRegions() => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, ApplyWebFrameRegions);

    private void ApplyWebFrameRegions()
    {
        if (closed) return;
        var rounded = settings.Current.RoundedWebFrame && !isFullscreen;
        foreach (var tab in tabs)
        {
            if (tab.BrowserClosing || tab.Browser is not ChromiumWebBrowser browser || browser.IsDisposed) continue;
            var handle = browser.Handle;
            if (handle == IntPtr.Zero) continue;
            if (framedBrowsers.Add(browser)) browser.SizeChanged += (_, _) => QueueWebFrameRegions();
            if (!rounded) { LayoutSetWindowRgn(handle, IntPtr.Zero, true); continue; }
            if (!LayoutGetClientRect(handle, out var rect) || rect.Right <= 0 || rect.Bottom <= 0) continue;
            var scale = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice.M11 ?? 1d;
            var radius = (int)Math.Round(20 * scale);
            var region = LayoutCreateRoundRectRgn(0, 0, rect.Right + 1, rect.Bottom + 1, radius, radius);
            if (region != IntPtr.Zero && LayoutSetWindowRgn(handle, region, true) == 0) LayoutDeleteObject(region);
        }
        framedBrowsers.RemoveWhere(browser => browser.IsDisposed);
    }

    [StructLayout(LayoutKind.Sequential)] private struct LayoutPoint { public int X; public int Y; }
    [StructLayout(LayoutKind.Sequential)] private struct LayoutRect { public int Left; public int Top; public int Right; public int Bottom; }
    [DllImport("user32.dll", EntryPoint = "GetCursorPos")] private static extern bool LayoutGetCursorPos(out LayoutPoint point);
    [DllImport("user32.dll", EntryPoint = "GetClientRect")] private static extern bool LayoutGetClientRect(IntPtr hwnd, out LayoutRect rect);
    [DllImport("user32.dll", EntryPoint = "SetWindowRgn")] private static extern int LayoutSetWindowRgn(IntPtr hwnd, IntPtr region, bool redraw);
    [DllImport("gdi32.dll", EntryPoint = "CreateRoundRectRgn")] private static extern IntPtr LayoutCreateRoundRectRgn(int left, int top, int right, int bottom, int widthEllipse, int heightEllipse);
    [DllImport("gdi32.dll", EntryPoint = "DeleteObject")] private static extern bool LayoutDeleteObject(IntPtr handle);
}
