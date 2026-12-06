using System.Windows;
using System.Windows.Threading;

namespace Corion.Shell;

public partial class App
{
    // Retain closed windows until the final native shutdown for late context release.
    private readonly List<MainWindow> browserWindows = [];
    internal BrowserServices Services { get; private set; } = null!;
    internal TaskbarJumpList? Taskbar { get; private set; }
    internal bool IsClearingBrowsingData { get; private set; }
    internal IReadOnlyList<MainWindow> BrowserWindows => browserWindows.Where(window => !window.IsShellClosed).ToArray();
    internal IReadOnlyList<MainWindow> BrowserWindowsIncludingClosed => browserWindows.ToArray();
    private string startPageAddress = string.Empty;
    private bool restoringGroupedStartup;
    private RecoveryWindow? recoveryDialog;
    private MainWindow? recoveryStartupOwner;
    private readonly Dictionary<string, MainWindow> recoveryWindowTargets = new(StringComparer.Ordinal);
    private bool recoveryStorageNotificationQueued;
    private string? reportedRecoveryStorageError;

    private MainWindow CreateBrowserWindow(bool isPrivate = false, bool restore = false, string? address = null,
        bool createInitialTab = true)
    {
        if (isPrivate && ProfileRules.IsOff("private")) isPrivate = false; // a taskbar or command-line start
        var firstNormalWindow = !isPrivate && !Services.Recovery.HasBrowserRun;
        if (firstNormalWindow) Services.Recovery.ConfigureLiveOwners(ReadLiveRecoveryOwners);
        if (!isPrivate) Services.Recovery.BeginBrowserRun(
            protectCleanStartupSnapshot: restore && Services.Settings.Current.StartupBehavior == "restore");
        var offerRecovery = firstNormalWindow && Services.Recovery.NeedsStartupDecision;
        if (offerRecovery) { createInitialTab = false; restore = false; }
        StartupTrace.Mark("before MainWindow ctor");
        var window = new MainWindow(startPageAddress, isPrivate, restore, address, createInitialTab);
        StartupTrace.Mark("after MainWindow ctor");
        if (!ProfilePaths.IsDefault) window.SourceInitialized += (_, _) => ProfileWindowIdentity.Configure(window);
        window.BeginReceivingTab(!createInitialTab);
        browserWindows.Add(window);
        MainWindow = window;
        window.ContentRendered += (_, _) => StartupTrace.Mark("window first rendered");
        window.Show();
        StartupTrace.Mark("window shown");
        StartupSnapshot.WindowShown();
        if (offerRecovery) StartupSnapshot.Dismiss(); // the recovery choice must be visible, not covered
        // Reopen fullscreen if the browser was left in fullscreen; only the launch window, never a window opened later.
        if (firstNormalWindow) window.RestoreRememberedFullscreen();
        if (firstNormalWindow && !offerRecovery && Services.Recovery.LastError is { } startupWarning)
        {
            reportedRecoveryStorageError = startupWarning;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                if (!exiting && !window.IsShellClosed)
                    CorionMessageBox.Show(window, startupWarning, "Corion recovery data", MessageBoxButton.OK, MessageBoxImage.Warning);
            }));
        }
        if (offerRecovery)
        {
            recoveryStartupOwner = window;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => ShowRecovery(window, startup: true)));
        }
        return window;
    }

    internal void NewBrowserWindow(bool isPrivate)
    {
        if (exiting || IsClearingBrowsingData) return;
        if (isPrivate && ProfileRules.Refuses("private")) return;
        CreateBrowserWindow(isPrivate);
    }

    internal void OpenExtensionManager(bool installFromFolder = false, string? extensionId = null)
    {
        if (exiting || IsClearingBrowsingData) return;
        var window = BrowserWindows.LastOrDefault(candidate => !candidate.IsPrivateWindow && candidate.IsActive) ??
            BrowserWindows.LastOrDefault(candidate => !candidate.IsPrivateWindow) ??
            CreateBrowserWindow(address: ExtensionSupport.ManagerAddress);
        window.ShowExtensionManager(installFromFolder, extensionId);
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
    }

    internal void OpenExtensionStore()
    {
        if (exiting || IsClearingBrowsingData) return;
        CreateBrowserWindow(address: ExtensionSupport.StoreAddress);
    }

    internal MainWindow? CreateDetachedBrowserWindow(bool isPrivate)
    {
        if (exiting || IsClearingBrowsingData) return null;
        return CreateBrowserWindow(isPrivate, createInitialTab: false);
    }

    internal void BrowserWindowClosed(MainWindow window)
    {
        if (MainWindow == window) MainWindow = BrowserWindows.LastOrDefault();
    }

    internal void SaveBrowserSession(MainWindow requester, bool requireSuccess = false)
    {
        if (restoringGroupedStartup || Services.Recovery.IsRestoring || IsClearingBrowsingData)
        {
            if (requireSuccess) throw new InvalidOperationException("Finish recovery or the current data clear before erasing tab data.");
            return;
        }
        var normalWindows = BrowserWindows.Where(window => !window.IsPrivateWindow).ToArray();
        if (normalWindows.Length == 0)
        {
            // A private-only run must never overwrite a retained normal session.
            if (requester.IsPrivateWindow) return;
            normalWindows = [requester];
        }
        var snapshot = normalWindows.Take(SessionSnapshotStore.MaximumWindows)
            .Select((window, order) => window.ExportRecoveryWindow(order)).ToArray();
        if (requireSuccess) SessionSnapshotStore.SaveWindowsDurably(snapshot);
        else SessionSnapshotStore.SaveWindows(snapshot);
    }

    internal bool TryRestoreGroupedStartup(MainWindow window)
    {
        if (window.IsPrivateWindow || Services.Settings.Current.StartupBehavior != "restore") return false;
        var generation = Services.Recovery.StartupGeneration ?? SessionSnapshotStore.ReadGeneration();
        if (Services.Recovery.NeedsStartupDecision || generation is not { TabCount: > 0 }) return false;
        var backup = Services.Recovery.ReadPending();
        var existingBackup = backup is { TabCount: > 0 } && backup.GenerationId != generation.GenerationId;
        if (backup is null) Services.Recovery.ProtectForRestore(generation);
        window.BeginReceivingTab(true);
        restoringGroupedStartup = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(async () =>
        {
            try
            {
                recoveryStartupOwner = window;
                var result = existingBackup
                    ? await RestoreGenerationAsync(generation, generation.Windows.SelectMany(snapshot => snapshot.Tabs)
                        .Select(tab => tab.EntryId).ToHashSet(StringComparer.Ordinal), new RecoveryProgressReporter(value =>
                        {
                            if (value.RestoredEntryId is { } oldSession && value.RestoredSessionId is { } newSession)
                                Services.Recovery.RebindStartupEntry(oldSession, newSession);
                        }), CancellationToken.None)
                    : await Services.Recovery.RestoreAsync(CancellationToken.None);
                window.EnsureRecoveryStartTab();
                if (existingBackup)
                {
                    Services.Recovery.ReconcileLiveOwners(ReadLiveRecoveryOwners());
                    Services.Recovery.SavePartialProgress(PersistRecoverySnapshot());
                }
                if (!result.IsComplete)
                    CorionMessageBox.Show(window, $"Opened {result.RestoredCount} tabs. {result.FailedEntryIds.Count} failed, " +
                        $"{result.SkippedEntryIds.Count} incompatible and {result.CancelledEntryIds.Count} cancelled.\n\n" +
                        string.Join("\n", result.Issues.Select(issue => issue.Message).Distinct().Take(6)),
                        "Corion session restore", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            catch (Exception error) when (SessionSnapshotStore.IsStorageError(error) || error is InvalidOperationException)
            {
                Services.Recovery.ReportSaveFailure(error);
                window.EnsureRecoveryStartTab();
                CorionMessageBox.Show(window, Services.Recovery.LastError, "Corion session restore", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally { restoringGroupedStartup = false; window.BeginReceivingTab(false); }
        }));
        return true;
    }

    internal void ShowRecovery(MainWindow source, bool startup)
    {
        if (exiting || IsClearingBrowsingData || source.IsShellClosed) return;
        if (startup && !Services.Recovery.NeedsStartupDecision) { source.EnsureRecoveryStartTab(); return; }
        if (recoveryDialog is { } visible) { visible.Activate(); return; }
        var normal = source.IsPrivateWindow ? BrowserWindows.LastOrDefault(window => !window.IsPrivateWindow) ??
            CreateBrowserWindow(createInitialTab: false) : source;
        Services.Recovery.BeginBrowserRun();
        if (Services.Recovery.ReadPending() is not { TabCount: > 0 }) { normal.EnsureRecoveryStartTab(); return; }
        recoveryStartupOwner = normal;
        recoveryDialog = new RecoveryWindow(Services.Recovery, normal, startup);
        try { recoveryDialog.ShowDialog(); }
        finally { recoveryDialog = null; normal.EnsureRecoveryStartTab(); }
    }

    private IReadOnlySet<string> ReadLiveRecoveryOwners()
    {
        Dispatcher.VerifyAccess();
        return BrowserWindows.Where(window => !window.IsPrivateWindow)
            .SelectMany(window => window.ReadLiveRecoverySessionIds()).ToHashSet(StringComparer.Ordinal);
    }

    private string PersistRecoverySnapshot()
    {
        var windows = BrowserWindows.Where(window => !window.IsPrivateWindow).Take(SessionSnapshotStore.MaximumWindows)
            .Select((window, order) => window.ExportRecoveryWindow(order)).ToArray();
        return SessionSnapshotStore.SaveWindowsDurably(windows);
    }

    private void QueueRecoveryStorageStatus()
    {
        if (exiting || Dispatcher.HasShutdownStarted) return;
        lock (SessionSnapshotStore.SyncRoot)
        {
            if (recoveryStorageNotificationQueued) return;
            recoveryStorageNotificationQueued = true;
        }
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            lock (SessionSnapshotStore.SyncRoot) recoveryStorageNotificationQueued = false;
            var error = Services.Recovery.LastError;
            if (error is null) { reportedRecoveryStorageError = null; return; }
            if (error == reportedRecoveryStorageError || recoveryDialog is not null || exiting) return;
            var owner = BrowserWindows.LastOrDefault(window => !window.IsPrivateWindow);
            if (owner is null) return;
            reportedRecoveryStorageError = error;
            CorionMessageBox.Show(owner, error, "Corion recovery data", MessageBoxButton.OK, MessageBoxImage.Warning);
        }));
    }

    private async Task<RecoveryResult> RestoreGenerationAsync(RecoveryGeneration generation,
        IReadOnlySet<string> eligibleEntryIds, IProgress<RecoveryProgress> progress, CancellationToken cancellationToken)
    {
        var restored = 0;
        var failed = new List<string>();
        var skipped = new List<string>();
        var cancelled = new List<string>();
        var issues = new List<RecoveryEntryIssue>();
        var total = eligibleEntryIds.Count;
        var completed = 0;
        foreach (var snapshot in generation.Windows.OrderBy(window => window.Order).Take(SessionSnapshotStore.MaximumWindows))
        {
            var ids = snapshot.Tabs.Where(tab => eligibleEntryIds.Contains(tab.EntryId)).Select(tab => tab.EntryId).ToArray();
            if (ids.Length == 0) continue;
            if (cancellationToken.IsCancellationRequested || exiting || IsClearingBrowsingData)
            { cancelled.AddRange(ids); continue; }
            if (!recoveryWindowTargets.TryGetValue(snapshot.WindowId, out var target) || target.IsShellClosed)
            {
                target = recoveryWindowTargets.Count == 0 && recoveryStartupOwner is { IsShellClosed: false, IsPrivateWindow: false } owner
                    ? owner : CreateBrowserWindow(createInitialTab: false);
                recoveryWindowTargets[snapshot.WindowId] = target;
            }
            var offset = completed;
            var windowProgress = new RecoveryProgressReporter(value => progress.Report(new(offset + value.Completed,
                total, $"Prepared {offset + value.Completed} of {total} tabs", value.RestoredEntryId, value.RestoredSessionId)));
            var result = await target.RestoreRecoveryWindowAsync(snapshot, eligibleEntryIds, windowProgress, cancellationToken,
                preserveStartupIdentity: restoringGroupedStartup);
            restored += result.RestoredCount; failed.AddRange(result.FailedEntryIds); skipped.AddRange(result.SkippedEntryIds);
            cancelled.AddRange(result.CancelledEntryIds); issues.AddRange(result.Issues);
            completed += ids.Length;
            target.EnsureRecoveryStartTab();
        }
        return new(restored, failed, skipped, cancelled, issues);
    }

    internal void BeginBrowsingPurge()
    {
        if (IsClearingBrowsingData || BrowserWindows.Any(window => window.HasBurningTabs))
            throw new InvalidOperationException("A browsing-data purge is already running.");
        IsClearingBrowsingData = true;
    }

    internal void FinishBrowsingPurge()
    {
        IsClearingBrowsingData = false;
        foreach (var window in BrowserWindows) window.CompleteBrowsingPurge();
        DrainRelaunchRequests();
    }

    private void HandleBrowserLaunch(BrowserLaunchRequest request)
    {
        if (exiting || !request.IsValidProfile || !ProfilePaths.Matches(request.ProfileId)) return;
        if (request.Action == BrowserLaunchAction.Notification) { ReceiveNotification(new(request.DestinationId!, request.NoticeAction!, request.ProfileId)); return; }
        if (request.Action == BrowserLaunchAction.OpenUrl && request.Url is { } externalUrl)
        {
            // A link from another app opens as a tab in the last normal window.
            var target = BrowserWindows.LastOrDefault(candidate => !candidate.IsPrivateWindow && candidate.IsActive) ??
                BrowserWindows.LastOrDefault(candidate => !candidate.IsPrivateWindow);
            if (target is null) { CreateBrowserWindow(address: externalUrl); return; }
            target.OpenExternalAddress(externalUrl);
            if (target.WindowState == WindowState.Minimized) target.WindowState = WindowState.Normal;
            target.Activate();
            return;
        }
        if (request.Action == BrowserLaunchAction.NewWindow) { CreateBrowserWindow(); return; }
        if (request.Action == BrowserLaunchAction.NewPrivateWindow) { CreateBrowserWindow(isPrivate: true); return; }
        if (request.Action == BrowserLaunchAction.ActivateProfile)
        {
            var normal = BrowserWindows.LastOrDefault(candidate => !candidate.IsPrivateWindow && candidate.IsActive) ??
                BrowserWindows.LastOrDefault(candidate => !candidate.IsPrivateWindow) ?? CreateBrowserWindow();
            if (normal.WindowState == WindowState.Minimized) normal.WindowState = WindowState.Normal;
            normal.Activate();
            return;
        }
        if (request.Action == BrowserLaunchAction.NewTab)
        {
            var normal = BrowserWindows.LastOrDefault(candidate => !candidate.IsPrivateWindow && candidate.IsActive) ??
                BrowserWindows.LastOrDefault(candidate => !candidate.IsPrivateWindow);
            if (normal is null) CreateBrowserWindow();
            else
            {
                normal.OpenTaskbarNewTab();
                if (normal.WindowState == WindowState.Minimized) normal.WindowState = WindowState.Normal;
                normal.Activate();
            }
            return;
        }
        var window = BrowserWindows.LastOrDefault(candidate => candidate.IsActive) ?? BrowserWindows.LastOrDefault();
        if (request.Action is BrowserLaunchAction.OpenDestination or BrowserLaunchAction.Settings)
        {
            // A normal destination must not be inserted into a private window.
            window = BrowserWindows.LastOrDefault(candidate => !candidate.IsPrivateWindow && candidate.IsActive) ??
                BrowserWindows.LastOrDefault(candidate => !candidate.IsPrivateWindow) ?? CreateBrowserWindow();
            if (request.Action == BrowserLaunchAction.Settings) window.OpenTaskbarSettings();
            else if (Services.Taskbar.Resolve(request.DestinationId ?? string.Empty) is { } url) window.OpenTaskbarDestination(url);
            else CorionMessageBox.Show(window, "This taskbar entry has been removed or cleared. Choose another website or add it in Settings → Taskbar / Favourites.",
                "Corion taskbar", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        if (window is null) window = CreateBrowserWindow();
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
    }
}
