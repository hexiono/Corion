using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using CefSharp;
using CefSharp.Wpf.HwndHost;

namespace Corion.Shell;

public partial class MainWindow
{
    private readonly DispatcherTimer hibernationTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(30) };
    private DispatcherOperation? selectedTabScrollOperation;
    private bool hibernationTrackingStarted;
    private bool sleepSweepRunning;
    private bool closeAfterPurge;
    private bool closingNativeViews;
    private bool nativeWindowCloseCompleted;
    private readonly Dictionary<TabSession, Task> closingSessions = [];
    private readonly Dictionary<ChromiumWebBrowser, Action> pendingBrowserDisposals = [];

    private void NewPrivateTab()
    {
        if (clearingBrowsingData) return;
        if (isFullscreen) ChangeFullscreen(false);
        AddTab(isPrivate: true);
        FocusAddressBar();
    }

    private void OpenTabContextMenu(object sender, MouseButtonEventArgs e)
    {
        if (clearingBrowsingData || sender is not FrameworkElement { DataContext: BrowserTab tab } target || tab.IsBurning || tab.IsTransferring) return;
        var menu = new ContextMenu { Style = (Style)FindResource("TabMenuStyle") };
        var targets = TabActionTargets(tab);
        var plural = targets.Length > 1;
        // UI preview: same look as the ≡ menu, an icon on every row, sentence-case wording, grouped.
        void Add(string label, string gesture, string icon, Action action, bool enabled = true, bool? check = null)
        {
            var item = new MenuItem { Header = label, InputGestureText = gesture, IsEnabled = enabled,
                Style = (Style)FindResource("TabMenuItemStyle"), Icon = MenuIcon(icon) };
            if (check is bool state) { item.IsCheckable = true; item.IsChecked = state; }
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        void Line() => menu.Items.Add(new Separator { Style = (Style)FindResource("AppMenuSeparatorStyle") });
        var usable = tab.BurnError is null;
        Add("New tab", "Ctrl+T", "newtab", NewTab);
        Add("New private tab", "Ctrl+Shift+P", "private", NewPrivateTab);
        Add("Reopen closed tab", "Ctrl+Shift+T", "reopen", ReopenClosedTab, !IsPrivateWindow && services.ClosedTabs.CanRestore);
        Line();
        Add("Rename tab…", "", "notes", () => EditTabNickname(tab), usable);
        Add("Duplicate tab", "", "page:copy", () => AddTab(tab.Address, isPrivate: tab.IsPrivate), usable);
        Add(tab.IsPinned ? (plural ? "Unpin tabs" : "Unpin tab") : (plural ? "Pin tabs" : "Pin tab"), "", "@PinGlyph", () => SetTabsPinned(targets, !tab.IsPinned), usable, tab.IsPinned);
        Add(tab.IsMuted ? (plural ? "Unmute tabs" : "Unmute tab") : (plural ? "Mute tabs" : "Mute tab"), "", "@MusicGlyph", () => SetTabsMuted(targets, !tab.IsMuted), usable, tab.IsMuted);
        Add(plural ? "Put tabs to sleep" : "Put tab to sleep", "", "update", async () => await SleepTabsNowAsync(targets), usable && targets.Any(entry => !entry.IsDormant));
        Add("Keep awake", "", "update", () => { tab.KeepAwake = !tab.KeepAwake; SaveSessionSnapshot(); }, usable, tab.KeepAwake);
        Line();
        Add(IsSplitTab(tab) ? "Close split view" : "Open in split view", "", "@SplitViewGlyph", () => { if (IsSplitTab(tab)) EndSplitView(); else StartSplitView(tab); }, usable);
        Add(tab.IsVertical ? "Move to the top tab row" : "Move to vertical tabs", "", "@VerticalTabsGlyph", () => { var vertical = !tab.IsVertical; foreach (var entry in targets) MoveToVertical(entry, vertical); }, usable);
        Add(plural ? "Move tabs to a new window" : "Move to a new window", "", "window", async () => await MoveTabsToNewWindowAsync(targets), usable);
        AddTabGroupCommands(menu, target, tab);
        Line();
        Add("Find duplicate tabs", "", "tabs", OpenDuplicateTabs);
        Add(plural ? "Save tabs as a study session…" : "Save as a study session…", "", "study", () => SaveStudySession(selectedOnly: true), targets.Any(entry => !entry.IsPrivate && entry.BurnError is null));
        Line();
        var flame = new System.Windows.Shapes.Path { Data = Geometry.Parse("M8,1.5 C9,4 12.5,5.5 12.5,9.5 A4.5,4.5 0 0 1 3.5,9.5 C3.5,7.5 4.8,6.3 5.5,5.5 C5.7,7 6.4,7.8 7.3,8 C6.8,5.5 7.2,3.5 8,1.5 Z"),
            Width = 16, Height = 16, Stretch = Stretch.Uniform, StrokeThickness = 1.4, Stroke = new SolidColorBrush(Color.FromRgb(0xE0, 0x8A, 0x4A)), StrokeLineJoin = PenLineJoin.Round };
        var burn = new MenuItem { Header = tab.BurnError is null ? "Burn data (purge and close)" : "Retry burn data",
            Style = (Style)FindResource("BurnMenuItemStyle"), Icon = flame, ToolTip = tab.BurnError ??
                (tab.IsPrivate ? "Erase this private tab's session, then close it." :
                    "Erase this site's cookies/storage and the shared cache, then close. Other normal tabs on this site may sign out."),
            IsEnabled = !clearingBrowsingData && (tab.Browser.IsBrowserInitialized || tab.IsDormant || tab.BurnError is not null) };
        burn.Click += async (_, _) => await BurnTabAsync(tab);
        menu.Items.Add(burn);
        Add(plural ? $"Close {targets.Length} tabs" : "Close tab", "Ctrl+W", "close", () => { foreach (var entry in targets) CloseTab(entry); }, usable);
        target.ContextMenu = menu;
        OpenMenu(target, menu);
        e.Handled = true;
    }

    private void TogglePinned(BrowserTab tab)
    {
        if (!tabs.Contains(tab) || tab.IsBurning) return;
        tab.IsPinned = !tab.IsPinned;
        if (tab.IsPinned) tab.Group = null;
        TabStripLayout.PinnedTabCount = tabs.Count(entry => entry.IsPinned && !entry.IsVertical);
        var oldIndex = tabs.IndexOf(tab);
        var destination = tab.IsVertical ? tabs.Count(entry => !entry.IsVertical) + tabs.Count(entry => entry != tab && entry.IsVertical && entry.IsPinned) :
            tabs.Count(entry => entry != tab && !entry.IsVertical && entry.IsPinned);
        if (!tab.IsPinned) destination = Math.Min(destination, tabs.Count - 1);
        if (oldIndex != destination) tabs.Move(oldIndex, destination);
        TabHeaders.InvalidateMeasure();
        RefreshTabGroupStrip();
        SaveSessionSnapshot();
    }

    private static void ApplyMute(BrowserTab tab)
    {
        if (tab.BrowserClosing || tab.Browser.IsDisposed || !tab.Browser.IsBrowserInitialized) return;
        try
        {
            // GetBrowser/GetHost return wrappers owned and cached by CefSharp.
            // Disposing this borrowed host poisons subsequent resize/focus calls.
            var nativeBrowser = tab.Browser.GetBrowser();
            if (nativeBrowser is null || nativeBrowser.IsDisposed) return;
            var host = nativeBrowser.GetHost();
            if (host is not null && !host.IsDisposed) host.SetAudioMuted(tab.IsMuted);
        }
        catch (ObjectDisposedException) { }
    }

    private void DisposeTabBrowser(BrowserTab tab, bool defer = true)
    {
        Dispatcher.VerifyAccess();
        if (tab.BrowserClosing) return;
        CloseFloatingPlayerForTab(tab);
        CloseInspectorForTab(tab);
        RemoveTabFromWorkspace(tab);
        tab.BrowserClosing = true;
        RetirePageTools(tab);
        tab.IsLoading = false;
        InvalidateTabPreview(tab);
        pendingExtensionImports.Remove(tab);
        tab.ExtensionManagerDocumentId = null;
        var browser = tab.Browser;
        var browserClosed = tab.BrowserClosed;
        tab.DetachBrowserEvents?.Invoke();
        tab.DetachBrowserEvents = null;
        tab.AddressChangedHandler = tab.TitleChangedHandler = null;
        tab.Activity?.Dispose();
        tab.Activity = null;

        void DisposeView()
        {
            if (!pendingBrowserDisposals.Remove(browser)) return;
            // CefSharp first unhooks its visibility/window events, then closes
            // the native browser. Do not pre-close/dispose borrowed wrappers.
            // Keep the control attached until those hooks have been removed.
            if (!browser.IsDisposed) browser.Dispose();
            if (ReferenceEquals(tab.Container.Child, browser)) tab.Container.Child = null;
            if (!tabs.Contains(tab)) BrowserHost.Children.Remove(tab.Container);
            if (browser is TabWebBrowser { NativeCreationRequested: false })
                browserClosed.TrySetResult();
        }

        pendingBrowserDisposals.Add(browser, DisposeView);
        if (defer && !closed && !Dispatcher.HasShutdownStarted)
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(DisposeView));
        else DisposeView();
    }

    private async Task ReleaseClosedSessionAsync(BrowserTab tab)
    {
        try
        {
            await tab.AllBrowsersClosed.WaitAsync(TimeSpan.FromSeconds(20));
            try { await tab.Session.FlushCookiesAsync(); }
            catch (Exception error) { CrashLog.Write("Cookie flush failed on tab close", error); }
            tab.Session.Dispose();
            protection.ClearPrivateSession(tab.Session.SessionId);
            ownedSessions.Remove(tab.Session);
        }
        catch (Exception error) { Trace.TraceWarning("Closed session retained until CEF shutdown: {0}", error.Message); }
    }

    // App calls this after CEF confirms all native browsers have closed.
    internal void ReleaseSessionContexts()
    {
        foreach (var session in ownedSessions) { session.Dispose(); protection.ClearPrivateSession(session.SessionId); }
        ownedSessions.Clear();
    }

    private async Task BurnTabAsync(BrowserTab tab)
    {
        if(!GuardModsIntent(()=>_ = BurnTabAsync(tab)))return;
        if (closed || !tabs.Contains(tab) || tab.IsBurning || tab.IsTransferring || clearingBrowsingData) return;
        CloseAllPopups();
        tab.IsBurning = true;
        InvalidateTabPreview(tab);
        CancelShortcutMediaRequests(tab);
        RemoveTabFromWorkspace(tab);
        services.ClosedTabs.ForgetSession(tab.Session.SessionId);
        if (!tab.IsPrivate) services.ClosedTabs.ForgetSite(RecoveryAddress(tab));
        tab.BurnError = null;
        try
        {
            if (!tab.IsPrivate) services.Recovery.ForgetSession(tab.Session.SessionId, RecoveryAddress(tab));
            SaveSessionSnapshot(requireSuccess: true);
            await BeginBurnAnimationAsync(tab);
            if (closed) return;
            // Keep the target viewport intact through the burn. Switch away
            // before CEF teardown so its removal cannot expose an empty host.
            if (activeTab == tab)
            {
                var burningIndex = tabs.IndexOf(tab);
                var successor = tabs.Skip(burningIndex + 1).Concat(tabs.Take(burningIndex).Reverse())
                    .FirstOrDefault(entry => !entry.IsBurning && entry.BurnError is null &&
                        (!entry.BrowserClosing || entry.IsDormant));
                if (successor is not null) SelectTab(successor);
                else
                {
                    activeTab = null;
                    tab.IsSelected = false;
                    BackButton.Command = ForwardButton.Command = ReloadButton.Command = null;
                    ResetDashboardContext();
                    RefreshStartPageVisibility();
                }
            }
            await PurgeTabStorageAsync(tab);
            if (closed) return;
            var index = tabs.IndexOf(tab);
            var wasSelected = activeTab == tab;
            tabs.Remove(tab);
            BrowserHost.Children.Remove(tab.Container);
            if (tabs.Count == 0)
            {
                activeTab = null;
                SaveSessionSnapshot();
                Close();
                return;
            }
            else if (wasSelected || activeTab is null)
            {
                var successor = tabs.Skip(Math.Max(0, index)).Concat(tabs.Take(Math.Max(0, index)))
                    .FirstOrDefault(entry => !entry.IsBurning && entry.BurnError is null &&
                        (!entry.BrowserClosing || entry.IsDormant));
                if (successor is not null) SelectTab(successor);
            }
            SaveSessionSnapshot();
        }
        catch (Exception failure)
        {
            ResetBurnAnimation(tab);
            tab.BurnError = "Data purge did not finish. Right-click this tab and choose Retry Burn Data. " + failure.Message;
            tab.Title = "Purge incomplete";
            Trace.TraceError("Burn failed: {0}", failure);
            CorionMessageBox.Show(tab.BurnError, "Corion — Burn Data", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            ResetBurnAnimation(tab);
            tab.IsBurning = false;
            if (closeAfterPurge && !clearingBrowsingData && !tabs.Any(entry => entry.IsBurning)) Close();
        }
    }

    private async Task PurgeTabStorageAsync(BrowserTab tab, bool clearingWholeProfile = false)
    {
        var siteAddress = RecoveryAddress(tab);
        tab.ReaderArticle = null; tab.ReaderToken = null;
        services.ClosedTabs.ForgetSession(tab.Session.SessionId);
        if (!tab.IsPrivate) searchHistory.RemoveSession(tab.Session.SessionId);
        if (!tab.IsPrivate) services.Taskbar.RemoveSession(tab.Session.SessionId);
        if (!tab.Browser.IsDisposed)
        {
            try
            {
                if (tab.Browser.IsBrowserInitialized)
                {
                    tab.Browser.Stop();
                    using var client = tab.Browser.GetDevToolsClient();
                    await client.Page.SetWebLifecycleStateAsync(CefSharp.DevTools.Page.SetWebLifecycleStateState.Frozen)
                        .WaitObservedAsync(TimeSpan.FromSeconds(5));
                    if (!tab.Session.IsSharedProfile) await tab.Session.ClearRuntimeDataAsync(tab.Browser);
                }
            }
            catch (Exception failure)
            {
                // Private contexts have full destruction as their fallback.
                // A global clear deletes the shared profile after every closure.
                Trace.TraceWarning("Runtime clear will fall back to complete context destruction: {0}", failure);
            }
            finally { DisposeTabBrowser(tab); }
        }
        await tab.AllBrowsersClosed.WaitAsync(TimeSpan.FromSeconds(20));
        services.Downloads.RemoveSources(tab.DownloadSources);
        tab.DownloadSources.Clear();
        if (!tab.IsPrivate) await services.Favicons.ForgetOriginAsync(siteAddress);
        if (tab.Session.IsSharedProfile && !clearingWholeProfile &&
            Uri.TryCreate(siteAddress, UriKind.Absolute, out var site) && site.Scheme is "http" or "https")
        {
            // Clear AFTER the site's native browser closes, so unload handlers
            // cannot recreate erased data. No user-visible helper tab is added.
            var clearView = application.BrowserWindows.SelectMany(window => window.tabs)
                .FirstOrDefault(entry => entry != tab && !entry.IsPrivate && !entry.BrowserClosing &&
                    !entry.IsBurning && entry.Browser.IsBrowserInitialized && !entry.Browser.IsDisposed)?.Browser;
            if (clearView is not null) await tab.Session.ClearSiteDataAsync(clearView, siteAddress);
            else await ClearSiteWithPurgeRendererAsync(tab, siteAddress);
        }
        if (tab.Session.IsSharedProfile) tab.Session.Dispose();
        else await tab.Session.DisposeAndDeleteAsync();
        protection.ClearPrivateSession(tab.Session.SessionId);
        ownedSessions.Remove(tab.Session);
    }

    private async Task ClearSiteWithPurgeRendererAsync(BrowserTab tab, string siteAddress)
    {
        // Reuse only the retiring tab's context lease, never its native HWND.
        // The empty renderer is needed when this is the final/dormant tab.
        var browser = CreateBrowser(tab.Session);
        var initialized = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var blankLoaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        EventHandler ready = (_, _) =>
        {
            if (browser.IsBrowserInitialized) initialized.TrySetResult();
        };
        EventHandler<FrameLoadEndEventArgs> loaded = (_, e) =>
        {
            if (e.Frame.IsMain && e.Url == "about:blank") blankLoaded.TrySetResult();
        };
        var oldVisibility = tab.Container.Visibility;
        var oldBackground = tab.Container.Background;
        var oldZIndex = Panel.GetZIndex(tab.Container);
        try
        {
            browser.IsBrowserInitializedChanged += ready;
            browser.FrameLoadEnd += loaded;
            tab.ReplaceBrowser(browser);
            AttachBrowser(tab, browser);
            // Measure/attach the control to create its HWND, but keep that HWND
            // hidden and its transparent host behind every normal viewport.
            tab.Container.Background = System.Windows.Media.Brushes.Transparent;
            Panel.SetZIndex(tab.Container, -1);
            tab.Container.Visibility = Visibility.Visible;
            if (browser.IsBrowserInitialized) initialized.TrySetResult();
            await initialized.Task.WaitAsync(TimeSpan.FromSeconds(10));
            // An explicit committed blank document gives CDP a live renderer.
            // Do not navigate back to the purged site, even on retry.
            browser.Load("about:blank");
            await blankLoaded.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await tab.Session.ClearSiteDataAsync(browser, siteAddress);
        }
        finally
        {
            browser.IsBrowserInitializedChanged -= ready;
            browser.FrameLoadEnd -= loaded;
            try
            {
                DisposeTabBrowser(tab);
                await tab.AllBrowsersClosed.WaitAsync(TimeSpan.FromSeconds(20));
            }
            finally
            {
                tab.Container.Background = oldBackground;
                tab.Container.Visibility = oldVisibility;
                Panel.SetZIndex(tab.Container, oldZIndex);
                services.Downloads.RemoveSources(tab.DownloadSources);
                tab.DownloadSources.Clear();
            }
        }
    }

    private async Task<string> ClearBrowsingDataAsync(BrowserTab requestingTab)
    {
        if (ProfileRules.Refuses("clear")) throw new InvalidOperationException("Browsing data can't be cleared in this profile.");
        services.ClosedTabs.Clear();
        StopDraftCaptures();
        await Task.Run(() => { services.FormDrafts.Clear(); services.Watches.Clear(); services.NotificationReceipts.Clear(); });
        var windows = application.BrowserWindows;
        var allWindows = application.BrowserWindowsIncludingClosed;
        foreach (var window in windows)
        {
            window.CloseWebsitePanel();
            window.CloseAllPopups();
            window.CancelSearchCompletions(clearCache: true);
            window.CancelShortcutIconRequests();
            window.CancelShortcutMediaRequests();
            window.CancelHomepageSuggestions(clearCache: true);
        }
        await AuxiliaryChromiumWindows.CloseAsync();
        // Save the exclusion before any destructive work, so erased sessions
        // cannot be reopened from an older startup snapshot.
        SessionSnapshotStore.Clear();
        services.ClosedTabs.Clear();
        var failures = new List<string>();
        try { searchHistory.Clear(); searchHistoryError = null; }
        catch (Exception failure) { failures.Add("Search history could not be cleared. " + failure.Message); }
        try
        {
            services.SiteZoom.Clear();
            await services.SiteZoom.FlushAsync();
            if (services.SiteZoom.SaveError is { } zoomError) failures.Add("Site zoom levels could not be cleared. " + zoomError);
        }
        catch (Exception failure) { failures.Add("Site zoom levels could not be cleared. " + failure.Message); }
        try { services.Taskbar.ClearHistory(); taskbarRecordError = null; }
        catch (Exception failure) { failures.Add("Taskbar history could not be cleared. " + failure.Message); }
        await Task.WhenAll(allWindows.SelectMany(window => window.closingSessions.Values).ToArray());
        foreach (var window in allWindows) window.closingSessions.Clear();
        foreach (var entry in windows.SelectMany(window => window.tabs.Select(tab => (Window: window, Tab: tab)))
            .OrderBy(entry => entry.Tab == requestingTab).ToArray())
        {
            var tab = entry.Tab;
            var owner = entry.Window;
            tab.IsBurning = true;
            try
            {
                await owner.PurgeTabStorageAsync(tab, clearingWholeProfile: true);
                owner.tabs.Remove(tab);
                owner.BrowserHost.Children.Remove(tab.Container);
                if (owner.activeTab == tab) owner.activeTab = null;
            }
            catch (Exception failure)
            {
                tab.BurnError = "Data purge did not finish. Right-click and choose Retry Burn Data. " + failure.Message;
                tab.Title = "Purge incomplete";
                failures.Add(failure.Message);
            }
            finally { tab.IsBurning = false; }
        }
        try
        {
            await AuxiliaryChromiumWindows.CloseAsync();
            await sessionFactory.ResetNormalProfileAsync();
            foreach (var window in windows) window.profileClearFailed = false;
        }
        catch (Exception failure)
        {
            failures.Add(failure.Message);
            foreach (var window in windows) window.profileClearFailed = true;
        }
        try { await services.Favicons.ClearCacheAsync(); }
        catch (Exception failure) { failures.Add("Favicon cache could not be cleared. " + failure.Message); }
        services.Downloads.ClearRecords();
        protection.Stats.ForgetSites();
        IReadOnlyList<string> retainedIds = [];
        try { retainedIds = sessionFactory.ListRetainedSessionIds(); }
        catch (Exception failure) { failures.Add("Older browsing profiles could not be inspected. " + failure.Message); }
        foreach (var sessionId in retainedIds)
        {
            try { await sessionFactory.DeleteRetainedSessionAsync(sessionId); }
            catch (Exception failure) { failures.Add(failure.Message); }
        }
        if (allWindows.Any(window => window.ownedSessions.Any(session => window.closed || !window.tabs.Any(tab => tab.Session == session))))
            failures.Add("A previously closed tab has not finished releasing its browser. Retry after it closes.");
        var notice = failures.Count == 0
            ? "Browsing data cleared. Previous tabs were closed; settings, Favourites, bookmarks, notes and saved logins were kept."
            : "Some data could not be removed. Retry failed tabs with Burn Data, then run Clear browsing data again. " + failures[0];
        settingsPageNotice = notice;
        if (profileClearFailed)
        {
            // Keep a working RAM-only viewport and native retry action rather
            // than crashing when a partially cleared disk profile is blocked.
            AddTab(isPrivate: true, allowDuringPurge: true);
            CorionMessageBox.Show(this, notice + "\n\nUse Menu → Retry clearing browsing data after Chromium releases the files.",
                "Corion", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        else AddTab(settingsAddress + "#shield", allowDuringPurge: true);
        foreach (var window in windows.Where(window => window != this && window.tabs.Count == 0))
            window.AddTab(isPrivate: profileClearFailed, allowDuringPurge: true);
        SaveSessionSnapshot();
        if (closeAfterPurge) QueueUi(Close);
        return notice;
    }

    private async Task RetryProfileClearAsync()
    {
        if (!profileClearFailed || activeTab is null || clearingBrowsingData || HasBurningTabs) return;
        application.BeginBrowsingPurge();
        try { await ClearBrowsingDataAsync(activeTab); }
        catch (Exception failure)
        {
            CrashLog.Write("Browsing profile clear retry failed", failure);
            CorionMessageBox.Show(this, "Clearing could not finish. " + failure.Message,
                "Corion", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { application.FinishBrowsingPurge(); }
    }

    private void StartHibernationTimer()
    {
        if (hibernationTrackingStarted) return;
        hibernationTrackingStarted = true;
        hibernationTimer.Tick += HibernateTimerTick;
        settings.Changed += RefreshHibernationSchedule;
        Closed += StopHibernationTracking;
        RefreshHibernationSchedule();
    }

    private async void HibernateTimerTick(object? sender, EventArgs e) => await HibernateInactiveTabsAsync();

    private void RefreshHibernationSchedule()
    {
        if (!Dispatcher.CheckAccess()) { QueueUi(RefreshHibernationSchedule); return; }
        // Explicit Off (including migrated old profiles) has no periodic wakeup.
        if (closed || !SleepSweepEnabled) hibernationTimer.Stop();
        else if (!hibernationTimer.IsEnabled) hibernationTimer.Start();
    }

    private void StopHibernationTracking(object? sender, EventArgs e)
    {
        settings.Changed -= RefreshHibernationSchedule;
        hibernationTimer.Tick -= HibernateTimerTick;
        hibernationTimer.Stop();
        selectedTabScrollOperation?.Abort();
        selectedTabScrollOperation = null;
        Closed -= StopHibernationTracking;
    }

    private void KeepSelectedTabHeaderVisible(BrowserTab tab)
    {
        // A rapid Ctrl+Tab sequence has one layout continuation for its final tab.
        selectedTabScrollOperation?.Abort();
        var epoch = tab.ActivationEpoch;
        selectedTabScrollOperation = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            selectedTabScrollOperation = null;
            if (closed || activeTab != tab || tab.ActivationEpoch != epoch || !tabs.Contains(tab)) return;
            if (TabScroll.ScrollableWidth <= 0)
            {
                if (TabScroll.HorizontalOffset != 0) TabScroll.ScrollToHorizontalOffset(0);
                return;
            }
            if (TabHeaders.ItemContainerGenerator.ContainerFromItem(tab) is FrameworkElement header)
            {
                var left = header.TranslatePoint(new Point(), TabScroll).X;
                if (left < 0 || left + header.ActualWidth > TabScroll.ViewportWidth) header.BringIntoView();
            }
        }));
    }

    private async Task HibernateInactiveTabsAsync()
    {
        if (closed || sleepSweepRunning || clearingBrowsingData || !SleepSweepEnabled) return;
        sleepSweepRunning = true;
        try
        {
            foreach (var tab in tabs.ToArray())
            {
                if (closed || clearingBrowsingData || !SleepSweepEnabled) break;
                if (tab == activeTab || IsSplitTab(tab) && IsTabPresented(tab) || tab.IsDormant || tab.BrowserClosing || tab.IsBurning || tab.IsTransferring || tab.BurnError is not null ||
                    tab.IsPinned || tab.KeepAwake || tab.IsFloatingMedia || tab.IsPrivate || tab.Activity is null ||
                    tab.Browser.IsDisposed || !tab.Browser.IsBrowserInitialized ||
                    DateTime.UtcNow - tab.LastActivatedUtc < MemoryLimitIdle) continue;
                // Idle long enough for the normal timer, or (Ultra) using more memory than the limit.
                var overMemoryLimit = false;
                if (!IdleLongEnough(tab.LastActivatedUtc))
                {
                    var limit = settings.Current.TabMemoryLimitMb;
                    if (limit <= 0) continue;
                    var heap = await MeasureTabHeapAsync(tab);
                    if (heap is null || heap.Value <= limit * 1024L * 1024L) continue;
                    overMemoryLimit = true;
                }
                var browser = tab.Browser;
                var activity = tab.Activity;
                var address = tab.Address;
                var lastActive = tab.LastActivatedUtc;
                var activationEpoch = tab.ActivationEpoch;
                var presentationVersion = (browser as TabWebBrowser)?.Presentation.Version;
                var probe = await activity.ProbeAsync();
                if (!probe.CanSleep || closed || clearingBrowsingData || !tabs.Contains(tab) || tab == activeTab || IsSplitTab(tab) && IsTabPresented(tab) || tab.IsBurning || tab.IsTransferring ||
                    tab.IsDormant || tab.BrowserClosing || tab.BurnError is not null || tab.LastActivatedUtc != lastActive ||
                    tab.ActivationEpoch != activationEpoch || (browser as TabWebBrowser)?.Presentation.Version != presentationVersion ||
                    !SleepSweepEnabled || !overMemoryLimit && !IdleLongEnough(lastActive) ||
                    tab.IsPinned || tab.KeepAwake || tab.IsFloatingMedia || tab.Browser != browser || tab.Address != address ||
                    tab.Activity != activity || !activity.IsReady || browser.IsLoading ||
                    activity.HasActiveDownloads || activity.HasAudioOrMediaActivity) continue;
                // Recheck activity under the same gate used to accept downloads
                // and reserve transfers. Keep that decision adjacent to retirement.
                activity.TryCommitSleep(probe, () =>
                {
                    tab.ScrollX = probe.ScrollX;
                    tab.ScrollY = probe.ScrollY;
                    tab.RestoreScroll = true;
                    tab.IsDormant = true;
                    DisposeTabBrowser(tab);
                });
                // Keep the isolated request context alive; only its web view is unloaded.
            }
        }
        catch (Exception error) { Trace.TraceWarning("Tab sleep sweep skipped: {0}", error.Message); }
        finally { sleepSweepRunning = false; }
    }

    // Sleep a tab by hand. Same safety rules as the automatic sweep.
    private bool CanSleepTabNow(BrowserTab tab) => !closed && !clearingBrowsingData && tabs.Contains(tab) && tab != activeTab &&
        !(IsSplitTab(tab) && IsTabPresented(tab)) && !tab.IsDormant && !tab.BrowserClosing && !tab.IsBurning && !tab.IsTransferring &&
        tab.BurnError is null && !tab.IsPinned && !tab.KeepAwake && !tab.IsFloatingMedia && !tab.IsPrivate && tab.Activity is not null &&
        !tab.Browser.IsDisposed && tab.Browser.IsBrowserInitialized && !tab.IsAudioPlaying;

    private string? WhyTabStaysAwake(BrowserTab tab) =>
        tab.IsDormant ? "It is already asleep." :
        tab == activeTab ? "You are on it. Switch to another tab first." :
        IsSplitTab(tab) && IsTabPresented(tab) ? "It is showing in split view." :
        tab.IsPrivate ? "Private tabs don't sleep." :
        tab.IsPinned ? "Pinned tabs stay awake. Unpin it first." :
        tab.KeepAwake ? "Keep awake is on for it." :
        tab.IsFloatingMedia ? "It is playing in the floating player." :
        tab.IsAudioPlaying ? "It is playing sound." :
        CanSleepTabNow(tab) ? null : "It is busy or still starting. Try again in a moment.";

    private async Task SleepTabsNowAsync(BrowserTab[] targets)
    {
        var awake = new List<(BrowserTab Tab, string Reason)>();
        foreach (var tab in targets) if (!tab.IsDormant && await SleepTabNowAsync(tab) is { } reason) awake.Add((tab, reason));
        if (awake.Count == 0 || closed) return;
        ShowTabNote(awake[0].Tab, targets.Length == 1 ? "This tab stays awake" : awake.Count + " of " + targets.Length + " tabs stay awake",
            targets.Length == 1 ? awake[0].Reason : awake[0].Tab.DisplayTitle + ": " + awake[0].Reason);
    }

    private System.Windows.Controls.Primitives.Popup? tabNote;

    // A few words under the tab for five seconds. Never takes the keyboard.
    private void ShowTabNote(BrowserTab tab, string title, string text)
    {
        if (tabNote is { } old) old.IsOpen = false;
        if (closed || !IsVisible || WindowState == WindowState.Minimized ||
            (tab.IsVertical ? VerticalTabHeaders : TabHeaders).ItemContainerGenerator.ContainerFromItem(tab) is not FrameworkElement { IsVisible: true } header) return;
        var note = new System.Windows.Controls.Primitives.Popup { Child = MakeTabNote(title, text), PlacementTarget = header, StaysOpen = true, AllowsTransparency = true, Focusable = false, Resources = Resources,
            Placement = tab.IsVertical ? System.Windows.Controls.Primitives.PlacementMode.Right : System.Windows.Controls.Primitives.PlacementMode.Bottom,
            VerticalOffset = tab.IsVertical ? 0 : 4, HorizontalOffset = tab.IsVertical ? 6 : 0 };
        tabNote = note; note.IsOpen = true;
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        timer.Tick += (_, _) => note.IsOpen = false;
        note.Closed += (_, _) => { timer.Stop(); if (tabNote == note) tabNote = null; };
        note.Child.MouseLeftButtonDown += (_, _) => note.IsOpen = false;
        timer.Start();
    }

    private Border MakeTabNote(string title, string text)
    {
        var words = new StackPanel { MaxWidth = 280 };
        var head = FlyoutText(title); head.Margin = new Thickness(0, 0, 0, 2); head.FontSize = 13; head.FontWeight = FontWeights.SemiBold; head.SetResourceReference(TextBlock.ForegroundProperty, "ChromeText");
        var body = FlyoutText(text); body.Margin = new Thickness(0); body.MaxHeight = 64; body.TextTrimming = TextTrimming.CharacterEllipsis;
        words.Children.Add(head); words.Children.Add(body);
        var note = new Border { Child = words, CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 9, 14, 10), BorderThickness = new Thickness(1) };
        note.SetResourceReference(Border.BackgroundProperty, "ChromePanel"); note.SetResourceReference(Border.BorderBrushProperty, "ChromeDivider");
        System.Windows.Automation.AutomationProperties.SetName(note, title + ". " + text);
        return note;
    }

    /// <summary>Null when it went to sleep, otherwise why it didn't.</summary>
    private async Task<string?> SleepTabNowAsync(BrowserTab tab)
    {
        if (WhyTabStaysAwake(tab) is { } why) return why;
        var browser = tab.Browser; var activity = tab.Activity!; var address = tab.Address; var epoch = tab.ActivationEpoch;
        try
        {
            var probe = await activity.ProbeAsync();
            if (!probe.CanSleep) return probe.Reason ?? "The page didn't answer. Try again in a moment.";
            if (WhyTabStaysAwake(tab) is { } changed) return changed;
            if (tab.Browser != browser || tab.Address != address || tab.ActivationEpoch != epoch ||
                tab.Activity != activity || !activity.IsReady || browser.IsLoading || activity.HasActiveDownloads || activity.HasAudioOrMediaActivity) return "The page changed while Corion was checking it. Try again.";
            return activity.TryCommitSleep(probe, () =>
            {
                tab.ScrollX = probe.ScrollX; tab.ScrollY = probe.ScrollY; tab.RestoreScroll = true;
                tab.IsDormant = true;
                DisposeTabBrowser(tab);
            }) ? null : "The page changed while Corion was checking it. Try again.";
        }
        catch (Exception error) { Trace.TraceWarning("Manual tab sleep skipped: {0}", error.Message); return "The page didn't answer. Try again in a moment."; }
    }

    private void ToggleTabSound(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is FrameworkElement { DataContext: BrowserTab tab }) SetTabsMuted([tab], !tab.IsMuted);
    }

    private void WakeTab(BrowserTab tab)
    {
        // A fast re-selection can precede the background disposal operation.
        // Retire the old HWND before replacing this container's child.
        if (pendingBrowserDisposals.TryGetValue(tab.Browser, out var dispose)) dispose();
        if (tab.IsDormant) tab.WakeCount++;
        tab.IsDormant = false;
        tab.PendingAddress = tab.Address;
        tab.HistorySuppressedAddress = tab.Address;
        var browser = CreateBrowser(tab.Session);
        tab.ReplaceBrowser(browser);
        AttachBrowser(tab, browser);
    }

    // Set while CloseTab closes the window after the user already agreed to stop its download.
    private bool downloadStopAccepted;

    protected override void OnClosing(CancelEventArgs e)
    {
        if (nativeWindowCloseCompleted) { base.OnClosing(e); return; }
        if (closingNativeViews) { e.Cancel = true; return; }
        if(!GuardModsIntent(Close)){e.Cancel=true;return;}
        if (clearingBrowsingData || HasBurningTabs)
        {
            closeAfterPurge = true;
            e.Cancel = true;
        }
        else if (!downloadStopAccepted &&
            services.Downloads.ActiveFileNames(tabs.SelectMany(tab => tab.DownloadSources).ToArray()) is { Length: > 0 } running)
        {
            // Closing the window stops its tabs' downloads. Ask first, as closing a tab does.
            var what = running.Length == 1 ? "\"" + running[0] + "\" is still downloading." : running.Length + " files are still downloading.";
            if (CorionMessageBox.Show(this, what + "\n\nClosing this window stops " + (running.Length == 1 ? "the download" : "the downloads") + ". Close it anyway?",
                    "Close window?", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) e.Cancel = true;
        }
        base.OnClosing(e);
        if (e.Cancel) return;

        // A parent HWND must stay alive while its asynchronous CEF child is
        // being created/closed. DestroyWindow during that interval can hit a
        // native Chrome CHECK on CrBrowserMain, even with a single tab.
        e.Cancel = true;
        closingNativeViews = true;
        // Snapshot launch: the last normal window leaves its exact picture for the next start.
        if (!IsPrivateWindow && application.BrowserWindows.Count(window => !window.IsPrivateWindow) <= 1)
            StartupSnapshot.SaveOrClear(this, keep: settings.Current.StartupBehavior == "restore" && !ProfileRules.HasPin(ProfileRules.KeyFor(ProfilePaths.CurrentId)));
        RefreshMusicWatchVisibility();
        WatchOwnerState(this, EventArgs.Empty);
        _ = CloseNativeWindowAsync();
    }

    private async Task CloseNativeWindowAsync()
    {
        var wasEnabled = IsEnabled;
        var closingTabs = tabs.ToArray();
        var dormant = closingTabs.Where(tab => tab.IsDormant).ToHashSet();
        IsEnabled = false;
        try
        {
            // Leave the Closing call first. With no tabs left (the last tab was burned or moved away) nothing
            // below waits, so Close() would run inside the first Close() and throw "while a Window is closing",
            // which kept an empty window open with a "Chromium is still finishing" message.
            await Dispatcher.Yield(DispatcherPriority.Normal);
            SaveSessionSnapshot();
            if (!await UserLetsPagesCloseAsync(closingTabs))
            {
                // The user chose to stay: keep the window as it is, with no error.
                closingNativeViews = false;
                closedAllTabs = false;
                IsEnabled = wasEnabled;
                return;
            }
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            await Task.WhenAll(closingTabs.Select(tab => CloseNativeWindowViewAsync(tab, timeout.Token)));
            nativeWindowCloseCompleted = true;
            closingNativeViews = false;
            Close();
        }
        catch (Exception error)
        {
            closingNativeViews = false;
            closedAllTabs = false;
            IsEnabled = wasEnabled;
            // Never destroy a host whose native creation/close is unresolved.
            // Recreate views already retired in this attempt so the retained
            // window remains usable and a later close can be retried.
            foreach (var tab in closingTabs.Where(tab => !dormant.Contains(tab) &&
                tabs.Contains(tab) && tab.Browser.IsDisposed && tab.AllBrowsersClosed.IsCompletedSuccessfully))
                WakeTab(tab);
            RefreshWorkspaceViews();
            CrashLog.Write("Native window close did not finish", error);
            CorionMessageBox.Show(this, "Chromium is still finishing a browser operation. This window was kept open. Try closing it again shortly.",
                "Corion", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private async Task CloseNativeWindowViewAsync(BrowserTab tab, CancellationToken cancellationToken)
    {
        var browser = tab.Browser;
        if (!browser.IsDisposed && !tab.BrowserClosed.Task.IsCompleted && browser is TabWebBrowser { NativeCreationRequested: true } view)
        {
            await view.WaitForNativeCreationAsync(cancellationToken);
            if (view.SupportsExtensions && !tab.BrowserClosed.Task.IsCompleted)
            {
                // Chrome style closes its native child asynchronously. Request
                // closure without disposing the borrowed browser/host wrappers,
                // then retain the WPF host until OnBeforeClose confirms it.
                browser.GetBrowser().CloseBrowser(true);
                await tab.BrowserClosed.Task.WaitAsync(cancellationToken);
            }
        }
        DisposeTabBrowser(tab, defer: false);
        await tab.AllBrowsersClosed.WaitAsync(cancellationToken);
    }
}
