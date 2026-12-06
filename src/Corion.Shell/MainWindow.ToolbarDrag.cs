using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Path = System.Windows.Shapes.Path;

namespace Corion.Shell;

/// <summary>
/// Toolbar icons are dragged by Corion itself (1 Dec 2026; Windows' drag closed the menu and showed a "no" sign):
///   anywhere along the toolbar to reorder; over ≡ or below the toolbar the menu opens by itself;
///   into the menu's tools, exactly where they are dropped; inside the tools to move them around;
///   from the tools back onto the toolbar. The icon follows the pointer, the others make room, Escape puts it back.
/// The order and the hidden set are the existing toolbarOrder / toolbarHiddenItems settings (hidden ones in menu order).
/// </summary>
public partial class MainWindow
{
    private Point toolbarDragStart;
    private string? toolbarDragCandidate;
    private Rectangle? toolbarDropMarker;

    private bool CanCustomizeToolbar => !IsPrivateWindow && activeTab?.IsPrivate != true;

    private void InitializeToolbarDrag()
    {
        foreach (var (key, button) in utilityButtons.Where(pair => pair.Key != "menu"))
        {
            button.PreviewMouseLeftButtonDown += (_, e) => { toolbarDragStart = e.GetPosition(this); toolbarDragCandidate = key; };
            button.PreviewMouseLeftButtonUp += (_, _) => toolbarDragCandidate = null;
            button.PreviewMouseMove += (_, e) =>
            {
                if (toolbarDragCandidate != key || e.LeftButton != MouseButtonState.Pressed || !PastDragThreshold(e.GetPosition(this))) return;
                toolbarDragCandidate = null;
                if (!CanCustomizeToolbar) return;
                button.ReleaseMouseCapture(); // no click when it is let go
                e.Handled = true;
                BeginToolDrag(key, fromMenu: false);
            };
        }
    }

    // ---------- the drag ----------

    private sealed class ToolDrag(string key, bool fromMenu)
    {
        internal readonly string Key = key;
        internal readonly bool FromMenu = fromMenu;
        internal Popup? Ghost;
        internal DispatcherTimer? Timer;
        internal int Place = -1;          // place in the menu's tools, -1 = not over the menu
        internal string? Before;          // toolbar icon it goes in front of, null = not over the toolbar
        internal DateTime? OverMenuSince;
    }

    private ToolDrag? toolDrag;

    private void BeginToolDrag(string key, bool fromMenu)
    {
        if (toolDrag is not null || closed || !utilityButtons.TryGetValue(key, out var button)) return;
        if (!fromMenu) CloseAllPopups();
        var tool = ToolbarTools.FirstOrDefault(entry => entry.Key == key);
        if (tool.Key is null) return;
        toolDrag = new ToolDrag(key, fromMenu) { Ghost = CreateToolGhost(tool.Glyph) };
        if (!fromMenu) button.Opacity = 0.25;
        HoldMenuForDrag();
        toolDrag.Ghost!.IsOpen = true;
        toolDrag.Timer = new DispatcherTimer(DispatcherPriority.Input, Dispatcher) { Interval = TimeSpan.FromMilliseconds(10) };
        toolDrag.Timer.Tick += (_, _) => ToolDragTick();
        toolDrag.Timer.Start();
    }

    private bool menuHeldForDrag;
    private void SwallowWhileDragging(object sender, MouseButtonEventArgs e) { if (menuHeldForDrag) e.Handled = true; }

    // While a tool is dragged the menu neither closes nor clicks what is under the pointer.
    private void HoldMenuForDrag()
    {
        if (appMenu is not { } menu) return;
        menu.StaysOpen = true;
        // Not IsHitTestVisible = false: WPF then drops the menu's mouse capture, which closes it.
        if (!menuHeldForDrag) { menu.PreviewMouseDown += SwallowWhileDragging; menu.PreviewMouseUp += SwallowWhileDragging; }
        menuHeldForDrag = true;
    }

