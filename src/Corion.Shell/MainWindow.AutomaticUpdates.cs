using System.Windows.Threading;

namespace Corion.Shell;

public partial class MainWindow
{
    private static AutomaticUpdateBackend? automaticUpdateBackend;
    private static AutomaticUpdateCoordinator? automaticUpdateCoordinator;
    private AutomaticUpdatesWindow? automaticUpdatesWindow;
    private static CancellationTokenSource? automaticUpdatesLifetime;
    private static DispatcherTimer? automaticUpdatesTimer;
    private static int automaticUpdatesOwners;
    private bool automaticUpdatesRegistered;
    internal void StartBrowserUpdates()
    {
        if(automaticUpdatesRegistered) return;
        automaticUpdatesRegistered=true;
        automaticUpdatesOwners++;
        // Tester editions: one quiet updater check per browser start; its window only
        // appears when a newer signed build is published.
        if(AppEdition.IsSeparate && !updaterBackgroundCheckStarted && ProfilePaths.IsDefault)
        { updaterBackgroundCheckStarted=true; LaunchUpdater(background: true); }
        if(automaticUpdateBackend is not null) return;
        automaticUpdatesLifetime=new CancellationTokenSource();
        automaticUpdateBackend=new AutomaticUpdateBackend(AutomaticUpdateDeployment.Configuration,
            typeof(MainWindow).Assembly.GetName().Version ?? new Version(4,0,0),AppContext.BaseDirectory,ProfilePaths.LaunchArgument);
        automaticUpdateCoordinator=new AutomaticUpdateCoordinator(automaticUpdateBackend);
        automaticUpdatesTimer=new DispatcherTimer { Interval=TimeSpan.FromHours(6) };
        automaticUpdatesTimer.Tick+=AutomaticUpdatesTick; automaticUpdatesTimer.Start();
        AutomaticUpdatesTick(null,EventArgs.Empty);
    }
    private static async void AutomaticUpdatesTick(object? sender,EventArgs e)
    {
        if(automaticUpdateBackend is not {Configured:true} || !automaticUpdateBackend.Preferences.Automatic || automaticUpdateCoordinator is null || automaticUpdatesLifetime is null) return;
        if(automaticUpdateCoordinator.State is AutomaticUpdateState.Ready or AutomaticUpdateState.Restarting) return;
        await automaticUpdateCoordinator.CheckAsync(automaticUpdatesLifetime.Token,automatic:true);
    }
    private static bool updaterBackgroundCheckStarted;
    // CorionUpdater.exe ships next to an installed Corion; dev builds fall back to the window.
    private static string UpdaterPath => System.IO.Path.Combine(AppContext.BaseDirectory, "CorionUpdater.exe");
    private static bool LaunchUpdater(bool background)
    {
        if (!System.IO.File.Exists(UpdaterPath) || !System.IO.File.Exists(System.IO.Path.Combine(AppContext.BaseDirectory, "install-state.ini"))) return false;
        try
        {
            var info = new System.Diagnostics.ProcessStartInfo(UpdaterPath) { UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory };
            if (background) info.ArgumentList.Add("--background");
            using var _ = System.Diagnostics.Process.Start(info);
            return true;
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or System.IO.IOException or InvalidOperationException)
        { CrashLog.Write("Corion Updater could not be started", error); return false; }
    }
    internal void OpenBrowserUpdates()
    {
        if (LaunchUpdater(background: false)) return;
        StartBrowserUpdates();
        if(automaticUpdatesWindow is not null) { automaticUpdatesWindow.Show(); automaticUpdatesWindow.Activate(); return; }
        automaticUpdatesWindow=new AutomaticUpdatesWindow(this,automaticUpdateBackend!,automaticUpdateCoordinator!,automaticUpdatesLifetime!.Token);
        automaticUpdatesWindow.Closed+=(_,_)=>automaticUpdatesWindow=null; automaticUpdatesWindow.Show();
    }
    internal void DisposeBrowserUpdates()
    {
        automaticUpdatesWindow?.Close();
        if(!automaticUpdatesRegistered) return;
        automaticUpdatesRegistered=false;
        if(--automaticUpdatesOwners>0) return;
        automaticUpdatesTimer?.Stop();
        if(automaticUpdatesTimer is not null) automaticUpdatesTimer.Tick-=AutomaticUpdatesTick;
        automaticUpdatesTimer=null;
        automaticUpdatesLifetime?.Cancel(); automaticUpdateBackend?.Dispose();
        automaticUpdateBackend=null;
    }
}

