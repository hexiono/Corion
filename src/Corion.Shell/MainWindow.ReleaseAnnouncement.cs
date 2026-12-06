using System.Windows;
using System.Windows.Threading;

namespace Corion.Shell;

public partial class MainWindow
{
    private DispatcherTimer? releaseAnnouncementTimer;
    private bool releaseAnnouncementRetired;

    internal bool ReleaseAnnouncementEditingBlocked => modsEditTab is not null || modsEdit is not null || modsEditBusy;
    internal bool IsNormalReleaseAnnouncementContext => !IsPrivateWindow && activeTab is { IsPrivate: false, IsBurning: false };
    internal bool CanOfferReleaseAnnouncement => IsNormalReleaseAnnouncementContext && !closed && IsLoaded && IsVisible &&
        IsActive && IsEnabled && WindowState != WindowState.Minimized && !clearingBrowsingData && !receivingTab &&
        !HasOpenToolbarFlyout && !ReleaseAnnouncementEditingBlocked &&
        activeTab is { InitializationComplete: true, IsLoading: false, IsTransferring: false, PendingAddress: null } tab &&
        tab.Browser is TabWebBrowser { IsBrowserInitialized: true, Visibility: Visibility.Visible } browser &&
        !browser.Presentation.IsWaiting && !IsBootstrapAddress(browser.Address) &&
        !OwnedWindows.Cast<Window>().Any(window => window.IsVisible);

    private void InitializeReleaseAnnouncement()
    {
        if (IsPrivateWindow) return;
        Loaded += ReleaseAnnouncementShellReady;
        Activated += ReleaseAnnouncementShellReady;
        Deactivated += ReleaseAnnouncementShellInactive;
        Closed += (_, _) =>
        {
            releaseAnnouncementRetired = true;
            releaseAnnouncementTimer?.Stop();
            Loaded -= ReleaseAnnouncementShellReady;
            Activated -= ReleaseAnnouncementShellReady;
            Deactivated -= ReleaseAnnouncementShellInactive;
        };
    }
    private void ReleaseAnnouncementShellReady(object? sender, EventArgs e) => QueueReleaseAnnouncement();
    private void ReleaseAnnouncementShellInactive(object? sender, EventArgs e) => releaseAnnouncementTimer?.Stop();

    internal void QueueReleaseAnnouncement()
    {
        if (releaseAnnouncementRetired || IsPrivateWindow || closed || !IsLoaded || !IsActive) return;
        if (releaseAnnouncementTimer is null)
        {
            releaseAnnouncementTimer = new DispatcherTimer(DispatcherPriority.ContextIdle, Dispatcher)
            { Interval = TimeSpan.FromMilliseconds(500) };
            releaseAnnouncementTimer.Tick += (_, _) =>
            {
                if (closed || releaseAnnouncementRetired) { releaseAnnouncementTimer.Stop(); return; }
                if (!CanOfferReleaseAnnouncement || !application.CanPresentReleaseAnnouncement) return;
                if (application.TryPresentReleaseAnnouncement(this))
                { releaseAnnouncementRetired = true; releaseAnnouncementTimer.Stop(); }
            };
        }
        releaseAnnouncementTimer.Start();
    }

    // Updates → What's new: the update log again, any time.
    private void ShowReleaseLog()
    {
        if (closed || clearingBrowsingData) return;
        CloseAllPopups();
        var summary = ReadCurrentReleaseSummary();
        if (!summary.IsAvailable) { OpenSettingsTab("updates"); return; }
        NewTags.MarkSeen(settings, "log");
        var window = new ReleaseAnnouncementWindow(this, summary);
        NativeToolAccessibility.Attach(window, window.ReleaseContent);
        window.ShowDialog();
        if (window.OpenUpdatesRequested && !closed) OpenReleaseAnnouncementUpdates();
    }

    internal void OpenReleaseAnnouncementUpdates() => OpenSettingsTab("updates");
}
