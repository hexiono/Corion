using System.Windows;
using System.Windows.Threading;

namespace Corion.Shell;

public partial class MainWindow
{
    internal string RecoveryWindowId { get; } = Guid.NewGuid().ToString("N");
    private readonly Dictionary<string, string> recoveryGroupIds = new(StringComparer.Ordinal);
    private readonly Dictionary<BrowserTab, int> restoredSplitPositions = [];

    private void WakePresentedSplitCompanion(BrowserTab selected)
    {
        var companion = selected == splitLeft ? splitRight : selected == splitRight ? splitLeft : null;
        if (!isFullscreen && companion is { IsDormant: true } && CanUseWorkspaceTab(companion)) WakeTab(companion);
    }

    private void RestoreSavedTabState(BrowserTab tab, SavedTab saved)
    {
        if (saved.SplitPosition is 1 or 2) restoredSplitPositions[tab] = saved.SplitPosition;
    }

    private void RestoreSavedSplitView()
    {
        var left = restoredSplitPositions.FirstOrDefault(pair => pair.Value == 1 && tabs.Contains(pair.Key)).Key;
        var right = restoredSplitPositions.FirstOrDefault(pair => pair.Value == 2 && tabs.Contains(pair.Key)).Key;
        restoredSplitPositions.Clear();
        if (left is null || right is null || left == right) return;
        splitLeft = left;
        splitRight = right;
        // A retained split pair behind another selection remains dormant.
        if (activeTab == left || activeTab == right)
        {
            if (left.IsDormant) WakeTab(left);
            if (right.IsDormant) WakeTab(right);
        }
        RefreshWorkspaceViews();
    }

    internal IReadOnlyList<string> ReadLiveRecoverySessionIds()
    {
        Dispatcher.VerifyAccess();
        if (closed || IsPrivateWindow) return [];
        // Dormant headers and a session undergoing transfer still have owners.
        // Snapshot limits or a temporary export exclusion do not mean closure.
        return tabs.Where(tab => !tab.IsPrivate && !tab.IsBurning && tab.BurnError is null && !tab.Session.IsDisposed)
            .Select(tab => tab.Session.SessionId).ToArray();
    }

    /// <summary>Set when the user closes the window's last tab: they closed everything, so nothing is reopened.</summary>
    private bool closedAllTabs;

    internal RecoveryWindowSnapshot ExportRecoveryWindow(int order)
    {
        if (closedAllTabs) return new(RecoveryWindowId, order, []);
        var titles = tabs.ToDictionary(tab => tab.Session.SessionId, tab => tab.Title, StringComparer.Ordinal);
        return new(RecoveryWindowId, order, ExportSessionTabs().Take(SessionSnapshotStore.MaximumTabs)
            .Where(saved => SessionSnapshotStore.TryNormalizeAddress(saved.Address, out _))
            .Select(saved => new RecoveryTabSnapshot(saved.SessionId, saved,
                titles.GetValueOrDefault(saved.SessionId, ""))).ToArray());
    }

    internal async Task<RecoveryResult> RestoreRecoveryWindowAsync(RecoveryWindowSnapshot snapshot,
        IReadOnlySet<string> eligibleEntryIds, IProgress<RecoveryProgress>? progress, CancellationToken token, bool preserveStartupIdentity = false)
    {
        Dispatcher.VerifyAccess();
        if (IsPrivateWindow) throw new InvalidOperationException("Recovery requires a normal window.");
        var entries = snapshot.Tabs.Where(entry => eligibleEntryIds.Contains(entry.EntryId)).ToArray();
        var failed = new List<string>();
        var skipped = new List<string>();
        var cancelled = new List<string>();
        var issues = new List<RecoveryEntryIssue>();
        var restored = 0;
        BrowserTab? selection = null;
        BrowserTab? first = null;
        BeginReceivingTab(true);
        try
        {
            for (var index = 0; index < entries.Length; index++)
            {
                var entry = entries[index];
                string? acceptedEntryId = null;
                string? acceptedSessionId = null;
                if (token.IsCancellationRequested || closed || clearingBrowsingData || application.IsClearingBrowsingData)
                { cancelled.AddRange(entries.Skip(index).Select(remaining => remaining.EntryId)); break; }
                if (entry.Problem is not null || !SessionSnapshotStore.TryNormalizeAddress(entry.Tab.Address, out var address))
                {
                    skipped.Add(entry.EntryId);
                    issues.Add(new(entry.EntryId, entry.Problem ?? "This destination is incompatible with recovery."));
                }
                else
                {
                    BrowserTab? created = null;
                    try
                    {
                        var saved = entry.Tab;
                        // New ownership IDs use the latest retained normal CEF
                        // context. Recovery never rolls cookies or storage back.
                        var tab = AddTab(address, select: false, sessionId: preserveStartupIdentity ? saved.SessionId : null, pinned: saved.IsPinned, keepAwake: saved.KeepAwake,
                            isVertical: saved.IsVertical, dormant: true);
                        if (tab is null) throw new InvalidOperationException("The tab could not be created.");
                        created = tab;
                        tab.Title = string.IsNullOrWhiteSpace(entry.Title) ? "Recovered tab" : entry.Title;
                        RestoreSavedTabState(tab, saved);
                        if (preserveStartupIdentity) RestoreTabGroup(tab, saved);
                        else if (saved.GroupId is not null)
                        {
                            var key = snapshot.WindowId + ":" + saved.GroupId;
                            if (!recoveryGroupIds.TryGetValue(key, out var groupId))
                                recoveryGroupIds.Add(key, groupId = Guid.NewGuid().ToString("N"));
                            RestoreTabGroup(tab, saved with { GroupId = groupId });
                        }
                        first ??= tab;
                        if (saved.IsSelected) selection = tab;
                        restored++;
                        acceptedEntryId = entry.EntryId;
                        acceptedSessionId = tab.Session.SessionId;
                    }
                    catch (Exception error) when (SessionSnapshotStore.IsStorageError(error) || error is InvalidOperationException)
                    {
                        if (created is not null && tabs.Contains(created))
                        {
                            first ??= created;
                            restored++; acceptedEntryId = entry.EntryId;
                            acceptedSessionId = created.Session.SessionId;
                            issues.Add(new(entry.EntryId, "The tab opened, but its saved layout could not be fully applied. " + error.Message));
                        }
                        else { failed.Add(entry.EntryId); issues.Add(new(entry.EntryId, error.Message)); }
                    }
                }
                progress?.Report(new(index + 1, entries.Length, $"Prepared {index + 1} of {entries.Length} tabs", acceptedEntryId, acceptedSessionId));
                // Headers arrive in small batches. Only the selected view is
                // awakened; the remaining entries keep their dormant headers.
                if ((index + 1) % 8 == 0) await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.Background);
            }
            if (!closed && !application.IsClearingBrowsingData)
            {
                RefreshTabGroupStrip();
                if (tabs.Any(tab => tab.IsVertical)) SetVerticalSidebarOpen(true);
                if ((selection ?? first) is { } selected) SelectTab(selected);
                RestoreSavedSplitView();
            }
        }
        finally { BeginReceivingTab(false); }
        return new(restored, failed, skipped, cancelled, issues);
    }

    internal void EnsureRecoveryStartTab()
    {
        if (!closed && tabs.Count == 0) AddTab();
        BeginReceivingTab(false);
    }

    internal void OpenRecoveryWindow() => application.ShowRecovery(this, startup: false);
}
