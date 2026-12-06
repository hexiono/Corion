using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Corion.Shell;

public partial class MainWindow
{
    private readonly HashSet<BrowserTab> selectedTabs = [];
    private BrowserTab? tabSelectionAnchor;
    private bool preserveTabSelection;

    private void InitializeTabSelection()
    {
        tabs.CollectionChanged += (_, _) =>
        {
            foreach (var missing in selectedTabs.Where(tab => !tabs.Contains(tab)).ToArray())
            { missing.IsMultiSelected = false; selectedTabs.Remove(missing); }
            if (tabSelectionAnchor is not null && !tabs.Contains(tabSelectionAnchor)) tabSelectionAnchor = null;
        };
    }

    private void SetSingleTabSelection(BrowserTab tab)
    {
        foreach (var previous in selectedTabs) previous.IsMultiSelected = false;
        selectedTabs.Clear();
        selectedTabs.Add(tab);
        tab.IsMultiSelected = true;
        tabSelectionAnchor = tab;
    }

    // Selection and the active renderer are separate: batch operations never
    // attach several HWNDs to one content host or navigate unselected tabs.
    private void SelectTabFromPointer(BrowserTab tab)
    {
        if (!CanUseWorkspaceTab(tab)) return;
        var modifiers = Keyboard.Modifiers;
        if ((modifiers & ModifierKeys.Shift) != 0 && tabSelectionAnchor is { } anchor &&
            tabs.Contains(anchor) && anchor.IsVertical == tab.IsVertical)
        {
            var ordered = tabs.Where(candidate => candidate.IsVertical == tab.IsVertical).ToArray();
            var first = Array.IndexOf(ordered, anchor);
            var last = Array.IndexOf(ordered, tab);
            if ((modifiers & ModifierKeys.Control) == 0)
            {
                foreach (var previous in selectedTabs) previous.IsMultiSelected = false;
                selectedTabs.Clear();
            }
            foreach (var candidate in ordered.Skip(Math.Min(first, last)).Take(Math.Abs(first - last) + 1))
                if (CanUseWorkspaceTab(candidate)) { selectedTabs.Add(candidate); candidate.IsMultiSelected = true; }
        }
        else if ((modifiers & ModifierKeys.Control) != 0)
        {
            if (!selectedTabs.Remove(tab)) selectedTabs.Add(tab);
            tab.IsMultiSelected = selectedTabs.Contains(tab);
            tabSelectionAnchor = tab;
        }
        else if (!selectedTabs.Contains(tab) || selectedTabs.Count < 2) SetSingleTabSelection(tab);
        preserveTabSelection = true;
        try { SelectTab(tab); }
        finally { preserveTabSelection = false; }
    }

    private BrowserTab[] TabActionTargets(BrowserTab tab)
    {
        if (!selectedTabs.Contains(tab)) SetSingleTabSelection(tab);
        return tabs.Where(candidate => selectedTabs.Contains(candidate) && CanUseWorkspaceTab(candidate)).ToArray();
    }

    private void SetTabsPinned(IEnumerable<BrowserTab> targets, bool pinned)
    {
        foreach (var tab in targets.ToArray()) if (CanUseWorkspaceTab(tab) && tab.IsPinned != pinned) TogglePinned(tab);
    }

    private void SetTabsMuted(IEnumerable<BrowserTab> targets, bool muted)
    {
        foreach (var tab in targets.ToArray()) if (CanUseWorkspaceTab(tab)) { tab.IsMuted = muted; ApplyMute(tab); }
    }

    private void CloseSelectedTabs()
    {
        var targets = tabs.Where(tab => selectedTabs.Contains(tab) && CanUseWorkspaceTab(tab)).ToArray();
        if (targets.Length == 0 && activeTab is { } active) targets = [active];
        foreach (var tab in targets) CloseTab(tab);
    }

