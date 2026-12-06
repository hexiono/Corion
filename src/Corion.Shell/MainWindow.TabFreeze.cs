using System.Windows.Threading;

namespace Corion.Shell;

// 5.0-Chromium lean (plan phase 5): background tabs that have been idle for a while are
// frozen through Chromium's page lifecycle (Page.setWebLifecycleState, see TabWebBrowser.SetFrozen).
// A frozen page keeps everything in memory (scroll, forms, state) but runs no timers or scripts,
// so it uses no CPU. It is resumed the moment it is shown again. Nothing visible changes.
// Never frozen: the shown tab(s), pinned, Keep Awake, private, playing audio/media,
// downloading, floating video, or a tab that is loading. CORION_TAB_FREEZE=off disables it.
public partial class MainWindow
{
    // CORION_TAB_FREEZE_SECONDS shortens the wait for tests.
    private static readonly TimeSpan FreezeAfter =
        int.TryParse(Environment.GetEnvironmentVariable("CORION_TAB_FREEZE_SECONDS"), out var seconds) && seconds > 0
            ? TimeSpan.FromSeconds(seconds) : TimeSpan.FromMinutes(10);
    private DispatcherTimer? freezeTimer;

    private static bool TabFreezeEnabled =>
        !string.Equals(Environment.GetEnvironmentVariable("CORION_TAB_FREEZE"), "off", StringComparison.OrdinalIgnoreCase);

    private void StartTabFreezeTimer()
    {
        if (!TabFreezeEnabled || freezeTimer is not null) return;
        freezeTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
            { Interval = FreezeAfter < TimeSpan.FromMinutes(1) ? TimeSpan.FromSeconds(5) : TimeSpan.FromMinutes(1) };
        freezeTimer.Tick += (_, _) => FreezeIdleTabs();
        freezeTimer.Start();
        Closed += (_, _) => freezeTimer?.Stop();
    }

    private void FreezeIdleTabs()
    {
        if (closed || clearingBrowsingData) return;
        foreach (var tab in tabs.ToArray())
        {
            if (tab.Browser is not TabWebBrowser view || view.IsFrozen || !view.IsBrowserInitialized || view.IsDisposed || view.IsLoading) continue;
            if (tab == activeTab || IsSplitTab(tab) && IsTabPresented(tab) || view.IsWorkspacePresented || tab.IsDormant || tab.BrowserClosing ||
                tab.IsBurning || tab.IsTransferring || tab.BurnError is not null || tab.IsPinned || tab.KeepAwake || tab.IsFloatingMedia ||
                tab.IsPrivate || tab.IsAudioPlaying || tab.Activity is null || tab.Activity.HasActiveDownloads ||
                tab.Activity.HasAudioOrMediaActivity || DateTime.UtcNow - tab.LastActivatedUtc < FreezeAfter) continue;
            view.SetFrozen(true);
        }
    }
}
