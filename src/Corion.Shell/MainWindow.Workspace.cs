using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Corion.Shell;

public partial class MainWindow
{
    private readonly ObservableCollection<BrowserTab> verticalTabs = [];
    private BrowserTab? splitLeft, splitRight;
    private (GridLength Left, GridLength Right)? hiddenSplitWidths;
    private bool verticalSidebarOpen;
    private long sidebarMotionRevision;
    private Point verticalDragStart;
    private BrowserTab? verticalDragTab;
    private const string VerticalDragFormat = "Corion.Workspace.Tab";

    private void InitializeWorkspace()
    {
        VerticalTabHeaders.ItemsSource = verticalTabs;
        RefreshShortcutFolders();
        BrowserHost.ColumnDefinitions.Add(new ColumnDefinition());
        BrowserHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0) });
        BrowserHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0) });
        SplitDivider.PreviewMouseLeftButtonDown += StartSplitDrag;
        SplitDivider.PreviewMouseMove += MoveSplitDrag;
        SplitDivider.PreviewMouseLeftButtonUp += EndSplitDrag;
        SplitDivider.LostMouseCapture += (_, _) => FinishSplitDrag();
    }

    // Split divider drag: resizing the live pages while the mouse moved showed brown and white strips, because Chromium
    // redraws slower than the pane grows. A plain panel with each page's icon and title follows the divider instead, and
    // the pages resize once, on release, under a fading picture of the window. Keys still use GridSplitter.
    private bool splitDragging;
    private double splitDragGrab;
    private double? splitDragPending;
    private Window? splitDragPreview;
    private ColumnDefinition[]? splitDragColumns;

    private void StartSplitDrag(object sender, MouseButtonEventArgs e)
    {
        if (!SplitDivider.IsEnabled || BrowserHost.ColumnDefinitions.Count != 3) return;
        splitDragging = true;
        splitDragPending = null;
        splitDragGrab = e.GetPosition(SplitDivider).X;
        SplitDivider.CaptureMouse();
        e.Handled = true;
    }

    private void MoveSplitDrag(object sender, MouseEventArgs e)
    {
        if (!splitDragging) return;
        e.Handled = true;
        var columns = BrowserHost.ColumnDefinitions;
        var total = columns[0].ActualWidth + columns[2].ActualWidth;
        if (total < 240) return;
        var left = Math.Clamp(e.GetPosition(BrowserHost).X - splitDragGrab, 120, total - 120);
        if (splitDragPreview is null && Math.Abs(left - columns[0].ActualWidth) < 1) return;
        splitDragPending = left;
        splitDragPreview ??= ShowSplitDragPreview();
        if (splitDragColumns is null) return;
        splitDragColumns[0].Width = new GridLength(left);
        splitDragColumns[2].Width = new GridLength(total - left);
    }

    // A window of its own, because nothing in this one can be drawn over the native pages.
    private Window? ShowSplitDragPreview()
    {
        if (splitLeft is null || splitRight is null || PresentationSource.FromVisual(this)?.CompositionTarget is not { } target) return null;
        var view = new Grid { Background = (Brush)FindResource("ChromeBackground") };
        ColumnDefinition[] columns =
        [
            new() { Width = new GridLength(splitLeft.Container.ActualWidth + splitLeft.Container.Margin.Left) },
            new() { Width = new GridLength(BrowserHost.ColumnDefinitions[1].ActualWidth) },
            new() { Width = new GridLength(splitRight.Container.ActualWidth + splitRight.Container.Margin.Right) }
        ];
        foreach (var column in columns) view.ColumnDefinitions.Add(column);
        foreach (var (tab, index) in new[] { (splitLeft, 0), (splitRight, 2) })
        {
            // No page picture here: an old picture has to zoom or leave a gap when its pane gets wider.
            var name = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12) };
            name.Children.Add(new Image { Source = tab.Favicon, Width = 32, Height = 32 });
            name.Children.Add(new TextBlock
            {
                Text = tab.DisplayTitle, FontSize = 13, Margin = new Thickness(0, 12, 0, 0), TextAlignment = TextAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis, Foreground = (Brush)FindResource("ChromeSecondaryText")
            });
            var pane = new Border
            {
                Margin = tab.Container.Margin, BorderThickness = new Thickness(1), Child = name,
                CornerRadius = new CornerRadius(settings.Current.RoundedWebFrame ? 10 : 0),
                Background = (Brush)FindResource("ChromeRaised"), BorderBrush = (Brush)FindResource("ChromeDivider")
            };
            Grid.SetColumn(pane, index);
            view.Children.Add(pane);
        }
        var grip = new Border
        {
            Width = 4, Height = 64, CornerRadius = new CornerRadius(2), Background = (Brush)FindResource("ChromeText"),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(grip, 1);
        view.Children.Add(grip);
        var origin = target.TransformFromDevice.Transform(BrowserHost.PointToScreen(new Point()));
        var preview = new Window
        {
            Owner = this, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, AllowsTransparency = true,
            ShowInTaskbar = false, ShowActivated = false, Focusable = false, IsHitTestVisible = false,
            Left = origin.X, Top = origin.Y, Width = BrowserHost.ActualWidth, Height = BrowserHost.ActualHeight,
            Background = view.Background, Content = view
        };
        splitDragColumns = columns;
        preview.Show();
        return preview;
    }

    private void ApplySplitDrag(Window? preview)
    {
        var pending = splitDragPending;
        splitDragPending = null;
        var columns = BrowserHost.ColumnDefinitions;
        var total = columns.Count == 3 ? columns[0].ActualWidth + columns[2].ActualWidth : 0;
        if (pending is not { } left || total < 240 || Math.Abs(Math.Clamp(left, 120, total - 120) - columns[0].ActualWidth) < 1)
        {
            preview?.Close();
            return;
        }
        left = Math.Clamp(left, 120, total - 120);
        // Taken while the preview is still up, so the fade starts from what was on screen.
        var cover = ChromeSweep.Cover(this, MotionEnabled);
        if (cover is not null) preview?.Close();
        // Star widths keep the ratio when the window is resized later (workspace save reads ActualWidth).
        columns[0].Width = new GridLength(left, GridUnitType.Star);
        columns[2].Width = new GridLength(total - left, GridUnitType.Star);
        cover?.Fade();
        // Motion off: the preview stays until the pages have had a moment to redraw at their new size.
        if (cover is null && preview is not null) _ = CloseSplitDragPreviewLaterAsync(preview);
    }

    private static async Task CloseSplitDragPreviewLaterAsync(Window preview)
    {
        await Task.Delay(120);
        preview.Close();
    }

    private void EndSplitDrag(object sender, MouseButtonEventArgs e)
    {
        if (!splitDragging) return;
        e.Handled = true;
        SplitDivider.ReleaseMouseCapture();
    }

    private void FinishSplitDrag()
    {
        if (!splitDragging) return;
        splitDragging = false;
        var preview = splitDragPreview;
        splitDragPreview = null;
        splitDragColumns = null;
        ApplySplitDrag(preview);
    }

    private bool CanUseWorkspaceTab(BrowserTab tab) => !closed && !clearingBrowsingData &&
        tabs.Contains(tab) && !tab.IsBurning && !tab.IsTransferring && tab.BurnError is null &&
        (!tab.BrowserClosing || tab.IsDormant);

    private bool IsSplitTab(BrowserTab tab) => tab == splitLeft || tab == splitRight;

    // Set layout properties on the retained host borders, never reparent a CEF HWND.
    private void RefreshWorkspaceViews()
    {
        if (closed || BrowserHost.ColumnDefinitions.Count != 3) return;
        if (splitLeft is not null && !CanUseWorkspaceTab(splitLeft) ||
            splitRight is not null && !CanUseWorkspaceTab(splitRight))
            splitLeft = splitRight = null;
        var split = splitLeft is not null && splitRight is not null &&
            activeTab is not null && IsSplitTab(activeTab) && !isFullscreen;
        BrowserHost.ColumnDefinitions[1].Width = new GridLength(split ? 4 : 0);
        BrowserHost.ColumnDefinitions[0].MinWidth = split ? 120 : 0;
        BrowserHost.ColumnDefinitions[2].MinWidth = split ? 120 : 0;
        // Fullscreen or another tab only hides the split: keep the widths the divider was left at.
        if (splitLeft is null) hiddenSplitWidths = null;
        else if (!split && BrowserHost.ColumnDefinitions[2].Width.Value > 0)
            hiddenSplitWidths = (BrowserHost.ColumnDefinitions[0].Width, BrowserHost.ColumnDefinitions[2].Width);
        if (!split)
        {
            BrowserHost.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
            BrowserHost.ColumnDefinitions[2].Width = new GridLength(0);
        }
        else if (BrowserHost.ColumnDefinitions[2].Width.Value == 0)
        {
            var (left, right) = hiddenSplitWidths ?? (new GridLength(1, GridUnitType.Star), new GridLength(1, GridUnitType.Star));
            BrowserHost.ColumnDefinitions[0].Width = left;
            BrowserHost.ColumnDefinitions[2].Width = right;
        }
        SplitDivider.Visibility = split ? Visibility.Visible : Visibility.Collapsed;
        SplitDivider.IsEnabled = split;
        foreach (var tab in tabs)
        {
            var visible = split ? IsSplitTab(tab) : tab == activeTab;
            Grid.SetColumn(tab.Container, split && tab == splitRight ? 2 : 0);
            // Split view: a little dark space beside and under both pages, flush with the toolbar. Same quiet edge on both, no lit one.
            tab.Container.Margin = split && visible ? (tab == splitRight ? new Thickness(0, 0, 6, 6) : new Thickness(6, 0, 0, 6)) : new Thickness(0);
            // No edge on the sides that face each other, so only the thin divider sits between the pages.
            if (split && visible) { tab.Container.BorderThickness = tab == splitRight ? new Thickness(0, 1, 1, 1) : new Thickness(1, 1, 0, 1); tab.Container.SetResourceReference(Border.BorderBrushProperty, "ChromeDivider"); }
            else tab.Container.BorderThickness = new Thickness(0);
            SetTabPresented(tab, visible || !split && tab == hideAfterNextFrame);
        }
        SplitViewButton.ToolTip = splitLeft is null ? "Split view: show two tabs side by side" : "Close split view";
        // Off: no fill (it showed as a dark square on the toolbar). On: the pressed fill, lighter than the toolbar.
        if (split) SplitViewButton.SetResourceReference(Control.BackgroundProperty, "ChromePressed"); else SplitViewButton.ClearValue(Control.BackgroundProperty);
        if (split || settings.Current.RoundedWebFrame) BrowserHost.SetResourceReference(Panel.BackgroundProperty, "ChromeBackground");
        // Behind every tab: the start-page wallpaper, drawn once (hidden tabs draw nothing, see SetTabPresented).
        else BrowserHost.Background = IsPrivateWindow ? PrivateWarmBackground : WarmBackground;
        ApplyWebFrame(split);
    }

    private void StartSplitView(BrowserTab tab)
    {
        if (!CanUseWorkspaceTab(tab)) return;
        if (isFullscreen) ChangeFullscreen(false);
        var other = activeTab != tab && activeTab is { } active && CanUseWorkspaceTab(active) ? active :
            tabs.FirstOrDefault(entry => entry != tab && CanUseWorkspaceTab(entry));
        other ??= AddTab(select: false, isPrivate: tab.IsPrivate);
        if (other is null) return;
        if (tab.IsDormant) WakeTab(tab);
        if (other.IsDormant) WakeTab(other);
        splitLeft = tab;
        splitRight = other;
        SelectTab(tab);
        RefreshWorkspaceViews();
        if (other.Browser is TabWebBrowser { Presentation.IsWaiting: true })
            _ = TryRevealBrowserAsync(other, other.Browser);
    }

    private void ToggleSplitView(object sender, RoutedEventArgs e)
    {
        // 5.0 The new age: the page re-lays out once, under a fading picture of the window.
        var cover = ChromeSweep.Cover(this, MotionEnabled);
        if (splitLeft is not null) EndSplitView();
        else if (activeTab is { } tab) StartSplitView(tab);
        cover?.Fade();
        e.Handled = true;
    }

    private void EndSplitView()
    {
        splitLeft = splitRight = null;
        RefreshWorkspaceViews();
        RefreshStartPageVisibility();
    }

    private void RemoveTabFromWorkspace(BrowserTab tab)
    {
        if (IsSplitTab(tab)) EndSplitView();
    }

    private void RefreshVerticalTabs()
    {
        var desired = tabs.Where(tab => tab.IsVertical && tab.IsPinned)
            .Concat(tabs.Where(tab => tab.IsVertical && !tab.IsPinned)).ToArray();
        for (var index = 0; index < desired.Length; index++)
        {
            if (index < verticalTabs.Count && verticalTabs[index] == desired[index]) continue;
            var previous = verticalTabs.IndexOf(desired[index]);
            if (previous >= 0) verticalTabs.Move(previous, index);
            else verticalTabs.Insert(index, desired[index]);
        }
        while (verticalTabs.Count > desired.Length) verticalTabs.RemoveAt(verticalTabs.Count - 1);
        VerticalEmpty.Visibility = desired.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        VerticalCount.Text = desired.Length.ToString(System.Globalization.CultureInfo.CurrentCulture);
        VerticalCountBadge.Visibility = desired.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        RefreshWorkspaceViews();
    }

    private void ToggleVerticalSidebar(object sender, RoutedEventArgs e)
    {
        // The page is resized once, under a fading picture of the window.
        var cover = ChromeSweep.Cover(this, MotionEnabled);
        SetVerticalSidebarOpen(!verticalSidebarOpen);
        cover?.Fade();
        e.Handled = true;
    }

    private void SetVerticalSidebarOpen(bool open)
    {
        if (closed) return;
        verticalSidebarOpen = open;
        ApplyVerticalSidebarVisibility();
        // A hidden sidebar shows no tabs, so its tabs go back to the top row; otherwise they are open but nowhere to see
        // (an empty tab row, or Ctrl+Tab landing on a tab that isn't shown). Leaving the vertical layout does the same.
        // Tabs left/right have no top row to show them in, so there they stay in the sidebar.
        if (open || IsSideTabsLayout(appliedBrowserLayout) || !tabs.Any(tab => tab.IsVertical)) return;
        foreach (var tab in tabs.ToArray())
            if (tab.IsVertical && CanUseWorkspaceTab(tab)) { tab.IsVertical = false; tab.Group = null; }
        RefreshTabGroupStrip();
        RefreshVerticalTabs();
        SaveSessionSnapshot();
    }

    private void ApplyVerticalSidebarVisibility()
    {
        ++sidebarMotionRevision;
        var visible = verticalSidebarOpen && !isFullscreen;
        var compact = AppearanceOptions.From(AppearancePreferences).VerticalRailMode != "expanded" && !railExpanded;
        var target = visible ? compact ? 48d : 228d : 0d;
        // Open and close at once (1 Dec 2026). The 180 ms width slide resized the page every frame; Chromium could
        // not redraw that fast, so the page's left edge tore and jumped while the panel moved.
        VerticalSidebar.BeginAnimation(WidthProperty, null);
        VerticalSidebar.Width = target;
        VerticalSidebar.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        VerticalSidebarButton.ToolTip = UiText.T(verticalSidebarOpen ? "Hide vertical tabs" : "Show vertical tabs"); // QA COR-029
        System.Windows.Automation.AutomationProperties.SetName(VerticalSidebarButton, UiText.T(verticalSidebarOpen ? "Hide vertical tabs" : "Show vertical tabs"));
    }

    private void MoveCurrentTabToVertical(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (closed || clearingBrowsingData || activeTab is not { } tab || tab.IsVertical) return;
        MoveToVertical(tab);
    }

    private void MoveToVertical(BrowserTab tab, bool vertical = true)
    {
        if (!CanUseWorkspaceTab(tab)) return;
        tab.IsVertical = vertical;
        tab.Group = null;
        if (vertical) SetVerticalSidebarOpen(true);
        RefreshTabGroupStrip();
        SaveSessionSnapshot();
    }

    internal void ResetVerticalSidebar()
    {
        if (closed || clearingBrowsingData || tabs.Any(tab => tab.IsBurning || tab.IsTransferring)) return;
        foreach (var tab in tabs) tab.IsVertical = false;
        SetVerticalSidebarOpen(false);
        RefreshTabGroupStrip();
        SaveSessionSnapshot();
    }

    private void AddVerticalWebsite(object sender, RoutedEventArgs e)
    {
        if (closed || clearingBrowsingData || sender is not FrameworkElement anchor || !BeginToolbarFlyout(anchor)) return;
        var content = new StackPanel();
        content.Children.Add(FlyoutText("Add a website to vertical tabs", true));
        var field = new TextBox { MaxLength = 2048, MinHeight = 30, Padding = new Thickness(6), Margin = new Thickness(0, 8, 0, 0) };
        field.SetResourceReference(Control.BackgroundProperty, "ChromeInput");
        field.SetResourceReference(Control.ForegroundProperty, "ChromeText");
        System.Windows.Automation.AutomationProperties.SetName(field, "Website address");
        content.Children.Add(field);
        var error = FlyoutText(""); content.Children.Add(error);
        void AddWebsite()
        {
            var address = field.Text.Trim();
            if (!address.Contains("://", StringComparison.Ordinal)) address = "https://" + address;
            if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http") ||
                uri.Host.Length == 0 || uri.UserInfo.Length != 0 || address.Any(char.IsControl))
            { error.Text = "Enter a website address, such as wikipedia.org."; return; }
            var tab = AddTab(uri.AbsoluteUri);
            if (tab is not null) MoveToVertical(tab);
            CloseAllPopups();
        }
        content.Children.Add(FlyoutButton("Add website", AddWebsite));
        field.KeyDown += (_, args) => { if (args.Key == Key.Enter) { AddWebsite(); args.Handled = true; } };
        var popup = CreateShellFlyout(anchor, content, 290);
        activeToolbarPopup = popup; activeFlyoutAnchor = anchor;
        popup.IsOpen = true; toolbarFlyoutOpen = popup.IsOpen;
        field.Focus();
    }

    private bool IsOverVerticalSidebar(Point screenPoint)
    {
        if (!verticalSidebarOpen || isFullscreen || !VerticalSidebar.IsVisible) return false;
        var point = VerticalSidebar.PointFromScreen(screenPoint);
        return point.X >= 0 && point.X <= VerticalSidebar.ActualWidth &&
            point.Y <= VerticalSidebar.ActualHeight && point.Y >= 0;
    }

    private bool IsInsideWorkspaceDragArea(Point screenPoint)
    {
        if (!verticalSidebarOpen || isFullscreen) return false;
        var point = PointFromScreen(screenPoint);
        var top = TabStrip.TranslatePoint(new Point(0, TabStrip.ActualHeight), this).Y;
        return point.X >= 0 && point.X < ActualWidth && point.Y >= top && point.Y < ActualHeight;
    }

    private void VerticalTabMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: BrowserTab tab } || !CanUseWorkspaceTab(tab)) return;
        SelectTabFromPointer(tab);
        if ((Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != 0) { e.Handled = true; return; }
        verticalDragTab = tab; verticalDragStart = e.GetPosition(this);
    }

    private void VerticalTabMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed) { verticalDragTab = null; return; }
        if (verticalDragTab is not { } tab || e.LeftButton != MouseButtonState.Pressed ||
            sender is not FrameworkElement source || source.DataContext != tab || !CanUseWorkspaceTab(tab)) return;
        var point = e.GetPosition(this);
        if (Math.Abs(point.X - verticalDragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(point.Y - verticalDragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        verticalDragTab = null;
        e.Handled = true;
        if(!GuardModsIntent(()=>{}))return;
        DragDrop.DoDragDrop(source, new DataObject(VerticalDragFormat, tab), DragDropEffects.Move);
    }

    private void EndVerticalTabDrag(object sender, MouseButtonEventArgs e)
    {
        if (verticalDragTab is { } tab) SetSingleTabSelection(tab);
        verticalDragTab = null;
    }
    private void VerticalTabCaptureLost(object sender, MouseEventArgs e) => verticalDragTab = null;

    private void WorkspaceDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetData(VerticalDragFormat) is BrowserTab tab && CanUseWorkspaceTab(tab)
            ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private void WorkspaceDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(VerticalDragFormat) is not BrowserTab tab || !CanUseWorkspaceTab(tab)) return;
        var vertical = sender == VerticalSidebar;
        foreach (var entry in TabActionTargets(tab)) MoveToVertical(entry, vertical);
        if (vertical)
        {
            var position = e.GetPosition(VerticalTabHeaders);
            var before = verticalTabs.FirstOrDefault(candidate => candidate != tab && candidate.IsPinned == tab.IsPinned &&
                VerticalTabHeaders.ItemContainerGenerator.ContainerFromItem(candidate) is FrameworkElement row &&
                position.Y < row.TranslatePoint(new Point(), VerticalTabHeaders).Y + row.ActualHeight / 2);
            if (before is not null) tabs.Move(tabs.IndexOf(tab), tabs.IndexOf(before) - (tabs.IndexOf(tab) < tabs.IndexOf(before) ? 1 : 0));
            else
            {
                var last = tabs.LastOrDefault(candidate => candidate != tab && candidate.IsVertical && candidate.IsPinned == tab.IsPinned);
                if (last is not null) tabs.Move(tabs.IndexOf(tab), tabs.IndexOf(last) + (tabs.IndexOf(tab) > tabs.IndexOf(last) ? 1 : 0));
            }
            RefreshTabGroupStrip(); SaveSessionSnapshot();
        }
        e.Handled = true;
    }
}
