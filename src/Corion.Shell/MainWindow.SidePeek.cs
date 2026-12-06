using System.Collections.Specialized;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Path = System.Windows.Shapes.Path;

namespace Corion.Shell;

// Side peek (1 Dec 2026): the pointer at the window's edge slides the tabs over the page, also over a full screen
// video, and they slide away again when it leaves. The page never moves. Settings → Corion Mods → Window shape.
public partial class MainWindow
{
    private const double SidePeekWidth = 276;
    private DispatcherTimer? sidePeekTimer;
    private Window? sidePeek;
    private StackPanel? sidePeekPins, sidePeekList;
    private TextBlock? sidePeekSite;
    private TranslateTransform? sidePeekSlide;
    private bool sidePeekOpen;
    private int sidePeekRevision, sidePeekEdgeTicks;
    private DateTime sidePeekLeftAt = DateTime.MaxValue;

    private bool SidePeekWanted => !closed && settings.Current.SidePeek switch
    {
        "always" => true,
        "fullscreen" => isFullscreen || settings.Current.FramelessMode,
        _ => false
    };

    // Runs only while it can be used: this window in front, and full screen (or "always").
    private void UpdateSidePeekWatch()
    {
        if (SidePeekWanted && IsActive && WindowState != WindowState.Minimized)
        {
            EnsureSidePeekTimer().Start();
            return;
        }
        sidePeekTimer?.Stop();
        CloseSidePeek();
    }

    private DispatcherTimer EnsureSidePeekTimer()
    {
        if (sidePeekTimer is not null) return sidePeekTimer;
        sidePeekTimer = new DispatcherTimer(DispatcherPriority.Input, Dispatcher) { Interval = TimeSpan.FromMilliseconds(70) };
        sidePeekTimer.Tick += (_, _) => SidePeekTick();
        return sidePeekTimer;
    }

    private bool SidePeekOnRight => settings.Current.BrowserLayout == "right";

    private void SidePeekTick()
    {
        if (closed || !IsLoaded || !LayoutGetCursorPos(out var cursor) ||
            !PeekGetWindowRect(new WindowInteropHelper(this).Handle, out var window)) return;
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var inRow = cursor.Y >= window.Top && cursor.Y < window.Bottom;
        var fromEdge = SidePeekOnRight ? window.Right - 1 - cursor.X : cursor.X - window.Left;
        if (!sidePeekOpen)
        {
            if (!SidePeekWanted) { sidePeekTimer?.Stop(); return; }
            // Two ticks at the edge (about 0.1 s), so passing over to another screen does not open it.
            if (inRow && fromEdge is >= -8 and <= 3 && Mouse.LeftButton == MouseButtonState.Released && !HasOpenToolbarFlyout) sidePeekEdgeTicks++;
            else sidePeekEdgeTicks = 0;
            if (sidePeekEdgeTicks >= 2) OpenSidePeek();
            return;
        }
        if (inRow && fromEdge >= -8 && fromEdge <= (SidePeekWidth + 28) * scale) { sidePeekLeftAt = DateTime.MaxValue; return; }
        if (sidePeekLeftAt == DateTime.MaxValue) sidePeekLeftAt = DateTime.UtcNow;
        else if (DateTime.UtcNow - sidePeekLeftAt > TimeSpan.FromMilliseconds(260)) CloseSidePeek();
    }