    private void ToolDragTick()
    {
        if (toolDrag is not { } drag) return;
        var held = (ToolKeyState(0x01) & 0x8000) != 0;
        if (closed || !CanCustomizeToolbar || (ToolKeyState(0x1B) & 0x8000) != 0) { EndToolDrag(drop: false); return; }
        MoveToolGhost();
        TrackToolDrag(drag);
        if (!held) EndToolDrag(drop: true);
    }

    private void TrackToolDrag(ToolDrag drag)
    {
        LayoutGetCursorPos(out var cursor);
        var screen = new Point(cursor.X, cursor.Y);
        var overMenuButton = Contains(MenuButton, screen, 3);
        var toolbar = UtilityToolstrip.Parent as FrameworkElement;
        var overToolbar = !overMenuButton && toolbar is not null && Contains(toolbar, screen, 6);

        // Over ≡ for a moment, or pulled down below the toolbar: the menu opens as the place to drop.
        if (appMenu is null)
        {
            var below = NavigationToolbar.IsVisible && screen.Y > NavigationToolbar.PointToScreen(new Point(0, NavigationToolbar.ActualHeight)).Y + 14 * DragScale;
            if (overMenuButton || below)
            {
                drag.OverMenuSince ??= DateTime.UtcNow;
                if (below || DateTime.UtcNow - drag.OverMenuSince > TimeSpan.FromMilliseconds(110)) { ShowAppMenu(); HoldMenuForDrag(); }
            }
            else drag.OverMenuSince = null;
        }
        var menuOpen = appMenu is { IsOpen: true, IsVisible: true };
        var place = -1;
        if (menuOpen && toolTiles is { IsVisible: true } tiles && PresentationSource.FromVisual(tiles) is not null && PresentationSource.FromVisual(appMenu!) is not null && (Contains(appMenu!, screen, 0) || overMenuButton))
        {
            var inside = tiles.PointFromScreen(screen);
            var cell = ToolTileSize + 2;
            var count = tiles.Children.OfType<Button>().Count(tile => (string)tile.Tag != drag.Key);
            var columns = Math.Max(1, (int)(Math.Max(tiles.ActualWidth, cell) / cell));
            // Beside the tools but still in the menu: the end.
            place = inside.Y < -10 || inside.Y > tiles.ActualHeight + 14 || overMenuButton ? count
                : Math.Clamp((int)Math.Max(0, Math.Floor(inside.Y / cell)) * columns + (int)Math.Clamp(Math.Floor(inside.X / cell), 0, columns), 0, count);
        }
        if (place != drag.Place) { drag.Place = place; ShowToolPlace(drag); }
        var before = place < 0 && overToolbar ? DropTarget(UtilityToolstrip.PointFromScreen(screen)) : null;
        if (before != drag.Before)
        {
            drag.Before = before;
            if (before is null) RemoveDropMarker(); else ShowDropMarker(before);
        }
        MenuButton.SetResourceReference(BackgroundProperty, overMenuButton ? "ChromeHover" : "ChromeBackground");
        if (!overMenuButton) MenuButton.ClearValue(BackgroundProperty);
    }

    private double DragScale => VisualTreeHelper.GetDpi(this).DpiScaleX;

    private bool Contains(FrameworkElement element, Point screen, double margin)
    {
        if (!element.IsVisible || PresentationSource.FromVisual(element) is null) return false;
        var point = element.PointFromScreen(screen);
        return point.X >= -margin && point.Y >= -margin && point.X <= element.ActualWidth + margin && point.Y <= element.ActualHeight + margin;
    }

