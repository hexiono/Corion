using System.Windows;
using System.Windows.Media;
using System.Windows.Controls;
using System.Windows.Input;

namespace Corion.Shell;

public partial class MainWindow
{
    private bool railExpanded;
    private void ApplyShellPresentation()
    {
        var options = AppearanceOptions.From(AppearancePreferences);
        // UI preview: Brave-style rounded tab pills with a little air around them (square stays square).
        Resources["TabSurfaceRadius"] = new CornerRadius(options.TabSurface == "square" ? 0 : options.TabSurface == "soft" ? 6 : 9);
        Resources["TabSurfaceMargin"] = options.TabSurface == "square" ? new Thickness(0) : new Thickness(3, 4, 3, 4);
        var high = options.Contrast == "high" || SystemParameters.HighContrast;
        GlideBrush("ChromeFocus", high ? Brushes.White : DownloadRingVisual.ColorBrush(options.FocusAccent));
        GlideBrush("TabMarkerBrush", high ? Brushes.White : DownloadRingVisual.ColorBrush(options.TabAccent));
        // The short line under the current tab read as a stray underline below its title. The tab's own
        // lighter, outlined surface already marks it, so the line shows only for a "Selected tab accent"
        // colour picked in Corion Mods, and in high contrast.
        Resources["TabMarkerVisibility"] = high || !string.Equals(options.TabAccent, new AppearanceOptions().TabAccent, StringComparison.OrdinalIgnoreCase)
            ? Visibility.Visible : Visibility.Collapsed;
        var collapsed = options.VerticalRailMode != "expanded" && !railExpanded;
        Resources["VerticalLabelsVisibility"] = collapsed ? Visibility.Collapsed : Visibility.Visible;
        Resources["VerticalSelectorPadding"] = collapsed ? new Thickness(12, 0, 0, 0) : new Thickness(8, 0, 27, 0);
        if (VerticalSidebar is not null) ApplyVerticalSidebarVisibility();
    }
    /// <summary>5.0 The new age: an accent colour slides to its new value (260 ms) instead of jumping, like the Appearance preview.</summary>
    private void GlideBrush(string key, Brush target)
    {
        if (target is not SolidColorBrush { } wanted) { Resources[key] = target; return; }
        if (Resources[key] is SolidColorBrush { IsFrozen: false } live && MotionEnabled)
        {
            if (live.Color == wanted.Color) return;
            live.BeginAnimation(SolidColorBrush.ColorProperty, new System.Windows.Media.Animation.ColorAnimation(wanted.Color, TimeSpan.FromMilliseconds(260))
            { EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut } });
            return;
        }
        Resources[key] = new SolidColorBrush(wanted.Color);
    }

    private void InitializeRailPresentation()
    {
        VerticalSidebar.MouseEnter += (_, _) => { if (AppearanceOptions.From(AppearancePreferences).VerticalRailMode != "auto") return; railExpanded = true; ApplyShellPresentation(); };
        VerticalSidebar.MouseLeave += (_, _) => { if (AppearanceOptions.From(AppearancePreferences).VerticalRailMode != "auto" || VerticalSidebar.IsKeyboardFocusWithin || HasOpenToolbarFlyout) return; railExpanded = false; ApplyShellPresentation(); };
        VerticalSidebar.IsKeyboardFocusWithinChanged += (_, _) => { if (AppearanceOptions.From(AppearancePreferences).VerticalRailMode == "auto") { railExpanded = VerticalSidebar.IsKeyboardFocusWithin || VerticalSidebar.IsMouseOver; ApplyShellPresentation(); } };
    }
    private void EditTabNickname(BrowserTab tab)
    {
        var view = new StudyToolWindow(this, "Tab nickname", "Website title: " + tab.Title + "\n" + tab.Address + "\nThe nickname applies to this open tab only. The real title remains in its preview.");
        var input = view.Input("Nickname (blank resets)", tab.Nickname ?? "", 60);
        view.Body.Children.Add(view.Button("Save nickname", () => { if (!tabs.Contains(tab) || tab.IsBurning) throw new InvalidOperationException("This tab was closed."); tab.Nickname = string.IsNullOrWhiteSpace(input.Text) ? null : input.Text.Trim(); view.Close(); return Task.CompletedTask; })); view.Show();
    }
    private void OpenToolbarArrangement()
    {
        if (IsPrivateWindow || activeTab?.IsPrivate == true) return;
        var view = new StudyToolWindow(this, "Arrange toolbar", "Drag utility controls to reorder them. Navigation, the address field and native window controls stay fixed. The app menu always remains accessible.");
        var original = settings.Current.ToolbarOrder.Concat(utilityButtons.Keys).Distinct(StringComparer.Ordinal).ToList(); var order = original.ToList();
        var hidden = settings.Current.ToolbarHiddenItems.ToHashSet(StringComparer.Ordinal);
        var visibility = new Dictionary<string, CheckBox>();
        var list = new ListBox { ItemsSource = order, MinHeight = 160, Background = Brushes.Transparent, Foreground = Brushes.White, AllowDrop = true, ItemTemplate = ToolbarToolTemplate() }; view.Body.Children.Add(list);
        void Show() { list.ItemsSource = null; list.ItemsSource = order; }
        void MoveSelected(int direction) { if (list.SelectedItem is not string key) { view.Status.Text = "Select a tool first."; return; } var index = order.IndexOf(key); var target = Math.Clamp(index + direction, 0, order.Count - 1); if (index != target) { order.RemoveAt(index); order.Insert(target, key); Show(); list.SelectedItem = key; list.Focus(); } }
        view.Body.Children.Add(view.Button("Move selected tool left", () => { MoveSelected(-1); return Task.CompletedTask; }));
        view.Body.Children.Add(view.Button("Move selected tool right", () => { MoveSelected(1); return Task.CompletedTask; }));
        list.PreviewMouseMove += (_, e) => { if (e.LeftButton == MouseButtonState.Pressed && list.SelectedItem is string key) DragDrop.DoDragDrop(list, new DataObject("Corion.ToolbarKey", key), DragDropEffects.Move); };
        list.Drop += (_, e) => { if (e.Data.GetData("Corion.ToolbarKey") is not string key || !order.Contains(key)) return; var hit = list.InputHitTest(e.GetPosition(list)) as DependencyObject;
            while (hit is not null && hit is not ListBoxItem) hit = VisualTreeHelper.GetParent(hit);
            var destination = hit is ListBoxItem row ? list.ItemContainerGenerator.IndexFromContainer(row) : order.Count;
            var previous = order.IndexOf(key); if (previous < destination) destination--; order.Remove(key); order.Insert(Math.Clamp(destination, 0, order.Count), key); Show(); e.Handled = true; };
        foreach (var key in original.Where(k => k != "menu")) { var box = new CheckBox { Content = "Show " + ToolbarToolName(key), IsChecked = !hidden.Contains(key), Margin = new Thickness(0,0,0,8) }; visibility[key] = box; view.Body.Children.Add(box); }
        void Preset(string[] entries, params string[] hide) { order = entries.ToList(); hidden = hide.ToHashSet(StringComparer.Ordinal); foreach(var entry in visibility) entry.Value.IsChecked = !hidden.Contains(entry.Key); Show(); }
        view.Body.Children.Add(view.Button("Browsing arrangement", () => { Preset(["player", "music", "logins", "extensions", "downloads", "dock", "reminders", "calculator", "hunting", "settings", "menu"]); return Task.CompletedTask; }));
        view.Body.Children.Add(view.Button("Study arrangement", () => { Preset(["dock", "reminders", "calculator", "player", "music", "downloads", "logins", "extensions", "hunting", "settings", "menu"], "extensions"); return Task.CompletedTask; }));
        view.Body.Children.Add(view.Button("Minimal arrangement", () => { Preset(["downloads", "settings", "extensions", "dock", "logins", "player", "music", "reminders", "calculator", "hunting", "menu"], "extensions", "dock", "logins", "player", "music", "reminders", "calculator", "hunting"); return Task.CompletedTask; }));
        view.Body.Children.Add(view.Button("Apply arrangement", async () => { var entries = order.ToArray(); var hide = visibility.Where(p => p.Value.IsChecked != true).Select(p => p.Key).ToArray(); await Task.Run(() => { settings.Update("toolbarOrder", entries); settings.Update("toolbarHiddenItems", hide); }, view.Lifetime.Token); view.Status.Text = "Toolbar order and visibility saved. Hidden tools remain in the app menu."; })); view.Show();
    }
    // The list keeps the saved keys ("dock"); people see the names the app menu uses.
    private static string ToolbarToolName(string key) => key switch
    {
        "player" => "Media player", "music" => "Music finder", "logins" => "Saved logins", "extensions" => "Extensions",
        "downloads" => "Downloads", "dock" => "Notes tray", "reminders" => "Reminders", "calculator" => "Calculator", "hunting" => "AI Hunting",
        "settings" => "Settings", "menu" => "Corion menu", _ => key,
    };
    private sealed class ToolbarToolNameConverter : System.Windows.Data.IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) => value is string key ? ToolbarToolName(key) : value;
        public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) => throw new NotSupportedException();
    }
    private static DataTemplate ToolbarToolTemplate()
    {
        var text = new FrameworkElementFactory(typeof(TextBlock));
        text.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding { Converter = new ToolbarToolNameConverter() });
        return new DataTemplate { VisualTree = text };
    }
    // UI preview: no dividers between toolbar tools; they sit close together like Brave's. Only removes old dividers.
    private void RefreshUtilityDividers()
    {
        foreach (var border in UtilityToolstrip.Children.OfType<Border>().ToArray()) UtilityToolstrip.Children.Remove(border);
    }
}
