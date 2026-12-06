namespace Corion.Shell;

public partial class MainWindow
{
    private void RememberClosedTab(BrowserTab tab)
    {
        if (tab.IsPrivate || tab.IsBurning || tab.IsTransferring || tab.BurnError is not null || IsReaderPage(tab.Address)) return;
        var address = RecoveryAddress(tab);
        if (SiteZoomStore.SiteKey(address) is null && !IsStartPage(address) && !IsSettingsPage(address)) return;
        services.ClosedTabs.Record(new(tab.Session.SessionId, address, tab.Title, tab.IsPinned,
            tab.KeepAwake, tab.IsMuted, tab.Group?.Name));
    }

    private static string RecoveryAddress(BrowserTab tab) => tab.FailedAddress ?? tab.PendingAddress ?? tab.Address;

    private void ReopenClosedTab()
    {
        if (closed || clearingBrowsingData || IsPrivateWindow || services.ClosedTabs.Peek() is not { } saved) return;
        if (isFullscreen) ChangeFullscreen(false);
        var tab = AddTab(saved.Address, pinned: saved.Pinned, keepAwake: saved.KeepAwake);
        if (tab is null) return;
        services.ClosedTabs.Remove(saved);
        tab.Title = saved.Title;
        tab.IsMuted = saved.Muted;
        if (!saved.Pinned && saved.GroupName is { } name)
            tab.Group = tabs.Where(entry => !entry.IsPrivate).Select(entry => entry.Group)
                .FirstOrDefault(group => group is not null && group.Name == name) ?? new TabGroup(Guid.NewGuid().ToString("N"), name, false);
        if (tab.Group is { } group) group.IsCollapsed = false;
        ApplyMute(tab);
        RefreshTabGroupStrip();
        SaveSessionSnapshot();
    }
}
