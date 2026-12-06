using System.Windows.Threading;

namespace Corion.Shell;

public partial class MainWindow
{
    private DispatcherOperation? defaultSpeedMaintenance;
    private bool defaultSpeedMaintenanceQueued;

    private void QueueDefaultSpeedMaintenance()
    {
        if (closed || closingNativeViews || defaultSpeedMaintenanceQueued) return;
        if (activeTab?.Browser is not TabWebBrowser activeView || activeView.Presentation.IsWaiting) return;
        if (IsPrivateWindow || activeTab?.IsPrivate == true) { StartBrowserUpdates(); return; }
        defaultSpeedMaintenanceQueued = true;
        // Let the selected document paint before optional indexing, icon decode and update work.
        defaultSpeedMaintenance = Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(async () =>
        {
            defaultSpeedMaintenance = null;
            if (closed || closingNativeViews) return;
            if (activeTab?.Browser is not TabWebBrowser selectedView || selectedView.Presentation.IsWaiting)
            { defaultSpeedMaintenanceQueued = false; return; }
            StartBrowserUpdates();
            if (IsPrivateWindow || activeTab?.IsPrivate == true) { defaultSpeedMaintenanceQueued = false; return; }
            services.StartOptionalMaintenance();
            try
            {
                await PrimeVisibleFaviconsAsync();
                if (!closed) await RefreshWatchScheduleAsync();
            }
            catch (Exception error) { CrashLog.Write("Deferred browser maintenance", error); }
        }));
    }

    private void DisposeDefaultSpeedMaintenance()
    {
        defaultSpeedMaintenance?.Abort();
        defaultSpeedMaintenance = null;
    }
}
