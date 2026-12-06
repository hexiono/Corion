using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Corion.Shell;

// Floating address bar (1 Dec 2026): Ctrl+L opens the address in the middle of the page, with matching open tabs and
// bookmarks below it. Nothing is sent anywhere while typing. Settings → Corion Mods → Window shape.
public partial class MainWindow
{
    private Window? floatingAddress;

    private bool OpenFloatingAddress()
    {
        if (closed || clearingBrowsingData || activeTab is not { } source) return false;
        if (floatingAddress is not null) { floatingAddress.Activate(); return true; }
        CloseAllPopups(); CloseSidePeek();
        var shownText = addressFullText.Length > 0 ? addressFullText : AddressBar.Text;
        var input = new TextBox { FontSize = 18, Padding = new Thickness(14, 12, 14, 12), BorderThickness = new Thickness(0), Background = Brushes.Transparent, Text = shownText, MaxLength = 4096 };
        input.SetResourceReference(Control.ForegroundProperty, "ChromeText");
        input.SetResourceReference(System.Windows.Controls.Primitives.TextBoxBase.CaretBrushProperty, "ChromeText");
        AutomationProperties.SetName(input, "Search or enter address");
        var rows = new StackPanel { Margin = new Thickness(8, 0, 8, 8), Visibility = Visibility.Collapsed };
        var panel = new Border { CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(1), Margin = new Thickness(12), Child = new StackPanel { Children = { input, rows } } };
        panel.SetResourceReference(Border.BackgroundProperty, "ChromePanel");
        panel.SetResourceReference(Border.BorderBrushProperty, "ChromeDivider");
        var lift = new TranslateTransform(); panel.RenderTransform = lift;
        var window = new Window
        {
            Owner = this, Title = "Search or enter address", WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent,
            ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, SizeToContent = SizeToContent.Height, Width = Math.Clamp(ActualWidth * .56, 420, 760),
            Content = panel, FontFamily = FontFamily, WindowStartupLocation = WindowStartupLocation.Manual
        };
        window.Resources.MergedDictionaries.Add(Resources);
        var origin = PointToScreen(new Point());
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        window.Left = origin.X / scale + (ActualWidth - window.Width) / 2;
        window.Top = origin.Y / scale + ActualHeight * .24;
        floatingAddress = window;
        var picks = new List<(Border Row, Action Pick)>();
        var chosen = -1;
        var leaving = false;
        void Leave()
        {
            if (leaving) return;
            leaving = true; floatingAddress = null;
            var wasActive = window.IsActive;
            window.Close();
            if (wasActive && !closed) Activate();
        }
        void Go(string text)
        {
            Leave();
            if (!tabs.Contains(source) || activeTab != source || ResolveNavigation(text) is not { } target) return;
            EndPageFullscreen(tellPage: true);
            RememberSubmittedSearch(source, text);
            Navigate(source, target);
        }
        void Choose(int index)
        {
            chosen = picks.Count == 0 ? -1 : Math.Clamp(index, -1, picks.Count - 1);
            for (var at = 0; at < picks.Count; at++) picks[at].Row.SetResourceReference(Border.BackgroundProperty, at == chosen ? "ChromeSelectedTab" : "ChromePanel");
        }
        void Refresh()
        {
            rows.Children.Clear(); picks.Clear(); chosen = -1;
            var words = input.Text.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length > 0 && input.Text != shownText)
            {
                bool Matches(string title, string address) => words.All(word => title.Contains(word, StringComparison.CurrentCultureIgnoreCase) || address.Contains(word, StringComparison.OrdinalIgnoreCase));
                void Add(string kind, string title, Action pick)
                {
                    // The label is measured first, so a long title is cut short instead of pushing it out of the row.
                    var label = new TextBlock { Text = "   ·   " + kind, FontSize = 13 };
                    label.SetResourceReference(TextBlock.ForegroundProperty, "ChromeText");
                    DockPanel.SetDock(label, Dock.Right);
                    var name = new TextBlock { Text = title, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 13 };
                    name.SetResourceReference(TextBlock.ForegroundProperty, "ChromeText");
                    var line = new DockPanel { HorizontalAlignment = HorizontalAlignment.Left, Children = { label, name } };
                    var row = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 9, 10, 9), Child = line, Cursor = Cursors.Hand };
                    row.SetResourceReference(Border.BackgroundProperty, "ChromePanel");
                    var at = picks.Count;
                    row.MouseEnter += (_, _) => Choose(at);
                    row.MouseLeftButtonUp += (_, e) => { e.Handled = true; pick(); };
                    picks.Add((row, pick)); rows.Children.Add(row);
                }
                foreach (var tab in tabs.Where(tab => tab != source && !tab.IsBurning && Matches(tab.DisplayTitle, tab.Address)).Take(4))
                    Add("open tab", tab.DisplayTitle, () => { Leave(); if (tabs.Contains(tab)) SelectTab(tab); });
                if (!IsPrivateWindow)
                    foreach (var bookmark in bookmarks.Where(entry => Matches(entry.Title, entry.Address)).Take(4))
                        Add("bookmark", bookmark.Title, () => Go(bookmark.Address));
            }
            rows.Visibility = picks.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        input.TextChanged += (_, _) => Refresh();
        window.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { e.Handled = true; Leave(); }
            else if (e.Key == Key.Enter)
            {
                e.Handled = true;
                if (chosen >= 0) picks[chosen].Pick();
                else if (input.Text.Trim() is { Length: > 0 } text) Go(text);
            }
            else if (e.Key is Key.Down or Key.Up && picks.Count > 0) { e.Handled = true; Choose(chosen + (e.Key == Key.Down ? 1 : -1)); }
        };
        window.Deactivated += (_, _) => Dispatcher.BeginInvoke(Leave);
        window.Loaded += (_, _) =>
        {
            input.Focus(); input.SelectAll();
            if (!MotionEnabled) return;
            lift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(180)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            panel.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(120)));
        };
        window.Show(); window.Activate();
        return true;
    }
}
