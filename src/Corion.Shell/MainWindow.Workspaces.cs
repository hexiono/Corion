using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Corion.Shell;

public partial class MainWindow
{
    private WorkspacesWindow? workspacesWindow;
    private WorkspaceStore? workspaceStore;
    private readonly CancellationTokenSource workspaceLifetime = new();
    private bool workspaceRestoreRunning;
    internal bool CanAccessSavedWorkspaces => !closed && !clearingBrowsingData && !application.IsClearingBrowsingData &&
        !IsPrivateWindow && activeTab is not { IsPrivate: true };

    internal void OpenWorkspaces()
    {
        if (!CanAccessSavedWorkspaces) return;
        CloseAllPopups();
        if (workspacesWindow is null)
        {
            workspacesWindow = new WorkspacesWindow(this, workspaceStore ??= new WorkspaceStore());
            workspacesWindow.Closed += (_, _) => workspacesWindow = null;
            workspacesWindow.Show();
        }
        else
        {
            if (workspacesWindow.WindowState == WindowState.Minimized) workspacesWindow.WindowState = WindowState.Normal;
            workspacesWindow.Activate();
        }
    }

    internal void RefreshWorkspacePrivacy()
    {
        if (!CanAccessSavedWorkspaces) workspacesWindow?.Close();
    }

    private void DisposeWorkspaces()
    {
        workspaceLifetime.Cancel();
        workspacesWindow?.Close();
        workspaceLifetime.Dispose();
    }

    internal (SavedWorkspace Workspace, string Exclusions) CaptureNamedWorkspace(string name)
    {
        Dispatcher.VerifyAccess();
        if (!CanAccessSavedWorkspaces) throw new InvalidOperationException("Workspaces are available from normal browsing only.");
        var captured = new List<WorkspaceTab>();
        var indices = new Dictionary<BrowserTab, int>();
        var excluded = 0;
        foreach (var tab in tabs)
        {
            // Do not consult even titles or addresses of private tabs.
            if (tab.IsPrivate || !CanUseWorkspaceTab(tab) || captured.Count >= WorkspaceStore.MaximumTabs)
            { excluded++; continue; }
            if (!WorkspaceStore.TryNormalizeAddress(RecoveryAddress(tab), out var address)) { excluded++; continue; }
            indices[tab] = captured.Count;
            var group = tab.IsPinned || tab.IsVertical ? null : tab.Group;
            var title = new string(tab.Title.Where(character => !char.IsControl(character)).Take(512).ToArray());
            captured.Add(new WorkspaceTab(address, title, tab.IsPinned, tab.IsVertical, group?.Id, group?.Name, group?.IsCollapsed ?? false));
        }
        var activeIndex = activeTab is { } active && indices.TryGetValue(active, out var index) ? index : 0;
        int? left = splitLeft is { } l && indices.TryGetValue(l, out var li) ? li : null;
        int? right = splitRight is { } r && indices.TryGetValue(r, out var ri) ? ri : null;
        if (left is null || right is null) left = right = null;
        var firstWidth = BrowserHost.ColumnDefinitions[0].ActualWidth;
        var lastWidth = BrowserHost.ColumnDefinitions[2].ActualWidth;
        var ratio = firstWidth + lastWidth > 0 && lastWidth > 0 ? firstWidth / (firstWidth + lastWidth) : .5;
        var workspace = WorkspaceStore.Validate(new SavedWorkspace(Guid.NewGuid().ToString("N"), name, DateTimeOffset.UtcNow,
            captured.AsReadOnly(), activeIndex, left, right, Math.Clamp(ratio, .1, .9), verticalSidebarOpen));
        return (workspace, excluded == 0 ? "All eligible website tabs were captured." :
            $"Excluded {excluded} private, local, authentication, unavailable or excess tabs. Saved {captured.Count} website tabs.");
    }

