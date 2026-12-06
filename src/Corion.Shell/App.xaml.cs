using System.IO;
using System.Windows;
using System.Windows.Threading;
using CefSharp;
using CefSharp.Wpf.HwndHost;

namespace Corion.Shell;

public partial class App : Application
{
    private bool cefInitialized;
    private bool exiting;
    private int fatalErrorReported;
    private IBrowserProcessHandler? browserProcessHandler;
    private ProfileProcessRegistry? profileRegistration;
    private ElasticMemoryCap? elasticMemoryCap;
    private static Mutex? profileOwner; // held until the process exits (see OnStartup)

    public App()
    {
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        StartupTrace.Mark("OnStartup");
        var taskbarOnly = e.Args.Contains("--corion-task=refresh-taskbar", StringComparer.Ordinal);
        try
        {
            // Selection must precede crash logging, static snapshots, settings and CEF.
            var effectiveArguments = WindowsNotificationAdapter.InitialArguments(e.Args);
            if (!taskbarOnly)
            {
                if (ProfileGate.Resolve(effectiveArguments, this) is not { } chosen) { Shutdown(0); return; }
                effectiveArguments = chosen;
            }
            ProfilePaths.NameDefault = ProfileRules.Startup != ProfileRules.Default;
            ProfilePaths.Configure(effectiveArguments);
            StartupTrace.Mark("  profile paths");
            BrowserSetupState.CaptureEligibility(ProfilePaths.DataDirectory);
            StartupTrace.Mark("  setup eligibility");
            var dataDirectory = ProfilePaths.DataDirectory;
            CrashLog.Write("Startup started", details: $"Application directory: {AppContext.BaseDirectory}; profile: {ProfilePaths.CurrentDisplayName}");
            StartupTrace.Mark("  crash log");
            if (!ProfilePaths.IsDefault) profileRegistration = new ProfileProcessRegistry();
            StartupTrace.Mark("  profile registry");
            TaskbarJumpList.SetAppIdentity();
            StartupTrace.Mark("  app identity");
            // 5.0-Chromium lean (25 Nov 2026): draw the WPF chrome without the GPU by
            // default, so no Direct3D driver loads in the main process (about -110 MB owned; pages
            // still use Chromium's GPU process). CORION_WPF_RENDER=gpu restores 4.35's GPU drawing.
            if (!string.Equals(Environment.GetEnvironmentVariable("CORION_WPF_RENDER"), "gpu", StringComparison.OrdinalIgnoreCase))
                System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
            base.OnStartup(e);
            StartupTrace.Mark("  base.OnStartup");
            var startPage = Path.Combine(AppContext.BaseDirectory, "Pages", "start.html");
            if (!File.Exists(startPage))
                throw new FileNotFoundException("Corion's start page is missing. Rebuild the application.", startPage);
            var privatePage = Path.Combine(AppContext.BaseDirectory, "Pages", "private.html");
            if (!File.Exists(privatePage))
                throw new FileNotFoundException("Corion's private start page is missing. Rebuild the application.", privatePage);
            var settingsPage = Path.Combine(AppContext.BaseDirectory, "Pages", "settings.html");
            if (!File.Exists(settingsPage))
                throw new FileNotFoundException("Corion's settings page is missing. Rebuild the application.", settingsPage);
            Directory.CreateDirectory(dataDirectory);
            if (taskbarOnly)
            {
                // Shortcut creation/repair can publish the persisted menu while
                // Corion is closed, without CEF or a visible browser window.
                Taskbar = new TaskbarJumpList(this, new TaskbarStore(), new SettingsStore());
                Taskbar.Start();
                CrashLog.Write("Taskbar-only registration completed", details: Taskbar.LastError);
                Shutdown(Taskbar.LastError is null ? 0 : 1);
                return;
            }
            StartupTrace.Mark("before running-build check");
            if (FindOtherRunningBuild() is string runningBuild)
            {
                CrashLog.Write("Launch deferred: another Corion build is running", details: runningBuild);
                CorionMessageBox.Show("Corion is already running from another build.\n\n" +
                    "Close all existing Corion windows, then open this version again.\n\n" +
                    "Running build: " + runningBuild, "Corion already running", MessageBoxButton.OK, MessageBoxImage.Information);
                Shutdown(0);
                return;
            }
            if (!ProfileGate.Unlock(this)) { Shutdown(0); return; }
            // The application owns shutdown; disable the control's separate exit hook.
            CefSharpSettings.ShutdownOnExit = false;
            Cef.EnableWaitForBrowsersToClose();
            using var settings = new CefSettings
            {
                RootCachePath = Path.Combine(dataDirectory, "CEF"),
                CachePath = Path.Combine(dataDirectory, "CEF", "Default"),
                // Pages that set no background of their own must render on white,
                // as in every other browser. A dark value here made plain HTML
                // and text files black-on-dark (QA COR-011).
                BackgroundColor = Cef.ColorSetARGB(255, 255, 255, 255),
                LogFile = Path.Combine(dataDirectory, "cef.log"),
                LogSeverity = LogSeverity.Warning
            };
            settings.RegisterScheme(new CefCustomScheme
            {
                SchemeName = AmbientBackgroundResources.Scheme, IsStandard = true, IsSecure = true,
                IsCorsEnabled = true, IsFetchEnabled = true
            });
            // Toast activation payloads arrive through COM, so they are absent
            // from the original process command line. Preserve their validated
            // receipt switches when CEF forwards a launch to the live owner.
            var notificationLaunch = BrowserLaunchRequest.Parse(effectiveArguments);
            if (notificationLaunch.Action == BrowserLaunchAction.Notification)
            {
                settings.CefCommandLineArgs["corion-notice"] = notificationLaunch.DestinationId!;
                settings.CefCommandLineArgs["corion-notice-action"] = notificationLaunch.NoticeAction!;
                if (notificationLaunch.ProfileId is not null) settings.CefCommandLineArgs["corion-profile"] = notificationLaunch.ProfileId;
            }

            // A plain launch that the start-up choice sent here must still say so when CEF hands it to a running Corion.
            if (ProfileGate.ChoseForUser) settings.CefCommandLineArgs["corion-profile"] = ProfilePaths.CurrentId!;

            // Native helper (native\helper\corion_helper.c): GPU, storage and every other helper process run
            // without .NET; page processes still load CefSharp's .NET side so every Corion feature works.
            // Measured 26 Nov 2026, Reddit owned 607 -> 559 MB. CORION_NATIVE_HELPER=0 uses CefSharp's helper.
            var nativeHelper = Path.Combine(AppContext.BaseDirectory, "CorionHelper.exe");
            if (Environment.GetEnvironmentVariable("CORION_NATIVE_HELPER") != "0" && File.Exists(nativeHelper))
            {
                settings.BrowserSubprocessPath = nativeHelper;
                NativeRenderer.ConfigureHelper();
            }
            // Page first (29 Nov 2026): Corion's ~25 stores read their files on a worker while Chromium starts
            // (~140 ms that used to follow Cef.Initialize). Only the process that will own this profile does it:
            // the owner lock is held for the process lifetime, so a launch that CEF hands to a running Corion
            // never reads (or holds open) files the live owner is writing. Otherwise: built after CEF as before.
            profileOwner = new Mutex(false, "Local\\" + AppEdition.Id + ".ProfileOwner." + (ProfilePaths.CurrentId ?? "default"), out var soleOwner);
            // Before the services start (they read the pending-clear marker) and before Chromium opens any profile.
            // Only the owner: a launch CEF hands to a running Corion must not touch files the live engine holds.
            if (soleOwner) TabSessionFactory.PrepareEngineStartup(Path.Combine(dataDirectory, "CEF"));
            var earlyServices = soleOwner ? Task.Run(() =>
            {
                StartupTrace.Mark("services (parallel) start");
                var built = new BrowserServices();
                StartupTrace.Mark("services (parallel) done");
                return built;
            }) : null;
            StartupTrace.Mark("before Cef.Initialize");
            EngineFlags.Apply(settings, EngineFlags.Resolve(AppContext.BaseDirectory));
            browserProcessHandler = new CorionBrowserProcessHandler(this);
            cefInitialized = Cef.Initialize(settings, performDependencyCheck: true, browserProcessHandler: browserProcessHandler);
            if (!cefInitialized)
            {
                var result = Cef.GetExitCode();
                if (result == CefSharp.Enums.ResultCode.NormalExitProcessNotified)
                {
                    // CEF handed this launch to the existing profile owner.
                    // This process must exit normally, without creating views.
                    CrashLog.Write("Relaunch forwarded to running Corion");
                    Shutdown(0);
                    return;
                }
                throw new InvalidOperationException($"Chromium could not start ({result}).");
            }

            StartupTrace.Mark("after Cef.Initialize");
            startPageAddress = new Uri(startPage).AbsoluteUri;
            // CEF's profile singleton must own the profile before a cold helper
            // consumes a receipt. A second process forwards to the live owner.
            // File activation creates no tabs and starts no recovery generation.
            if (HandleColdFileNotification(BrowserLaunchRequest.Parse(effectiveArguments))) { Shutdown(0); return; }
            // Reassert Corion's shell identity after Chrome runtime initialization.
            TaskbarJumpList.SetAppIdentity();
            StartupTrace.Mark("before services");
            Services = earlyServices?.GetAwaiter().GetResult() ?? new BrowserServices();
            StartupTrace.Mark("after services");
            Services.Recovery.ConfigureRestore(RestoreGenerationAsync, PersistRecoverySnapshot);
            Services.Recovery.StatusChanged += QueueRecoveryStorageStatus;
            WindowsNotificationAdapter.Attach(ReceiveNotification);
            var launch = BrowserLaunchRequest.Parse(effectiveArguments);
            var destination = launch.Action == BrowserLaunchAction.OpenDestination ? Services.Taskbar.Resolve(launch.DestinationId!) : null;
            var initialAddress = launch.Action == BrowserLaunchAction.Settings ? new Uri(settingsPage).AbsoluteUri + "#taskbar" : destination;
            // A link from another app: keep the restored session when the user
            // restores tabs on start, and add the link as a new tab.
            var restoreWithLink = launch.Action == BrowserLaunchAction.OpenUrl && Services.Settings.Current.StartupBehavior == "restore";
            if (launch.Action == BrowserLaunchAction.OpenUrl && !restoreWithLink) initialAddress = launch.Url;
            CreateBrowserWindow(isPrivate: launch.Action == BrowserLaunchAction.NewPrivateWindow,
                restore: launch.Action is BrowserLaunchAction.Activate or BrowserLaunchAction.ActivateProfile || restoreWithLink, address: initialAddress);
            if (restoreWithLink) HandleBrowserLaunch(launch);
            StartupTrace.Mark("window created");
            // Page first (29 Nov 2026): the first tab's Chromium view is only created in the window's first
            // layout pass, and this work (jump list, default-browser check, reminders, memory cap) used to run
            // before it, holding the page back ~140-280 ms. Background priority runs after that layout pass.
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                if (exiting) return;
                StartupTrace.Mark("deferred startup work");
                DefaultBrowserRegistration.RefreshIfInstalled();
                elasticMemoryCap = ElasticMemoryCap.TryStart();
                ElasticMemoryCap.PurgeRequested = () => Dispatcher.BeginInvoke(() =>
                    Windows.OfType<MainWindow>().FirstOrDefault(window => window.IsLoaded)?.RequestMemoryPurge());
                InitializeReminders();
                Taskbar = new TaskbarJumpList(this, Services);
                Taskbar.Start();
                StartupTrace.Mark("deferred startup work done");
                MemoryTrace.Schedule();
            }));
            if (launch.Action == BrowserLaunchAction.Notification) ReceiveNotification(new(launch.DestinationId!, launch.NoticeAction!, launch.ProfileId));
            if (launch.Action == BrowserLaunchAction.OpenDestination && destination is null) HandleBrowserLaunch(launch);
            DrainRelaunchRequests();
            CrashLog.Write("Startup completed");
            StartupTrace.Mark("startup completed");
            ReleaseAnnouncementsStartupSucceeded();
        }
        catch (Exception exception)
        {
            Services?.Recovery.LatchFatalFailure();
            StartupSnapshot.Dismiss();
            var logPath = CrashLog.Write("Startup failed", exception);
            if (!taskbarOnly) ShowFailure($"Corion could not start.\n\n{exception.Message}", logPath);
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        exiting = true;
        GC.KeepAlive(profileOwner);
        elasticMemoryCap?.Dispose();
        DisposeReminders();
        WindowsNotificationAdapter.Detach(ReceiveNotification);
        Services?.CompletionNotices.Dispose();
        Taskbar?.Dispose();
        CrashLog.Write("Shutdown started", details: $"Exit code: {e.ApplicationExitCode}");
        var requiredShutdownSucceeded = e.ApplicationExitCode == 0 && Volatile.Read(ref fatalErrorReported) == 0;
        // Writers need no UI callbacks to finish. Drain accepted snapshots on
        // orderly exit; never interrupt a user's normal clicks with disk flushes.
        try
        {
            var writes = Services is null ? Array.Empty<Task>() :
                new[] { Services.SearchHistory.FlushAsync(), Services.Taskbar.FlushAsync(), Services.SiteZoom.FlushAsync(), SessionSnapshotStore.FlushAsync() };
            Task.WhenAll(writes).GetAwaiter().GetResult();
        }
        catch (Exception error) { requiredShutdownSucceeded = false; CrashLog.Write("Local data flush failed on shutdown", error); }
        // The tabs are saved: this is a normal exit. Mark it now, so a slow or stuck Chromium shutdown
        // (or Windows ending the process) can't turn an ordinary close into "Corion closed unexpectedly".
        if (Volatile.Read(ref fatalErrorReported) == 0) Services?.Recovery.CompleteCleanExit(true);
        try
        {
            try
            {
                // Download controls retain native callback references.
                // Release them while CEF is alive and reject late updates.
                Services?.Downloads.Dispose();
                if (cefInitialized)
                {
                    // Extensions may create native Chrome windows without a
                    // CefSharp client. Close them before the blocking CEF exit
                    // path; a failure is logged by the outer shutdown handler.
                    AuxiliaryChromiumWindows.CloseAsync().GetAwaiter().GetResult();
                    Cef.PreShutdown();
                    Cef.WaitForBrowsersToClose();
                    // Native page/unload writes have finished. Flush the retained
                    // context before releasing it and shutting down CEF threads.
                    try
                    {
                        using var flushTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                        Services?.Sessions.FlushNormalCookiesAsync(flushTimeout.Token).GetAwaiter().GetResult();
                    }
                    catch (Exception error) { requiredShutdownSucceeded = false; CrashLog.Write("Cookie flush failed on shutdown", error); }
                    // A worker may have opened another window during tab unload
                    // or cookie flushing. Recheck before releasing its profile.
                    AuxiliaryChromiumWindows.CloseAsync().GetAwaiter().GetResult();
                    foreach (var window in browserWindows) window.ReleaseSessionContexts();
                    Services?.Sessions.Dispose();
                    AuxiliaryChromiumWindows.CloseAsync().GetAwaiter().GetResult();
                    Cef.Shutdown();
                    cefInitialized = false;
                }
                browserProcessHandler?.Dispose();
                browserProcessHandler = null;
                Services?.Favicons.Dispose();
                Services?.Protection.Dispose();
            }
            finally
            {
                profileRegistration?.Dispose();
                profileRegistration = null;
                base.OnExit(e);
            }
            Services?.Recovery.CompleteCleanExit(requiredShutdownSucceeded && !cefInitialized);
            CrashLog.Write("Shutdown completed", details: $"Exit code: {e.ApplicationExitCode}");
        }
        catch (Exception exception)
        {
            CrashLog.Write("Shutdown failed", exception);
            throw;
        }
    }

    private static void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        (Current as App)?.Services?.Recovery.LatchFatalFailure();
        CrashLog.Write("AppDomain.UnhandledException", e.ExceptionObject as Exception,
            $"Process terminating: {e.IsTerminating}");
    }

    private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        CrashLog.Write("TaskScheduler.UnobservedTaskException", e.Exception);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Services?.Recovery.LatchFatalFailure();
        var logPath = CrashLog.Write("DispatcherUnhandledException", e.Exception);
        if (exiting || Interlocked.Exchange(ref fatalErrorReported, 1) != 0)
            return;

        ShowFailure($"Corion encountered a fatal error and will close.\n\n{e.Exception.Message}", logPath);
        try
        {
            // CEF state may be invalid. Handle only after requesting application
            // termination; never resume normal browsing after a fatal exception.
            Shutdown(1);
            e.Handled = true;
        }
        catch (Exception exception)
        {
            CrashLog.Write("Shutdown after fatal error failed", exception);
            // Leave the original exception unhandled if orderly shutdown fails.
        }
    }

    private static void ShowFailure(string message, string? logPath)
    {
        try
        {
            var logMessage = logPath is null
                ? "The crash log could not be written."
                : $"Crash log: {logPath}";
            MessageBox.Show($"{message}\n\n{logMessage}", "Corion", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        catch (Exception exception)
        {
            CrashLog.Write("Error dialog failed", exception);
        }
    }
}
