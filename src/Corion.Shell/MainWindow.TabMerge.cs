using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

namespace Corion.Shell;

public partial class MainWindow
{
    // The anchor survives other tab insertions/removals during native closure.
    private sealed record TabDropTarget(MainWindow Window, BrowserTab? BeforeTab, double MarkerX);

    private bool CanReceiveTab(BrowserTab tab) => !closed && !clearingBrowsingData &&
        !application.IsClearingBrowsingData && !receivingTab && !closeAfterPurge &&
        !tabs.Any(candidate => candidate != tab && (candidate.IsBurning || candidate.IsTransferring)) &&
        !isFullscreen && IsVisible && WindowState != WindowState.Minimized &&
        (!IsPrivateWindow || tab.IsPrivate);

    private TabDropTarget? FindTabDropTarget(BrowserTab tab, Point screenPoint, bool allowPrivateReceiver = true)
    {
        var hit = NativeWindowBounds.WindowUnderPointer(screenPoint, new WindowInteropHelper(this).Handle);
        var target = application.BrowserWindows.FirstOrDefault(window => window != this && (allowPrivateReceiver || !window.IsPrivateWindow) &&
            new WindowInteropHelper(window).Handle == hit && window.CanReceiveTab(tab));
        return target?.DescribeTabDrop(tab, screenPoint);
    }

    private TabDropTarget? DescribeTabDrop(BrowserTab tab, Point screenPoint)
    {
        if (TabStripLayout.ActualWidth <= 0 || TabStripLayout.ActualHeight <= 0) return null;
        var point = TabStripLayout.PointFromScreen(screenPoint);
        // Caption buttons, tab-search, private label and the web viewport are not drop targets.
        if (point.X < 0 || point.X >= TabStripLayout.ActualWidth ||
            point.Y < 0 || point.Y >= TabStripLayout.ActualHeight) return null;
        var entries = new List<(BrowserTab First, BrowserTab Last, double Left, double Right)>();
        var groups = new HashSet<TabGroup>();
        foreach (var candidate in tabs.Where(candidate => candidate != draggedTab && !candidate.IsVertical && candidate.IsPinned == tab.IsPinned &&
            (draggedTab?.Group is null || selectedTabs.Count > 1 || candidate.Group == draggedTab.Group)))
        {
            var first = candidate;
            var last = candidate;
            object headerEntry = candidate;
            if (candidate.Group is { } group && !candidate.IsPinned)
            {
                if (!groups.Add(group)) continue;
                var members = tabs.Where(member => member.Group == group).ToArray();
                first = members[0]; last = members[^1]; headerEntry = group;
            }
            if (TabHeaders.ItemContainerGenerator.ContainerFromItem(headerEntry) is not FrameworkElement header) continue;
            var left = header.TranslatePoint(new Point(), TabStripLayout).X;
            var right = left + header.ActualWidth;
            if (TabHeaders.ItemContainerGenerator.ContainerFromItem(last) is FrameworkElement lastHeader)
                right = Math.Max(right, lastHeader.TranslatePoint(new Point(), TabStripLayout).X + lastHeader.ActualWidth);
            entries.Add((first, last, left, right));
        }
        foreach (var entry in entries)
            if (point.X < (entry.Left + entry.Right) / 2)
                return new(this, entry.First, Math.Clamp(entry.Left, 1, Math.Max(1, TabStripLayout.ActualWidth - 2)));
        var before = tab.IsPinned ? tabs.FirstOrDefault(candidate => !candidate.IsPinned && !candidate.IsVertical) : null;
        var marker = entries.Count == 0 ? 1 : entries[^1].Right;
        if (entries.Count == 0 && before is not null &&
            TabHeaders.ItemContainerGenerator.ContainerFromItem(before) is FrameworkElement nextHeader)
            marker = nextHeader.TranslatePoint(new Point(), TabStripLayout).X;
        return new(this, before, Math.Clamp(marker, 1, Math.Max(1, TabStripLayout.ActualWidth - 2)));
    }

    private void ShowTabDropMarker(TabDropTarget target)
    {
        Canvas.SetLeft(TabMergeMarker, target.MarkerX);
        TabMergeMarker.Visibility = Visibility.Visible;
    }

    private void HideTabDropMarker() => TabMergeMarker.Visibility = Visibility.Collapsed;

    private int TransferredTabIndex(BrowserTab tab, BrowserTab? before)
    {
        // The anchor could have been regrouped while native closure was pending.
        // Never split another window-owned group during an incoming insertion.
        if (before?.Group is { } group && !before.IsPinned)
            before = tabs.FirstOrDefault(candidate => candidate.Group == group);
        var pinnedCount = tabs.Count(candidate => candidate.IsPinned && !candidate.IsVertical);
        var normalCount = tabs.Count(candidate => !candidate.IsVertical);
        var index = before is null || !tabs.Contains(before) ? normalCount : tabs.IndexOf(before);
        return tab.IsPinned ? Math.Clamp(index, 0, pinnedCount) : Math.Clamp(index, pinnedCount, normalCount);
    }
}
