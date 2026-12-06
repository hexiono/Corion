using System.Windows;
using System.Windows.Controls;

namespace Corion.Shell;

public partial class MainWindow
{
    private Window? duplicateReview;

    private static string DuplicatePageKey(BrowserTab tab)
    {
        // Preserve path, query ordering and fragments. Similar links can carry
        // different documents or signed tokens and are not safe duplicates.
        var address = tab.PendingAddress ?? tab.Address;
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme is "about" or "data") return string.Empty;
        return (tab.IsPrivate ? "private:" : "normal:") + uri.AbsoluteUri;
    }

    // Outlined window buttons; flyout rows read as plain text here.
    private static Button FooterButton(string text, Action action)
    {
        var button = new Button { Content = text, MinHeight = 34 };
        System.Windows.Automation.AutomationProperties.SetName(button, text);
        button.Click += (_, _) => action();
        return button;
    }

    private void OpenDuplicateTabs()
    {
        if (duplicateReview is { IsVisible: true }) { duplicateReview.Activate(); return; }
        var window = new Window { Title = "Duplicate tabs - Corion", Owner = this, Width = 620, Height = 480,
            MinWidth = 420, MinHeight = 300, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = (System.Windows.Media.Brush)FindResource("ChromeBackground"),
            Foreground = (System.Windows.Media.Brush)FindResource("ChromeText"), Icon = Icon };
        duplicateReview = window;
        InstallerToolChrome.Adopt(window); // UI preview: installer style
        window.Closed += (_, _) => duplicateReview = null;
        window.PreviewKeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) { window.Close(); e.Handled = true; } };
        var surface = new DockPanel { Margin = new Thickness(18) };
        var heading = FlyoutText("Review repeated pages", true); DockPanel.SetDock(heading, Dock.Top); surface.Children.Add(heading);
        var hint = FlyoutText("Choose copies to close. One copy per page is kept by default. Pinned and active tabs are preferred.");
        DockPanel.SetDock(hint, Dock.Top); surface.Children.Add(hint);
        var footer = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 0) };
        DockPanel.SetDock(footer, Dock.Bottom); surface.Children.Add(footer);
        var list = new StackPanel();
        var choices = new Dictionary<CheckBox, (BrowserTab Tab, string PageKey)>();
        void Populate()
        {
            list.Children.Clear(); choices.Clear();
            var groups = tabs.Where(CanUseWorkspaceTab).GroupBy(DuplicatePageKey)
                .Where(group => group.Key.Length > 0 && group.Count() > 1).ToArray();
            if (groups.Length == 0) { list.Children.Add(FlyoutText("No duplicate pages in this window.")); return; }
            foreach (var group in groups)
            {
                var keep = group.OrderByDescending(tab => tab.IsPinned).ThenByDescending(tab => tab == activeTab).First();
                var address = group.First().Address;
                list.Children.Add(FlyoutText(IsStartPage(address) ? "New tab" : InternalPageName(address) ?? address));
                foreach (var tab in group)
                {
                    var row = new CheckBox { IsChecked = tab != keep, Margin = new Thickness(0, 0, 0, 8),
                        Foreground = window.Foreground,
                        Content = tab.Title + (tab == activeTab ? " (active)" : "") + (tab.IsPinned ? " (pinned)" : "") +
                            (tab.IsPrivate ? " (private)" : ""), ToolTip = IsStartPage(tab.Address) ? "New tab" : InternalPageName(tab.Address) ?? tab.Address };
                    choices.Add(row, (tab, group.Key)); list.Children.Add(row);
                }
            }
        }
        var closeCopies = FooterButton("Close selected copies", () =>
        {
            var currentDuplicates = tabs.Where(CanUseWorkspaceTab).GroupBy(DuplicatePageKey)
                .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet(StringComparer.Ordinal);
            var close = choices.Where(entry => entry.Key.IsChecked == true && currentDuplicates.Contains(entry.Value.PageKey) &&
                DuplicatePageKey(entry.Value.Tab) == entry.Value.PageKey).Select(entry => entry.Value.Tab).ToArray();
            foreach (var tab in close) if (CanUseWorkspaceTab(tab)) CloseTab(tab);
            if (!closed) Populate();
        });
        closeCopies.Tag = "primary";
        footer.Children.Add(closeCopies);
        footer.Children.Add(FooterButton("Refresh", Populate));
        footer.Children.Add(FooterButton("Done", window.Close));
        surface.Children.Add(new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        window.Content = surface; Populate(); window.Show();
    }
}