    /// <param name="show">Settings' "Show me": stays a moment although the pointer is elsewhere.</param>
    internal void OpenSidePeek(bool show = false)
    {
        if (sidePeekOpen || closed || tabs.Count == 0) return;
        EnsureSidePeek();
        sidePeekOpen = true; sidePeekEdgeTicks = 0;
        sidePeekLeftAt = show ? DateTime.UtcNow.AddSeconds(2) : DateTime.MaxValue;
        EnsureSidePeekTimer().Start();
        ++sidePeekRevision;
        FillSidePeek();
        tabs.CollectionChanged += SidePeekTabsChanged;
        PeekGetWindowRect(new WindowInteropHelper(this).Handle, out var window);
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var width = (int)Math.Round((SidePeekWidth + 20) * scale);
        var right = SidePeekOnRight;
        // Under the bars when they are shown; the whole height over full screen video and with hidden bars.
        var top = pageFullscreenTab is null && !settings.Current.FramelessMode ? (int)BrowserWorkspace.PointToScreen(new Point()).Y : window.Top;
        // Maximized windows reach a few pixels past the screen.
        var inset = WindowState == WindowState.Maximized && !isFullscreen ? 8 : 0;
        var away = (right ? 1 : -1) * (SidePeekWidth + 20);
        sidePeekSlide!.BeginAnimation(TranslateTransform.XProperty, null);
        sidePeekSlide.X = MotionEnabled ? away : 0;
        sidePeek!.Width = SidePeekWidth + 20; sidePeek.Height = Math.Max(160, (window.Bottom - inset - top) / scale);
        sidePeek.Show();
        PeekSetWindowPos(new WindowInteropHelper(sidePeek).Handle, 0, right ? window.Right - inset - width : window.Left + inset, top, width, window.Bottom - inset - top, 0x0010 | 0x0004);
        if (MotionEnabled)
            sidePeekSlide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(away, 0, TimeSpan.FromMilliseconds(240))
            { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }

    private void CloseSidePeek()
    {
        if (!sidePeekOpen) return;
        sidePeekOpen = false;
        tabs.CollectionChanged -= SidePeekTabsChanged;
        var revision = ++sidePeekRevision;
        void Hide()
        {
            if (revision != sidePeekRevision || closed) return;
            sidePeek?.Hide(); sidePeekList?.Children.Clear(); sidePeekPins?.Children.Clear();
        }
        if (!MotionEnabled || closed) { Hide(); return; }
        var motion = new DoubleAnimation((SidePeekOnRight ? 1 : -1) * (SidePeekWidth + 20), TimeSpan.FromMilliseconds(170))
        { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } };
        motion.Completed += (_, _) => Hide();
        sidePeekSlide!.BeginAnimation(TranslateTransform.XProperty, motion);
    }