    private async Task MoveTabsToNewWindowAsync(BrowserTab[] targets)
    {
        if (closed || clearingBrowsingData || targets.Length == 0) return;
        // A batch is validated before any move. Downloads remain with their
        // source tab; partial native transfers report their existing error path.
        if (targets.Any(tab => !CanUseWorkspaceTab(tab) || tab.Activity is null || tab.Activity.HasActiveDownloads))
        {
            CorionMessageBox.Show(this, "Wait for selected tabs and their downloads to finish before moving them.",
                "Move selected tabs", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var destination = application.CreateDetachedBrowserWindow(targets.All(tab => tab.IsPrivate));
        if (destination is null) return;
        var groups = targets.ToDictionary(tab => tab, tab => tab.Group);
        destination.receivingTab = false;
        try
        {
            foreach (var tab in targets)
            {
                if (closed || destination.closed || !CanUseWorkspaceTab(tab)) break;
                await TransferTabToWindowAsync(tab, new TabDropTarget(destination, null, 0));
                if (tabs.Contains(tab)) break;
            }
        }
        finally
        {
            if (!destination.closed && destination.tabs.Count == 0) destination.Close();
            else if (!destination.closed) FinishTransferredSelection(destination, targets, groups, targets[0]);
        }
    }

    private async Task TransferTabSelectionAsync(BrowserTab lead, TabDropTarget? mergeTarget = null,
        Point screenPoint = default, double gripX = 0, TabDragInput? input = null)
    {
        var batch = TabActionTargets(lead);
        var groups = batch.ToDictionary(tab => tab, tab => tab.Group);
        if (batch.Any(tab => tab != lead && (tab.Activity is null || tab.Activity.HasActiveDownloads)))
        {
            CorionMessageBox.Show(this, "A selected tab has an active download. Finish it before moving the selection.",
                "Corion", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (mergeTarget is not null && mergeTarget.Window.IsPrivateWindow && batch.Any(tab => !tab.IsPrivate)) return;
        await TransferTabToWindowAsync(lead, mergeTarget, screenPoint, gripX, input, detachedWindowPrivate: batch.All(tab => tab.IsPrivate));
        var destination = application.BrowserWindows.FirstOrDefault(window => window != this && window.tabs.Contains(lead));
        if (destination is null || destination.closed) return;
        // A native tear-out can discover its receiver after this method began.
        // Resolve the actual successor once the lead has been adopted there.
        var destinationAnchor = mergeTarget?.BeforeTab ?? destination.tabs.Skip(destination.tabs.IndexOf(lead) + 1)
            .FirstOrDefault(tab => !batch.Contains(tab) && tab.IsVertical == lead.IsVertical && tab.IsPinned == lead.IsPinned);
        foreach (var tab in batch.Where(tab => tab != lead))
        {
            if (closed || destination.closed || !CanUseWorkspaceTab(tab)) break;
            // Entries before the lead land before it; entries after it land
            // before the original destination anchor. Preserve one block and
            // the source order even when the middle tab initiated the drag.
            var before = Array.IndexOf(batch, tab) < Array.IndexOf(batch, lead) ? lead : destinationAnchor;
            await TransferTabToWindowAsync(tab, new TabDropTarget(destination, before, 0));
        }
        if (!destination.closed) FinishTransferredSelection(destination, batch, groups, lead);
    }

    private static void FinishTransferredSelection(MainWindow destination, BrowserTab[] order,
        Dictionary<BrowserTab, TabGroup?> originalGroups, BrowserTab preferredActive)
    {
        var moved = order.Where(destination.tabs.Contains).ToArray();
        var clonedGroups = new Dictionary<TabGroup, TabGroup>();
        foreach (var tab in moved)
            if (originalGroups[tab] is { } original && !tab.IsPinned)
            {
                if (!clonedGroups.TryGetValue(original, out var clone))
                    clonedGroups[original] = clone = new TabGroup(Guid.NewGuid().ToString("N"), original.Name, tab.IsPrivate);
                tab.Group = clone;
            }
        destination.RefreshTabGroupStrip();
        if (moved.Any(tab => tab.IsVertical)) destination.SetVerticalSidebarOpen(true);
        var active = moved.Contains(preferredActive) ? preferredActive : moved.FirstOrDefault();
        if (active is null) return;
        destination.SelectTab(active);
        foreach (var tab in moved) { destination.selectedTabs.Add(tab); tab.IsMultiSelected = true; }
        destination.SaveSessionSnapshot();
    }

    private void ReorderSelectedTabs(BrowserTab lead, int targetIndex)
    {
        var batch = tabs.Where(tab => selectedTabs.Contains(tab) && !tab.IsVertical &&
            tab.IsPinned == lead.IsPinned && CanUseWorkspaceTab(tab)).ToArray();
        if (batch.Length < 2) { tabs.Move(tabs.IndexOf(lead), targetIndex); return; }
        // Group membership is deliberately removed only for the tabs moved;
        // never split another group's header or mix pinned/non-pinned regions.
        foreach (var tab in batch) tab.Group = null;
        var originalLead = tabs.IndexOf(lead);
        // targetIndex is in the sequence with the lead removed. Recover its
        // original gap, then subtract every selected member before that gap.
        var fullGap = targetIndex + (targetIndex >= originalLead ? 1 : 0);
        var insertion = fullGap - batch.Count(tab => tabs.IndexOf(tab) < fullGap);
        var remaining = tabs.Where(tab => !batch.Contains(tab)).ToList();
        var pinnedCount = remaining.Count(tab => !tab.IsVertical && tab.IsPinned);
        var horizontalCount = remaining.Count(tab => !tab.IsVertical);
        insertion = Math.Clamp(insertion, lead.IsPinned ? 0 : pinnedCount, lead.IsPinned ? pinnedCount : horizontalCount);
        remaining.InsertRange(insertion, batch);
        for (var index = 0; index < remaining.Count; index++)
            if (tabs[index] != remaining[index]) tabs.Move(tabs.IndexOf(remaining[index]), index);
        RefreshTabGroupStrip();
    }
}