    private void EndToolDrag(bool drop)
    {
        if (toolDrag is not { } drag) return;
        toolDrag = null;
        drag.Timer?.Stop();
        RemoveDropMarker();
        MenuButton.ClearValue(BackgroundProperty);
        if (drag.Ghost is not null) drag.Ghost.IsOpen = false;
        if (utilityButtons.TryGetValue(drag.Key, out var button)) button.Opacity = 1;
        if (!closed)
        {
            if (drop && drag.Place >= 0) MoveToolIntoMenu(drag.Key, drag.Place);
            else if (drop && drag.Before is { } before) MoveToolOntoToolbar(drag.Key, before);
            RefreshToolsTray();
        }
        // After this mouse-up has been handled, so it does not click what is under the pointer.
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (toolDrag is not null) return;
            menuHeldForDrag = false;
            if (appMenu is not { } menu) return;
            menu.PreviewMouseDown -= SwallowWhileDragging; menu.PreviewMouseUp -= SwallowWhileDragging;
            menu.StaysOpen = false;
        });
    }

    private Popup CreateToolGhost(string glyph)
    {
        var icon = new Path { Data = (Geometry)FindResource(glyph), Width = 17, Height = 17, Stretch = Stretch.Uniform, StrokeThickness = 1.5,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        icon.SetResourceReference(Shape.StrokeProperty, "ChromeText");
        var face = new Border { CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), Child = icon };
        face.SetResourceReference(Border.BackgroundProperty, "ChromeRaised");
        face.SetResourceReference(Border.BorderBrushProperty, "ChromeFocus");
        // A popup, not a window: on a monitor with another scale a window's own DPI change took the focus, which closed the menu.
        var ghost = new Popup { AllowsTransparency = true, StaysOpen = true, Focusable = false, IsHitTestVisible = false, PlacementTarget = this, Placement = PlacementMode.Relative, Child = face };
        face.Width = face.Height = 38;
        ghost.Resources.MergedDictionaries.Add(Resources);
        ghost.Opened += (_, _) =>
        {
            if (PresentationSource.FromVisual(face) is not HwndSource source) return;
            PeekSetWindowLong(source.Handle, -20, PeekGetWindowLong(source.Handle, -20) | 0x08000000 | 0x80 | 0x20 /* no activate, tool, click-through */);
            MoveToolGhost();
        };
        if (!MotionEnabled) return ghost;
        var lift = new ScaleTransform(0.8, 0.8); face.RenderTransformOrigin = new Point(0.5, 0.5); face.RenderTransform = lift;
        var grow = new DoubleAnimation(0.8, 1, TimeSpan.FromMilliseconds(150)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        lift.BeginAnimation(ScaleTransform.ScaleXProperty, grow); lift.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
        return ghost;
    }

    private void MoveToolGhost()
    {
        if (toolDrag?.Ghost is not { IsOpen: true, Child: { } face } || PresentationSource.FromVisual(face) is not HwndSource source || !LayoutGetCursorPos(out var cursor)) return;
        var half = (int)(19 * DragScale);
        PeekSetWindowPos(source.Handle, -1 /* above the menu */, cursor.X - half, cursor.Y - half, 0, 0, 0x0001 | 0x0010 /* no size, no activate */);
    }

    [DllImport("user32.dll", EntryPoint = "GetAsyncKeyState")] private static extern short ToolKeyState(int key);

    private bool PastDragThreshold(Point now) =>
        Math.Abs(now.X - toolbarDragStart.X) > SystemParameters.MinimumHorizontalDragDistance * 2 ||
        Math.Abs(now.Y - toolbarDragStart.Y) > SystemParameters.MinimumVerticalDragDistance * 2;

    // ---------- where it lands on the toolbar ----------

    /// <summary>The visible icon the dropped one goes in front of ("menu" = the end).</summary>
    private string DropTarget(Point inStrip)
    {
        foreach (var button in UtilityToolstrip.Children.OfType<Button>().Where(b => b.Visibility == Visibility.Visible && b != MenuButton))
        {
            var left = button.TranslatePoint(new Point(0, 0), UtilityToolstrip).X;
            if (inStrip.X < left + button.ActualWidth / 2) return utilityButtons.First(p => p.Value == button).Key;
        }
        return "menu";
    }

    private void ShowDropMarker(string beforeKey)
    {
        toolbarDropMarker ??= CreateDropMarker();
        var target = utilityButtons[beforeKey];
        var index = UtilityToolstrip.Children.IndexOf(target);
        var current = UtilityToolstrip.Children.IndexOf(toolbarDropMarker);
        if (current >= 0 && (current == index - 1 || current == index)) return;
        if (current >= 0) UtilityToolstrip.Children.Remove(toolbarDropMarker);
        UtilityToolstrip.Children.Insert(UtilityToolstrip.Children.IndexOf(target), toolbarDropMarker);
        if (MotionEnabled)
            toolbarDropMarker.BeginAnimation(HeightProperty, new DoubleAnimation(6, 22, TimeSpan.FromMilliseconds(140)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }

    private Rectangle CreateDropMarker()
    {
        var marker = new Rectangle { Width = 3, Height = 22, RadiusX = 1.5, RadiusY = 1.5, Margin = new Thickness(2, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        marker.SetResourceReference(Shape.FillProperty, "ChromeFocus");
        return marker;
    }

    private void RemoveDropMarker()
    {
        if (toolbarDropMarker is not null) UtilityToolstrip.Children.Remove(toolbarDropMarker);
    }

    // ---------- moving ----------

    private void MoveToolIntoMenu(string key, int place)
    {
        if (key == "menu" || !utilityButtons.TryGetValue(key, out var button)) return;
        var hidden = settings.Current.ToolbarHiddenItems.Where(item => item != key).ToList();
        hidden.Insert(Math.Clamp(place, 0, hidden.Count), key);
        if (hidden.SequenceEqual(settings.Current.ToolbarHiddenItems)) return;
        void Save()
        {
            button.Visibility = Visibility.Collapsed;
            button.BeginAnimation(WidthProperty, null);
            button.BeginAnimation(OpacityProperty, null);
            button.Opacity = 1;
            settings.Update("toolbarHiddenItems", hidden.ToArray());
            ApplyAppearancePreferences();
            RefreshToolsTray();
        }
        if (!MotionEnabled || button.Visibility != Visibility.Visible) { Save(); return; }
        // Shrink away; the icons to its right slide over as its width closes.
        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
        var shrink = new DoubleAnimation(button.ActualWidth, 0, TimeSpan.FromMilliseconds(190)) { EasingFunction = ease };
        shrink.Completed += (_, _) => Save();
        button.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(140)));
        button.BeginAnimation(WidthProperty, shrink);
    }

    private void MoveToolOntoToolbar(string key, string beforeKey)
    {
        if (key == "menu" || !utilityButtons.TryGetValue(key, out var button)) return;
        if (key == beforeKey) return;
        var order = settings.Current.ToolbarOrder.Concat(utilityButtons.Keys).Distinct(StringComparer.Ordinal).Where(k => k != key).ToList();
        var at = order.IndexOf(beforeKey);
        order.Insert(at < 0 ? order.IndexOf("menu") : at, key);
        order.Remove("menu");
        order.Add("menu");
        var wasHidden = button.Visibility != Visibility.Visible;
        settings.Update("toolbarOrder", order.ToArray());
        settings.Update("toolbarHiddenItems", settings.Current.ToolbarHiddenItems.Where(k => k != key).ToArray());
        ApplyAppearancePreferences();
        if (!MotionEnabled) return;
        var width = (double)FindResource("ToolbarButtonWidth");
        if (wasHidden)
        {
            // Grow into place with a little overshoot; neighbours make room as it widens.
            var grow = new DoubleAnimation(0, width, TimeSpan.FromMilliseconds(260)) { EasingFunction = new BackEase { Amplitude = 0.35, EasingMode = EasingMode.EaseOut } };
            grow.Completed += (_, _) => button.BeginAnimation(WidthProperty, null);
            button.BeginAnimation(WidthProperty, grow);
            button.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)));
        }
        else
        {
            // Reordered: a small settle so the eye follows it.
            var settle = new ScaleTransform(1, 1);
            button.RenderTransformOrigin = new Point(0.5, 0.5);
            button.RenderTransform = settle;
            var pop = new DoubleAnimation(0.82, 1, TimeSpan.FromMilliseconds(240)) { EasingFunction = new BackEase { Amplitude = 0.5, EasingMode = EasingMode.EaseOut } };
            settle.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
            settle.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
        }
    }

    // ---------- the tools tray inside the menu ----------

    private const double ToolTileSize = 32;

    private MenuItem? toolsTrayItem;
    private WrapPanel? toolTiles;
    private Border? toolPlace;

    private MenuItem CreateToolsTrayItem(bool canCustomize) => toolsTrayItem = MenuPanel(BuildToolsTray(canCustomize));

    private void RefreshToolsTray()
    {
        if (appMenu is not null && toolsTrayItem is not null) toolsTrayItem.Header = BuildToolsTray(CanCustomizeToolbar);
    }

    private FrameworkElement BuildToolsTray(bool canCustomize)
    {
        var tray = new StackPanel { Margin = new Thickness(6, 4, 6, 4), Background = Brushes.Transparent };
        var head = new Grid { Margin = new Thickness(4, 0, 2, 4) };
        var title = new TextBlock { Text = "Your tools", FontSize = 11.5, FontWeight = FontWeights.SemiBold };
        title.SetResourceReference(TextBlock.ForegroundProperty, "ChromeSecondaryText");
        var hint = new TextBlock { Text = canCustomize ? "Drag to move, or to the toolbar" : "Open a normal window to rearrange", FontSize = 11, HorizontalAlignment = HorizontalAlignment.Right };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "ChromeMutedText");
        head.Children.Add(title);
        head.Children.Add(hint);
        tray.Children.Add(head);

        // In the order they were put there. Icon tiles (name in the tooltip) so one row keeps the menu about Chrome's width.
        toolTiles = new WrapPanel { Width = ToolbarTools.Length * (ToolTileSize + 2), MinHeight = ToolTileSize + 2, HorizontalAlignment = HorizontalAlignment.Left };
        toolPlace = null;
        var shown = settings.Current.ToolbarHiddenItems.Select(key => ToolbarTools.FirstOrDefault(tool => tool.Key == key)).Where(tool => tool.Key is not null).ToArray();
        foreach (var (key, label, glyph) in shown) toolTiles.Children.Add(ToolTile(key, label, glyph, canCustomize));
        var inside = new Grid();
        inside.Children.Add(toolTiles);
        if (shown.Length == 0)
        {
            var empty = new TextBlock { Text = "Drag toolbar icons here to tuck them away.", FontSize = 12, Margin = new Thickness(8, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, IsHitTestVisible = false };
            empty.SetResourceReference(TextBlock.ForegroundProperty, "ChromeMutedText");
            inside.Children.Add(empty);
        }
        var drop = new Border { CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), Padding = new Thickness(4), Child = inside };
        drop.SetResourceReference(Border.BorderBrushProperty, "ChromeDivider");
        tray.Children.Add(drop);
        return tray;
    }

    // An outlined place opens where the tool would land; the other tools slide aside.
    private void ShowToolPlace(ToolDrag drag)
    {
        if (toolTiles is not { } tiles) return;
        var was = new Dictionary<UIElement, Point>();
        foreach (UIElement child in tiles.Children) if (child.Visibility == Visibility.Visible) was[child] = child.TranslatePoint(new Point(), tiles);
        foreach (var tile in tiles.Children.OfType<Button>()) tile.Visibility = (string)tile.Tag == drag.Key ? Visibility.Collapsed : Visibility.Visible;
        if (toolPlace is not null) tiles.Children.Remove(toolPlace);
        if (drag.Place >= 0)
        {
            if (toolPlace is null)
            {
                toolPlace = new Border { Width = ToolTileSize, Height = ToolTileSize, Margin = new Thickness(1), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1.5), IsHitTestVisible = false };
                toolPlace.SetResourceReference(Border.BorderBrushProperty, "ChromeFocus");
                toolPlace.SetResourceReference(Border.BackgroundProperty, "ChromeHover");
            }
            var others = tiles.Children.OfType<Button>().Where(tile => (string)tile.Tag != drag.Key).ToArray();
            var at = drag.Place < others.Length ? tiles.Children.IndexOf(others[drag.Place]) : tiles.Children.Count;
            tiles.Children.Insert(at, toolPlace);
        }
        if (!MotionEnabled) return;
        tiles.UpdateLayout();
        foreach (UIElement child in tiles.Children)
        {
            if (child is not Button || child.Visibility != Visibility.Visible || !was.TryGetValue(child, out var from)) continue;
            child.RenderTransform = Transform.Identity;
            var to = child.TranslatePoint(new Point(), tiles);
            if ((from - to).Length < 1) continue;
            var slide = new TranslateTransform(from.X - to.X, from.Y - to.Y);
            child.RenderTransform = slide;
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(150)) { EasingFunction = ease });
            slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(150)) { EasingFunction = ease });
        }
    }

    private Button ToolTile(string key, string label, string glyph, bool canDrag)
    {
        var tile = new Button { Width = ToolTileSize, Height = ToolTileSize, Margin = new Thickness(1), Cursor = Cursors.Hand, Tag = key, ToolTip = label + (canDrag ? "\nDrag to move it, or onto the toolbar" : "") };
        tile.Template = TileTemplate();
        var icon = new Path { Data = (Geometry)FindResource(glyph), Width = 16, Height = 16, Stretch = Stretch.Uniform, StrokeThickness = 1.5,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        icon.SetResourceReference(Shape.StrokeProperty, "ChromeText");
        tile.Content = icon;
        AutomationProperties.SetName(tile, label);
        tile.Click += (_, _) => { if (toolDrag is not null) return; if (appMenu is not null) appMenu.IsOpen = false; OpenTool(key); };
        if (!canDrag) return tile;
        tile.PreviewMouseLeftButtonDown += (_, e) => { toolbarDragStart = e.GetPosition(this); toolbarDragCandidate = "tile:" + key; };
        tile.PreviewMouseLeftButtonUp += (_, _) => toolbarDragCandidate = null;
        tile.PreviewMouseMove += (_, e) =>
        {
            if (toolbarDragCandidate != "tile:" + key || e.LeftButton != MouseButtonState.Pressed || !PastDragThreshold(e.GetPosition(this))) return;
            toolbarDragCandidate = null;
            e.Handled = true;
            HoldMenuForDrag();
            tile.ReleaseMouseCapture();
            BeginToolDrag(key, fromMenu: true);
        };
        // The same with the keyboard: Ctrl and an arrow moves the tool.
        tile.PreviewKeyDown += (_, e) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.Control || e.Key is not (Key.Left or Key.Right)) return;
            e.Handled = true;
            var at = Array.IndexOf(settings.Current.ToolbarHiddenItems, key) + (e.Key == Key.Left ? -1 : 1);
            if (at < 0 || at >= settings.Current.ToolbarHiddenItems.Length) return;
            MoveToolIntoMenu(key, at);
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => toolTiles?.Children.OfType<Button>().FirstOrDefault(entry => (string)entry.Tag == key)?.Focus());
        };
        return tile;
    }

    private static ControlTemplate? tileTemplate;

    private static ControlTemplate TileTemplate()
    {
        if (tileTemplate is not null) return tileTemplate;
        var border = new FrameworkElementFactory(typeof(Border), "Surface");
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
        border.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        border.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
        var template = new ControlTemplate(typeof(Button)) { VisualTree = border };
        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Border.BackgroundProperty, new DynamicResourceExtension("ChromeHover"), "Surface"));
        template.Triggers.Add(hover);
        var press = new Trigger { Property = ButtonBase.IsPressedProperty, Value = true };
        press.Setters.Add(new Setter(Border.BackgroundProperty, new DynamicResourceExtension("ChromePressed"), "Surface"));
        template.Triggers.Add(press);
        template.Seal();
        return tileTemplate = template;
    }

    /// <summary>What an icon does when it's opened from the menu instead of the toolbar.</summary>
    private void OpenTool(string key)
    {
        // A tile is clicked inside the ≡ menu, which is still the open flyout on MenuButton. Tools that open a
        // flyout from MenuButton (Notes tray, Music finder, Downloads) took that click as "close it" and opened
        // nothing. Close the menu's flyout first, as the menu's own Downloads row does.
        CloseAllPopups();
        switch (key)
        {
            case "player": if (activeTab is { } tab) OpenFloatingPlayer(tab); break;
            case "music": OpenMusicFinder(MenuButton, new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); break;
            case "logins": OpenSettingsTab("logins"); break;
            case "dock": ShowNotesTray(); break;
            case "reminders": OpenReminders(); break;
            case "calculator": OpenCalculator(); break;
            case "hunting": OpenAiHunting(); break;
            case "extensions": ShowExtensionManager(); break;
            case "downloads": ShowDownloads(MenuButton, new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); break;
            case "settings": OpenSettingsTab(); break;
        }
    }
}