    private void SidePeekTabsChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () => { if (sidePeekOpen) FillSidePeek(); });

    private void EnsureSidePeek()
    {
        if (sidePeek is not null) return;
        sidePeekSlide = new TranslateTransform();
        var content = new DockPanel { Margin = new Thickness(8) };

        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        top.Children.Add(PeekButton("BackGlyph", "Back", () => _ = NavigateBackAsync()));
        top.Children.Add(PeekButton("ReloadGlyph", "Reload", () => ReloadCurrent(this, new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent))));
        sidePeekSite = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontSize = 13, Margin = new Thickness(10, 0, 8, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        sidePeekSite.SetResourceReference(TextBlock.ForegroundProperty, "ChromeSecondaryText");
        top.Children.Add(sidePeekSite);
        DockPanel.SetDock(top, Dock.Top); content.Children.Add(top);

        sidePeekPins = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        DockPanel.SetDock(sidePeekPins, Dock.Top); content.Children.Add(sidePeekPins);

        var add = PeekRow("New tab", null, () => { CloseSidePeek(); NewTab(); });
        DockPanel.SetDock(add, Dock.Top); content.Children.Add(add);
        sidePeekList = new StackPanel();
        content.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = sidePeekList, Focusable = false });

        var panel = new Border { CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(1), Margin = new Thickness(10), Child = content, RenderTransform = sidePeekSlide, SnapsToDevicePixels = true };
        panel.SetResourceReference(Border.BackgroundProperty, "ChromePanel");
        panel.SetResourceReference(Border.BorderBrushProperty, "ChromeDivider");
        sidePeek = new Window
        {
            Owner = this, WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false, ShowActivated = false, Title = "Corion tabs", Content = panel, FontFamily = FontFamily, WindowStartupLocation = WindowStartupLocation.Manual
        };
        sidePeek.Resources.MergedDictionaries.Add(Resources);
        sidePeek.SourceInitialized += (_, _) =>
        {
            // Clicking a tab must not take the keyboard from the page.
            var handle = new WindowInteropHelper(sidePeek).Handle;
            PeekSetWindowLong(handle, -20, PeekGetWindowLong(handle, -20) | 0x08000000 | 0x80);
        };
        sidePeek.Closed += (_, _) => { sidePeek = null; sidePeekOpen = false; };
        Closed += (_, _) => sidePeekTimer?.Stop();
    }

    private void FillSidePeek()
    {
        sidePeekSite!.Text = activeTab is null ? "" : MinimalAddress(addressFullText.Length > 0 ? addressFullText : AddressBar.Text);
        sidePeekPins!.Children.Clear(); sidePeekList!.Children.Clear();
        foreach (var tab in tabs.Where(tab => !tab.IsBurning))
        {
            if (!tab.IsPinned || sidePeekPins.Children.Count >= 5)
            {
                sidePeekList.Children.Add(PeekRow(tab.DisplayTitle, tab, () => PickFromSidePeek(tab)));
                continue;
            }
            var tile = new Button { Width = 44, Height = 40, Margin = new Thickness(0, 0, 6, 0), Style = (Style)FindResource("ToolbarButton"), ToolTip = tab.DisplayTitle, Focusable = false };
            var icon = new Image { Width = 18, Height = 18 };
            icon.SetBinding(Image.SourceProperty, new Binding(nameof(BrowserTab.Favicon)) { Source = tab });
            tile.Content = icon;
            AutomationProperties.SetName(tile, tab.DisplayTitle);
            tile.Click += (_, _) => PickFromSidePeek(tab);
            sidePeekPins.Children.Add(tile);
        }
        sidePeekPins.Visibility = sidePeekPins.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void PickFromSidePeek(BrowserTab tab)
    {
        CloseSidePeek();
        if (tabs.Contains(tab)) SelectTab(tab);
    }

    private Button PeekButton(string glyph, string name, Action action)
    {
        var button = new Button
        {
            Style = (Style)FindResource("ToolbarButton"), Width = 34, Height = 34, ToolTip = UiText.T(name), Focusable = false,
            Content = new Path { Data = (Geometry)FindResource(glyph), Style = (Style)FindResource("Glyph") }
        };
        AutomationProperties.SetName(button, UiText.T(name));
        button.Click += (_, _) => action();
        DockPanel.SetDock(button, Dock.Left);
        return button;
    }

    private Border PeekRow(string title, BrowserTab? tab, Action action)
    {
        var grid = new Grid { Height = 38 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        FrameworkElement icon;
        if (tab is not null)
        {
            icon = new Image { Width = 16, Height = 16 };
            icon.SetBinding(Image.SourceProperty, new Binding(nameof(BrowserTab.Favicon)) { Source = tab });
        }
        else icon = new Path { Data = (Geometry)FindResource("PlusGlyph"), Style = (Style)FindResource("Glyph"), Width = 14, Height = 14 };
        if (tab is null) icon.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "ChromeText");
        icon.HorizontalAlignment = HorizontalAlignment.Center; icon.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(icon);
        var text = new TextBlock { FontSize = 13, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 8, 0) };
        if (tab is not null) text.SetBinding(TextBlock.TextProperty, new Binding(nameof(BrowserTab.DisplayTitle)) { Source = tab, Mode = BindingMode.OneWay });
        else text.Text = UiText.T(title);
        text.SetResourceReference(TextBlock.ForegroundProperty, "ChromeText");
        Grid.SetColumn(text, 1); grid.Children.Add(text);
        var row = new Border { CornerRadius = new CornerRadius(10), Margin = new Thickness(0, 1, 0, 1), Child = grid, Cursor = Cursors.Hand };
        AutomationProperties.SetName(row, title);
        var selected = tab is not null && tab == activeTab;
        row.SetResourceReference(Border.BackgroundProperty, selected ? "ChromeSelectedTab" : "ChromePanel");
        row.MouseEnter += (_, _) => { if (!selected) row.SetResourceReference(Border.BackgroundProperty, "ChromeHover"); };
        row.MouseLeave += (_, _) => { if (!selected) row.SetResourceReference(Border.BackgroundProperty, "ChromePanel"); };
        row.MouseLeftButtonUp += (_, e) => { e.Handled = true; action(); };
        if (tab is null) return row;
        row.MouseDown += (_, e) => { if (e.ChangedButton == MouseButton.Middle) { e.Handled = true; CloseTab(tab); } };
        var close = new Button
        {
            Style = (Style)FindResource("AddressEndButton"), Width = 24, Height = 24, Margin = new Thickness(0, 0, 6, 0), Focusable = false, ToolTip = UiText.T("Close tab"),
            Content = new Path { Data = (Geometry)FindResource("CloseGlyph"), Style = (Style)FindResource("Glyph"), Width = 10, Height = 10 }
        };
        AutomationProperties.SetName(close, UiText.T("Close tab"));
        close.Click += (_, e) => { e.Handled = true; CloseTab(tab); };
        Grid.SetColumn(close, 2); grid.Children.Add(close);
        return row;
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowRect")] private static extern bool PeekGetWindowRect(IntPtr window, out LayoutRect rect);
    [DllImport("user32.dll", EntryPoint = "SetWindowPos")] private static extern bool PeekSetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int PeekGetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] private static extern int PeekSetWindowLong(IntPtr window, int index, int value);
}