    internal async Task<string> RestoreNamedWorkspaceAsync(SavedWorkspace saved, bool newWindow, CancellationToken cancellationToken)
    {
        Dispatcher.VerifyAccess();
        if (!CanAccessSavedWorkspaces) throw new InvalidOperationException("Workspaces are available from normal browsing only.");
        if (workspaceRestoreRunning) throw new InvalidOperationException("A workspace is already opening.");
        var workspace = WorkspaceStore.Validate(saved);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, workspaceLifetime.Token);
        workspaceRestoreRunning = true;
        MainWindow? target = null;
        var restored = new Dictionary<int, BrowserTab>();
        var groups = new Dictionary<string, TabGroup>(StringComparer.Ordinal);
        var failures = 0;
        var cancelled = false;
        try
        {
            target = newWindow ? application.CreateDetachedBrowserWindow(isPrivate: false) : this;
            if (target is null) throw new InvalidOperationException("A normal browser window could not be created.");
            target.receivingTab = false;
            for (var i = 0; i < workspace.Tabs.Count; i++)
            {
                if (linked.IsCancellationRequested || !CanAccessSavedWorkspaces || !target.CanAccessSavedWorkspaces)
                { cancelled = true; break; }
                var tab = workspace.Tabs[i];
                BrowserTab? opened = null;
                try
                {
                    // Dormant headers keep bulk restores from launching 100 renderers at once.
                    opened = target.AddTab(tab.Address, select: false, isPrivate: false, pinned: tab.IsPinned,
                        isVertical: tab.IsVertical, dormant: true);
                    if (opened is null) throw new InvalidOperationException("The profile could not create a tab.");
                    restored[i] = opened;
                    opened.Title = tab.Title;
                    if (tab.GroupKey is { } key)
                    {
                        if (!groups.TryGetValue(key, out var group))
                            groups[key] = group = new TabGroup(Guid.NewGuid().ToString("N"), tab.GroupName!, false) { IsCollapsed = tab.GroupCollapsed };
                        opened.Group = group;
                    }
                }
                catch (Exception error)
                {
                    if (opened is not null && target.tabs.Contains(opened)) restored[i] = opened;
                    failures++; CrashLog.Write("Workspace tab could not fully restore", error);
                }
                if ((i + 1) % 5 == 0) await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.Background);
            }
            if (!target.closed && !target.clearingBrowsingData && restored.Count > 0)
            {
                target.RefreshTabGroupStrip();
                // Additive opening retains the user's current viewport, split and sidebar.
                if (newWindow && target.CanAccessSavedWorkspaces)
                {
                    target.SetVerticalSidebarOpen(workspace.VerticalSidebarOpen);
                    var active = restored.GetValueOrDefault(workspace.ActiveIndex) ?? restored.First().Value;
                    target.SelectTab(active);
                    if (workspace.SplitLeft is { } left && workspace.SplitRight is { } right &&
                        restored.TryGetValue(left, out var leftTab) && restored.TryGetValue(right, out var rightTab))
                    {
                        target.splitLeft = leftTab; target.splitRight = rightTab;
                        var visibleSplit = active == leftTab || active == rightTab;
                        if (visibleSplit && leftTab.IsDormant) target.WakeTab(leftTab);
                        if (visibleSplit && rightTab.IsDormant) target.WakeTab(rightTab);
                        target.BrowserHost.ColumnDefinitions[0].Width = new GridLength(workspace.SplitRatio, GridUnitType.Star);
                        target.BrowserHost.ColumnDefinitions[2].Width = new GridLength(1 - workspace.SplitRatio, GridUnitType.Star);
                        target.RefreshWorkspaceViews();
                        foreach (var entry in new[] { leftTab, rightTab })
                            if (visibleSplit && entry.Browser is TabWebBrowser { Presentation.IsWaiting: true }) _ = target.TryRevealBrowserAsync(entry, entry.Browser);
                    }
                    // SelectTab expands a group for visibility. Preserve the saved arrangement afterwards.
                    foreach (var group in groups) group.Value.IsCollapsed = workspace.Tabs.First(tab => tab.GroupKey == group.Key).GroupCollapsed;
                    target.RefreshTabGroupStrip();
                }
                else if (target.activeTab is null && target.CanAccessSavedWorkspaces) target.SelectTab(restored.First().Value);
                target.SaveSessionSnapshot();
            }
            return $"Added {restored.Count} of {workspace.Tabs.Count} tabs" + (cancelled ? " before cancellation." : ".") +
                (failures > 0 ? $" {failures} tabs could not restore fully." : "") +
                (newWindow ? " Saved window arrangement restored where available." : " Existing selection and split retained; saved split is available through Open in new window.");
        }
        finally
        {
            workspaceRestoreRunning = false;
            if (newWindow && target is { closed: false } && target.tabs.Count == 0) target.Close();
        }
    }
}

