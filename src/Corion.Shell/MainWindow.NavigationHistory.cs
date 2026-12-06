using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using CefSharp;

namespace Corion.Shell;

/// <summary>
/// Right-click or press-and-hold on Back/Forward lists earlier/later pages of
/// the tab, as in other browsers (QA COR-020).
/// </summary>
public partial class MainWindow
{
    private const int HistoryMenuLimit = 15;
    private DispatcherTimer? historyHoldTimer;
    private bool historyHoldShown;

    private void ShowBackHistory(object sender, MouseButtonEventArgs e) { e.Handled = true; ShowNavigationHistory(back: true, (FrameworkElement)sender); }
    private void ShowForwardHistory(object sender, MouseButtonEventArgs e) { e.Handled = true; ShowNavigationHistory(back: false, (FrameworkElement)sender); }

    private void BeginHistoryHold(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement anchor) return;
        historyHoldShown = false;
        historyHoldTimer?.Stop();
        historyHoldTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        historyHoldTimer.Tick += (_, _) =>
        {
            historyHoldTimer?.Stop();
            if (Mouse.LeftButton != MouseButtonState.Pressed || !anchor.IsMouseOver) return;
            historyHoldShown = true;
            ShowNavigationHistory(back: anchor == BackButton, anchor);
        };
        historyHoldTimer.Start();
    }

    private void EndHistoryHold(object sender, MouseButtonEventArgs e)
    {
        historyHoldTimer?.Stop();
        // The list already opened: don't also go back/forward on release.
        if (historyHoldShown) { historyHoldShown = false; e.Handled = true; }
    }

    private async void ShowNavigationHistory(bool back, FrameworkElement anchor)
    {
        if (closed || clearingBrowsingData || activeTab is not { } tab || tab.IsBurning || tab.BrowserClosing ||
            !tab.Browser.IsBrowserInitialized) return;
        List<NavigationEntry> entries;
        try
        {
            var host = tab.Browser.GetBrowser()?.GetHost();
            if (host is null) return;
            var visitor = new TaskNavigationEntryVisitor();
            host.GetNavigationEntries(visitor, false);
            entries = (await visitor.Task).ToList();
        }
        catch (Exception error) when (error is ObjectDisposedException or InvalidOperationException) { return; }
        if (closed || activeTab != tab) return;
        var current = entries.FindIndex(entry => entry.IsCurrent);
        if (current < 0) return;
        var menu = new ContextMenu { Style = (Style)FindResource("TabMenuStyle"), PlacementTarget = anchor, Placement = PlacementMode.Bottom };
        var indexes = back
            ? Enumerable.Range(0, current).Reverse().Take(HistoryMenuLimit)
            : Enumerable.Range(current + 1, Math.Max(0, entries.Count - current - 1)).Take(HistoryMenuLimit);
        foreach (var index in indexes)
        {
            var entry = entries[index];
            var offset = index - current;
            var label = HistoryLabel(entry);
            var item = new MenuItem { Header = label.Length > 70 ? label[..70] + "…" : label, ToolTip = entry.DisplayUrl,
                Style = (Style)FindResource("TabMenuItemStyle") };
            System.Windows.Automation.AutomationProperties.SetName(item, label);
            item.Click += (_, _) =>
            {
                if (closed || activeTab != tab || tab.BrowserClosing || tab.IsBurning) return;
                try { tab.Browser.GetMainFrame()?.ExecuteJavaScriptAsync($"history.go({offset})"); }
                catch (Exception error) when (error is ObjectDisposedException or InvalidOperationException) { }
            };
            menu.Items.Add(item);
        }
        if (menu.Items.Count == 0) return;
        menu.IsOpen = true;
    }

    private string HistoryLabel(NavigationEntry entry)
    {
        if (IsStartPage(entry.Url)) return "New tab";
        if (IsSettingsPage(entry.Url)) return "Settings";
        return string.IsNullOrWhiteSpace(entry.Title) ? entry.DisplayUrl : entry.Title.Trim();
    }
}
