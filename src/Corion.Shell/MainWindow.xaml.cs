using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using CefSharp;
using CefSharp.Handler;
using CefSharp.Wpf.HwndHost;

namespace Corion.Shell;

public partial class MainWindow : Window
{
    public bool AnimateLoading => SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;
    public const string DefaultSearchEndpoint = NavigationRouter.DefaultSearchEndpoint;
    private readonly string startAddress;
    private readonly Uri startPage;
    private readonly string privateStartAddress;
    private readonly ObservableCollection<BrowserTab> tabs = [];
    private readonly App application;
    private readonly BrowserServices services;
    private readonly TrackerProtection protection;
    private readonly List<BookmarkEntry> bookmarks;
    private readonly SettingsStore settings;
    private readonly TabSessionFactory sessionFactory;
    private readonly HashSet<TabSession> ownedSessions = [];
    private readonly string settingsAddress;
    private BrowserTab? activeTab;
    private int protectionUpdatePending;
    private static readonly DependencyPropertyDescriptor BrowserAddressDescriptor =
        DependencyPropertyDescriptor.FromProperty(ChromiumWebBrowser.AddressProperty, typeof(ChromiumWebBrowser));
    private static readonly DependencyPropertyDescriptor BrowserTitleDescriptor =
        DependencyPropertyDescriptor.FromProperty(ChromiumWebBrowser.TitleProperty, typeof(ChromiumWebBrowser));

    public MainWindow(string startAddress, bool isPrivateWindow = false, bool restoreStartup = true, string? initialAddress = null,
        bool createInitialTab = true)
    {
        application = (App)Application.Current;
        services = application.Services;
        sessionFactory = services.Sessions;
        protection = services.Protection;
        bookmarks = services.Bookmarks;
        settings = services.Settings;
        searchHistory = services.SearchHistory;
        loginVault = services.Logins;
        IsPrivateWindow = isPrivateWindow;
        this.startAddress = startAddress;
        startPage = new Uri(startAddress);
        privateStartAddress = new Uri(Path.Combine(AppContext.BaseDirectory, "Pages", "private.html")).AbsoluteUri;
        settingsAddress = new Uri(Path.Combine(AppContext.BaseDirectory, "Pages", "settings.html")).AbsoluteUri;
        StartupTrace.Mark("ctor: services");
        InitializeComponent();
        // Benchmarks only: CORION_WINDOW_AT=x,y opens the window at that spot (test runs on a second monitor).
        if (Environment.GetEnvironmentVariable("CORION_WINDOW_AT") is { } windowAt && windowAt.Split(',') is [var atX, var atY] &&
            double.TryParse(atX, System.Globalization.CultureInfo.InvariantCulture, out var windowX) && double.TryParse(atY, System.Globalization.CultureInfo.InvariantCulture, out var windowY))
        {
            WindowStartupLocation = WindowStartupLocation.Manual; Left = windowX; Top = windowY;
            // Tests while someone is typing elsewhere: open without taking the keyboard.
            if (Environment.GetEnvironmentVariable("CORION_NO_ACTIVATE") == "1") ShowActivated = false;
        }
        StartupTrace.Mark("ctor: InitializeComponent (XAML)");
#if DEBUG
        StartTestRender();
#endif
        InitializeWorkspace();
        StartupTrace.Mark("ctor: Workspace");
        InitializeTabSelection();
        InitializeBrowserTools();
        StartupTrace.Mark("ctor: TabSelection+BrowserTools");
        InitializeAppearance();
        StartupTrace.Mark("ctor: Appearance");
        InitializeToolbarDrag();
        InitializeProfileSwitcher();
        ListenForRefusals();
        StartupTrace.Mark("ctor: ToolbarDrag+ProfileSwitcher");
        InitializeShortcutMedia();
        StartupTrace.Mark("ctor: ShortcutMedia");
        InitializeBrowserPresentationBackground();
        StartupTrace.Mark("ctor: PresentationBackground");
        StateChanged += (_, _) => RefreshStartPageVisibility();
        IsVisibleChanged += (_, _) => RefreshStartPageVisibility();
        Activated += (_, _) => { RefreshStartPageVisibility(); RefreshExtensionPins(); };
        SizeChanged += (_, _) => { RefreshProfileSwitcherLayout(); RefreshExtensionPinSpace(); RefreshSideToolWidths(); };
        VerticalSidebar.SizeChanged += (_,_) => { if(modsEditTab is not null) PublishModsEditor(); };
        BrowserToolsGrid.SizeChanged += (_, _) => RefreshSideToolWidths();
        Deactivated += (_, _) => { CancelHomepageSuggestions(); RefreshStartPageVisibility(); };
        InitializeToolbarPopups();
        StartupTrace.Mark("ctor: ToolbarPopups");
        InitializePageTools();
        InitializeDownloadsPanel();
        StartupTrace.Mark("ctor: PageTools+Downloads");
        InitializeAddressBar();
        StartupTrace.Mark("ctor: AddressBar");
        InitializeLogins();
        InitializeResearchTrails();
        InitializeWatches();
        StartupTrace.Mark("ctor: Logins+Trails+Watches");
        InitializeRailPresentation();
        services.HistoryLock.Changed += HistoryLockChanged;
        InitializeTabSearch();
        StartupTrace.Mark("ctor: Rail+TabSearch");
        normalChrome = WindowChrome.GetWindowChrome(this);
        TabHeaders.ItemsSource = tabStripEntries;
        tabs.CollectionChanged += (_, _) => QueueTabGroupRefresh();
        InitializeSharedUserData();
        services.Taskbar.Changed += TaskbarStoreChanged;
        protection.StateChanged += QueueProtectionUpdate;
        protection.Engine.StatusChanged += QueueShieldEngineStatus;
        settings.Changed += ApplyNativePreferences;
        StartupTrace.Mark("ctor: SharedUserData");
        ApplyNativePreferences();
        StartupTrace.Mark("ctor: ApplyNativePreferences");
        LocationChanged += (_, _) => CloseAllPopups();
        if (createInitialTab)
        {
            if (restoreStartup && !IsPrivateWindow) RestoreStartupTabs();
            else AddTab(initialAddress);
        }
        StartupTrace.Mark("ctor: first tabs");
        StartHibernationTimer();
        StartTabFreezeTimer();
        StartCoveredFreeze();
        UpdateProtection();
        InitializeReleaseAnnouncement();
        InitializeModsEditorGeometry();
        StartupTrace.Mark("ctor: timers+announcement+mods");
        Loaded += (_, _) => MaybeShowBrowserSetup();
        Loaded += (_, _) => RunSetupImportRequest();
    }

    private bool IsNormalStartPage(string? address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.IsFile &&
        string.Equals(uri.Host, startPage.Host, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(uri.LocalPath, startPage.LocalPath, StringComparison.OrdinalIgnoreCase);

    private bool IsPrivateStartPage(string? address) => SameLocalPage(address, privateStartAddress);
    private bool IsStartPage(string? address) => IsNormalStartPage(address) || IsPrivateStartPage(address);
    private string StartAddressFor(BrowserTab tab) => tab.IsPrivate ? privateStartAddress : startAddress;
    private string ResolveTabAddress(string address, bool isPrivate)
    {
        var resolved = ResolveInternalAddress(address);
        return IsStartPage(resolved) ? isPrivate ? privateStartAddress : startAddress : resolved;
    }

    private BrowserTab? AddTab(string? address = null, bool select = true, bool isPrivate = false,
        string? sessionId = null, bool pinned = false, bool keepAwake = false, bool allowDuringPurge = false, bool isVertical = false,
        bool dormant = false, string? trailOpener = null)
    {
        if (closed || closingNativeViews || (clearingBrowsingData && !allowDuringPurge)) return null;
        if (!GuardModsIntent(() => AddTab(address, select, isPrivate, sessionId, pinned, keepAwake, allowDuringPurge, isVertical, dormant, trailOpener))) return null;
        isPrivate |= IsPrivateWindow;
        if (isPrivate && ProfileRules.Refuses("private")) return null;
        var resolvedAddress = ResolveTabAddress(address ?? startAddress, isPrivate);
        if (isPrivate && (ExtensionSupport.IsManagerPage(resolvedAddress) || ExtensionSupport.IsExtensionPage(resolvedAddress)))
        {
            application.OpenExtensionManager();
            return null;
        }
        TabSession session;
        try { session = sessionFactory.Create(isPrivate, sessionId); }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            CrashLog.Write("Tab profile could not be opened", failure);
            if (!dormant)
                CorionMessageBox.Show("The browsing profile could not be opened. " + failure.Message,
                    "Corion", MessageBoxButton.OK, MessageBoxImage.Warning);
            return null;
        }
        ownedSessions.Add(session);
        var browser = CreateBrowser(session);
        var tab = new BrowserTab(browser, session)
        {
            Title = isPrivate && IsPrivateStartPage(resolvedAddress) ? "Private Tab · Corion" : "New tab",
            Address = resolvedAddress,
            PendingAddress = resolvedAddress,
            IsPinned = pinned,
            IsVertical = isVertical |= IsSideTabsLayout(settings.Current.BrowserLayout),
            KeepAwake = keepAwake
        };
        if (dormant)
        {
            // This view has never joined a loaded visual tree or created an
            // HWND. Keep only its header/session until explicitly selected.
            tab.IsDormant = tab.BrowserClosing = true;
            browser.Dispose();
            tab.Container.Child = null;
            tab.BrowserClosed.TrySetResult();
        }
        else AttachBrowser(tab, browser);
        if (trailOpener is not null) BeginTrailRoot(tab, trailOpener);
        var insertion = isVertical ? pinned ? tabs.Count(entry => !entry.IsVertical || entry.IsPinned) : tabs.Count :
            pinned ? tabs.Count(entry => entry.IsPinned && !entry.IsVertical) : tabs.Count(entry => !entry.IsVertical);
        tabs.Insert(insertion, tab);
        BrowserHost.Children.Add(tab.Container);
        if (select) SelectTab(tab, allowDuringPurge);
        return tab;
    }

    private ChromiumWebBrowser CreateBrowser(TabSession session)
    {
        var browser = new TabWebBrowser()
        {
        SupportsExtensions = !session.IsPrivate,
        // Leave the constructor URL empty: CEF creates an initial empty
        // document, whose history entry the first native navigation replaces.
        // A committed file bootstrap cannot script-navigate to Chrome WebUI.
        Title = "New tab",
        RequestContext = session.Context,
        KeyboardHandler = new ShellKeyboardHandler(this),
        MenuHandler = new HomepageMenuHandler(IsStartPage),
        FocusHandler = new AddressFocusHandler(this),
        Visibility = Visibility.Hidden
        };
        browser.RequestHandler = protection.CreateRequestHandler(session.IsPrivate ? session.SessionId : null,
            browser.RecordNavigationStarting, (address, transition) => CancelBlockedSite(address) || CancelModsNavigation(browser,address) || CancelHomepageReload(address,transition),
            (address, transition, redirect, gesture) => ObserveTrailNavigation(browser, session.IsPrivate, address, transition, redirect, gesture),
            services.DownloadRules.ObserveInitiator,
            address => browser.PrepareShieldDocument?.Invoke(address) ?? Task.CompletedTask,
            (url, disposition, _) => OpenLinkInNewTab(browser, session.IsPrivate, url, disposition),
            (status, code, words) => PageEnded(browser, status, code, words),
            (origin, proxy, host, port, callback) => RequestHttpSignIn(browser, origin, proxy, host, port, callback));
        return browser;
    }

    /// <summary>
    /// Ctrl+click, Ctrl+Shift+click, middle-click and Ctrl+U: open a Corion tab
    /// in this window instead of Chromium's own bare window (QA COR-012).
    /// Runs on CEF's UI thread; returns true when Corion handled the link.
    /// </summary>
    private bool OpenLinkInNewTab(ChromiumWebBrowser source, bool isPrivate, string url, WindowOpenDisposition disposition)
    {
        if (disposition is not (WindowOpenDisposition.NewForegroundTab or WindowOpenDisposition.NewBackgroundTab or
            WindowOpenDisposition.NewWindow or WindowOpenDisposition.NewPopup)) return false;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https" or "file" or "view-source")) return true;
        var select = disposition != WindowOpenDisposition.NewBackgroundTab;
        QueueUi(() =>
        {
            var opener = tabs.FirstOrDefault(tab => tab.Browser == source);
            if (clearingBrowsingData || opener is null || opener.IsBurning || opener.BrowserClosing) return;
            AddTab(url, select, isPrivate, trailOpener: ObservedTrailNode(opener));
        });
        return true;
    }

    private void AttachBrowser(BrowserTab tab, ChromiumWebBrowser browser)
    {
        browser.MenuHandler = new PageContextMenuHandler(this, tab, OpenInspector, OpenWebsitePanel);
        PrepareBrowserPresentation(tab, browser, tab.PendingAddress ?? tab.Address);
        // Page first (29 Nov 2026): a web address is handed to Chromium with the view itself, so it starts
        // loading as the view is created instead of after a "ready" round trip through the UI thread.
        // Navigate() still runs on native-ready (trails, history, popups) but skips the second Load.
        if (browser is TabWebBrowser early && !early.NativeCreationRequested && tab.PendingAddress is string first &&
            Uri.TryCreate(first, UriKind.Absolute, out var firstUri) && firstUri.Scheme is "http" or "https")
        {
            early.CreationAddress = first;
            browser.Address = first;
        }
        var detached = 0;
        var documentOwner = services.Documents.Attach(tab.Session.SessionId);
        var permissionHandler = CreatePermissionHandler((TabWebBrowser)browser, tab.Session);
        browser.PermissionHandler = permissionHandler;
        bool CanUseView() => Volatile.Read(ref detached) == 0 && IsCurrentBrowser(tab, browser);
        browser.LifeSpanHandler = new ShellLifeSpanHandler(this, tab, tab.BrowserClosed);
        browser.JsDialogHandler = new ShellJsDialogHandler(this, tab);
        var activity = new TabActivityGuard(browser, services.Downloads, tab.IsPrivate, downloadWindowScope);
        tab.DownloadSources.Add(activity.DownloadSource);
        var pageFilter = new BravePageFilter(browser, protection, tab.IsPrivate ? tab.Session.SessionId : null);
        tab.PageFilter = pageFilter;
        if (browser is TabWebBrowser shieldView) shieldView.PrepareShieldDocument = pageFilter.PrepareMainDocumentAsync;
        tab.Activity = activity;
        var detachIdentity = InitializeTabIdentity(tab, browser);
        browser.FindHandler = new PageFindHandler(this, tab, browser);
        browser.DownloadHandler = activity.DownloadHandler;
        tab.TitleChangedHandler = (_, _) =>
        {
            if (CanUseView() && !IsBootstrapAddress(browser.Address) && !string.IsNullOrWhiteSpace(browser.Title))
                tab.Title = browser.Title;
        };
        BrowserTitleDescriptor.AddValueChanged(browser, tab.TitleChangedHandler);
        tab.AddressChangedHandler = (_, _) =>
        {
            if (!CanUseView() || tab.IsBurning) return;
            if (browser is TabWebBrowser documentView)
                services.Documents.UpdateAddress(tab.Session.SessionId, browser.Address, documentView.NativeNavigationVersion, documentOwner);
            InvalidateTabPreview(tab);
            tab.Address = tab.PendingAddress ?? browser.Address;
            if (tab.TaskbarDocumentAddress is not null && !SamePresentationAddress(tab.TaskbarDocumentAddress, tab.Address))
                tab.TaskbarDocumentAddress = null;
            tab.Session.TrackAddress(tab.Address);
            if (!IsBootstrapAddress(browser.Address))
                _ = TryRevealBrowserAsync(tab, browser, committedNavigation: true);
            RefreshTabSearchResults();
            RelockSettingsHistory(tab, send: false);
            RelockResearch(tab);
            RetireUpdatesView(tab);
            tab.SettingsDocumentId = null;
            if (!browser.IsLoading) RestoreResearchHistoryCursor(tab, browser);
            if (!closed && activeTab == tab)
            {
                Title = WindowTitle(tab);
                CloseAllPopups();
                ResetDashboardContext();
                UpdateAddressIndicators();
                UpdateAddressText();
                if (!browser.IsLoading) PublishDashboardPreferences(tab);
            }
        };
        BrowserAddressDescriptor.AddValueChanged(browser, tab.AddressChangedHandler);
        async Task InitializeActivityAsync()
        {
            if (!CanUseView() || tab.IsBurning) return;
            try { await activity.InitializeAsync(); }
            catch (Exception error) { System.Diagnostics.Trace.TraceWarning("Activity tracking unavailable: {0}", error.Message); }
            // Timed out after the page already finished loading: no later load
            // would retry it, so retry now (TryRetryAfterTimeout caps attempts).
            if (CanUseView() && !tab.IsBurning && !browser.IsLoading && activity.TryRetryAfterTimeout())
            { await InitializeActivityAsync(); return; }
            if (CanUseView() && browser is TabWebBrowser view)
                view.RecordStartupPhase("activity-observation", activity.IsReady);
        }
        async Task InitializePageFilteringAsync()
        {
            if (!CanUseView() || tab.IsBurning) return;
            try { await pageFilter.InitializeAsync(); }
            catch (Exception error) { CrashLog.Write("Shield page filtering unavailable", error); }
            if (!CanUseView() || tab.IsBurning) return;
            if (browser is TabWebBrowser view) view.RecordStartupPhase("page-filter-observation", pageFilter.IsReady);
            if (activeTab == tab) UpdateProtection();
        }
        EventHandler initialized = (_, _) => { StartupTrace.Mark("tab: initialized event (raw)"); QueueUi(() =>
        {
            if (!CanUseView() || !browser.IsBrowserInitialized || tab.IsBurning || tab.InitializationComplete) return;
            if (browser is TabWebBrowser view) view.RecordStartupPhase("native-ready", ready: true);
            // Native readiness is sufficient to navigate. CDP needs a live
            // renderer, so waiting for observers on an unused empty document
            // before the first load can exhaust their 8s and 15s timeouts.
            tab.InitializationComplete = true;
            if (activeTab == tab) RefreshExtensionPins();
            ApplyMute(tab);
            _ = InitializePageFilteringAsync();
            if (tab.PendingAddress is string pending) Navigate(tab, pending);
            RefreshZoomDisplay();
            RefreshReaderAvailability();
            // Neither task gates homepage rendering, typing or navigation.
            // Each observer retains its own timeout and conservative fallback.
            _ = InitializeActivityAsync();
        }); };
        DependencyPropertyChangedEventHandler visibilityChanged = (_, _) =>
        {
            if (CanUseView()) RefreshStartPageVisibility();
            if (CanUseView() && browser.IsVisible && keyboardFocusTarget == tab)
                QueueUi(TryFocusRequestedTab, DispatcherPriority.Input);
        };
        EventHandler<LoadingStateChangedEventArgs> loading = (_, e) =>
        {
            var isLoading = e.IsLoading;
            QueueUi(() =>
            {
                if (!CanUseView() || tab.IsBurning) return;
                tab.IsLoading = isLoading;
                if (isLoading) InvalidateTabPreview(tab);
                if (isLoading && activeTab == tab) ElasticMemoryCap.PageLoading(); // no memory limits while a page is built
                if (!isLoading)
                {
                    if (activeTab == tab) ElasticMemoryCap.PageSettled();
                    NavigatePendingBootstrap(tab, browser);
                    RestoreResearchHistoryCursor(tab, browser);
                    _ = TryRevealBrowserAsync(tab, browser, completedAddress: browser.Address);
                    ScheduleTabPreview(tab);
                    // Observer timed out on a busy start: try again now the page is idle.
                    if (tab.InitializationComplete && activity.TryRetryAfterTimeout()) _ = InitializeActivityAsync();
                }
                if (activeTab != tab) return;
                UpdateAddressIndicators();
                if (!isLoading && IsNormalStartPage(browser.Address) && dashboardDocumentId is null)
                    PublishDashboardPreferences(tab);
            }, DispatcherPriority.Loaded);
        };
        EventHandler<FrameLoadStartEventArgs> frameStart = (_, e) =>
        {
            if (Volatile.Read(ref detached) != 0 || !e.Frame.IsMain) return;
            var loadingAddress = e.Url;
            StartupTrace.Mark(IsBootstrapAddress(loadingAddress) ? "tab: load start (bootstrap)" : "tab: load start (page)");
            permissionHandler.CancelPending();
            QueueUi(() => draftCaptures.Remove(tab));
            services.ReleaseUpdates.RetireDocument(tab.Session.SessionId);
            if (browser is TabWebBrowser documentView)
                services.Documents.Commit(tab.Session.SessionId, loadingAddress, documentView.NativeNavigationVersion, documentOwner);
            tab.Session.TrackAddress(loadingAddress);
            QueueUi(() =>
            {
                if (!CanUseView() || tab.IsBurning) return;
                tab.TaskbarDocumentAddress = null;
                CancelShortcutIconRequests(tab);
                CancelShortcutMediaRequests(tab);
                CancelHomepageSuggestions(tab);
                if (!IsBootstrapAddress(loadingAddress))
                {
                    PrepareBrowserPresentation(tab, browser, loadingAddress);
                    _ = TryRevealBrowserAsync(tab, browser, completedAddress: loadingAddress, committedNavigation: true);
                }
                RelockSettingsHistory(tab, send: false);
                RelockResearch(tab);
                RetireUpdatesView(tab);
                tab.SettingsDocumentId = null;
                tab.ExtensionManagerDocumentId = null;
                RetirePageTools(tab);
                if (activeTab != tab) return;
                CloseAllPopups();
                ResetDashboardContext();
                UpdateDashboardAvailability();
            }, DispatcherPriority.Loaded);
        };
        EventHandler<FrameLoadEndEventArgs> frameEnd = (_, e) =>
        {
            if (Volatile.Read(ref detached) != 0) return;
            if (e.Frame.IsMain) StartupTrace.Mark("tab: load end (main frame)");
            if (e.Frame.IsMain) StartupSnapshot.PageLoaded();
            var loadedAddress = e.Url;
            var httpStatus = e.HttpStatusCode;
            // Translate Corion's own pages in the frame that just loaded (no wait for the UI thread).
            if (e.Frame.IsMain && e.Frame.IsValid && IsCorionPage(loadedAddress) && LanguageWasUsed)
                e.Frame.ExecuteJavaScriptAsync(UiText.PageScript());
            if (e.Frame.IsMain) QueueUi(() =>
            {
                if (!CanUseView() || tab.IsBurning) return;
                if (IsBootstrapAddress(loadedAddress))
                {
                    NavigatePendingBootstrap(tab, browser);
                    return;
                }
                if (tab.RestoreScroll && tab.InitializationComplete && tab.PendingAddress is null &&
                    browser.Address != "about:blank" && !IsStartPage(browser.Address) && !IsSettingsPage(browser.Address))
                {
                    tab.RestoreScroll = false;
                    browser.ExecuteScriptAsync("window.scrollTo(" + tab.ScrollX.ToString(CultureInfo.InvariantCulture) +
                        "," + tab.ScrollY.ToString(CultureInfo.InvariantCulture) + ");");
                }
                ApplyDashboardAppearance(tab);
                if (SamePresentationAddress(browser.Address, loadedAddress)) ApplyNavigationZoom(tab, browser);
                RefreshReaderAvailability();
                ExtensionManagerPageLoaded(tab, browser, loadedAddress);
                InstallLoginObserver(tab, browser, loadedAddress);
                InstallCardObserver(tab, browser, loadedAddress);
                InstallMediaObserver(tab, browser, loadedAddress);
                RecordTaskbarVisit(tab, browser, loadedAddress, httpStatus);
                _ = CommitResearchNavigationAsync(tab, browser, loadedAddress, httpStatus);
                _ = TryRevealBrowserAsync(tab, browser, completedAddress: loadedAddress);
                if(tab==modsEditTab) PublishModsEditor();
                _ = RefreshBackAvailabilityAsync(tab, browser);
            }, DispatcherPriority.Loaded);
            if (e.Frame.IsMain && IsNormalStartPage(e.Url)) QueueUi(() =>
            {
                if (!CanUseView() || tab.IsBurning) return;
                UpdateDashboard(tab);
                if (activeTab != tab) return;
                PublishDashboardPreferences(tab);
                UpdateDashboardAvailability();
            }, DispatcherPriority.Loaded);
        };
        EventHandler<LoadErrorEventArgs> loadError = (_, e) =>
        {
            if (Volatile.Read(ref detached) != 0 || !e.Frame.IsMain || e.ErrorCode == CefErrorCode.Aborted) return;
            var failedAddress = e.FailedUrl;
            var errorCode = e.ErrorCode;
            var failedVersion = (browser as TabWebBrowser)?.NativeNavigationVersion;
            QueueUi(() =>
            {
                if (CanUseView() && SamePresentationAddress(browser.Address, failedAddress)) tab.TaskbarDocumentAddress = null;
                // Chrome-style views report the error before the failed address is committed (Address is still
                // empty, or the previous page), so an address match never held and Corion's error page with Retry
                // never showed (found 29 Nov 2026). The navigation counter already proves no newer visit started.
                if (!CanUseView() || tab.IsBurning || browser is not TabWebBrowser view ||
                    view.NativeNavigationVersion != failedVersion ||
                    tab.PendingAddress is { } pending && !SamePresentationAddress(pending, failedAddress)) return;
                if (view.Presentation.TryComplete(view.Presentation.Version, "load-error"))
                    browser.Visibility = Visibility.Visible;
                ShowNavigationError(tab, browser, failedAddress, errorCode);
            }, DispatcherPriority.Loaded);
        };
        // Messages from pages: CefSharp's own .NET page-process side (JavascriptMessageReceived) or, with page
        // processes running without .NET, the DevTools bridge (PageScriptBridge). Both report the frame address
        // and whether it is the main frame from the browser side.
        void PageMessage(string frameUrl, bool isMain, object? payload)
        {
            // Only the bundled main frame may ask the native shell to navigate.
            if (Volatile.Read(ref detached) != 0 || !isMain ||
                payload is not IDictionary<string, object> message ||
                !message.TryGetValue("type", out var messageType) ||
                messageType is not string type) return;
            if(type.StartsWith("corion.mods.",StringComparison.Ordinal))
            {
                if(IsNormalStartPage(frameUrl)&&!tab.IsPrivate) ReceiveModsEditMessage(tab,browser,message);
                return;
            }
            if (type == "corion.card.submit") { ReceiveCardSubmission(tab, browser, frameUrl, message); return; }
            if (type == "corion.media.unsupported") { ReceiveUnsupportedMedia(tab, browser, frameUrl); return; }
            if (type == "corion.login.submit")
            {
                ReceiveLoginSubmission(tab, browser, frameUrl, message);
                return;
            }
            if (type == "corion.draft.capture")
            {
                ReceiveDraftMessage(tab, browser, message);
                return;
            }
            if (type == "corion.navigation.retry" && IsErrorPage(frameUrl))
            {
                ReceiveErrorRetry(tab, browser, frameUrl, message);
                return;
            }
            if (type == "corion.reader.ready" || type == "corion.reader.original")
            {
                ReceiveReaderMessage(tab, browser, frameUrl, type, message);
                return;
            }
            if (type == "corion.extensions.options" && ExtensionSupport.IsManagerPage(frameUrl))
            {
                ReceiveExtensionOptions(tab, browser, frameUrl, message);
                return;
            }
            if (IsHuntingPage(frameUrl))
            {
                ReceiveHuntingMessage(tab, browser, type, message);
                return;
            }
            if (IsResearchPage(frameUrl))
            {
                ReceiveResearchMessage(tab, browser, type, message);
                return;
            }
            if (!IsStartPage(frameUrl) && !IsSettingsPage(frameUrl)) return;
            if (type == "corion.presentation.ready")
            {
                if (!message.TryGetValue("documentId", out var idValue) || idValue is not string documentId ||
                    documentId.Length is 0 or > 80) return;
                var frameAddress = frameUrl;
                QueueUi(() =>
                {
                    if (CanUseView() && SamePresentationAddress(browser.Address, frameAddress))
                        _ = TryRevealBrowserAsync(tab, browser, documentId);
                }, DispatcherPriority.Loaded);
                return;
            }
            if (IsSettingsPage(frameUrl))
            {
                ReceiveSettingsMessage(tab, browser, type, message);
                return;
            }
            if (type == "corion.private.search" && IsPrivateStartPage(frameUrl))
            {
                ReceivePrivateHomepageSearch(tab, browser, message);
                return;
            }
            // Normal dashboard and history-backed suggestions stay scoped to
            // the normal start document. Private search uses its own guard.
            if (!IsNormalStartPage(frameUrl)) return;
            if (type == "corion.preferences")
            {
                ReceiveDashboardPreferences(tab, browser, message);
                return;
            }
            if (type.StartsWith("corion.shortcuts.", StringComparison.Ordinal))
            {
                ReceiveShortcutMediaMessage(tab, browser, message);
                return;
            }
            if (type is "corion.shortcut.icon" or "corion.shortcut.icon.cancel")
            {
                ReceiveShortcutIconMessage(tab, browser, message, type == "corion.shortcut.icon.cancel");
                return;
            }
            if (type is "corion.home.suggestions.request" or "corion.home.suggestions.cancel" or "corion.home.suggestions.submit")
            {
                HandleHomepageSuggestionMessage(tab, browser, type, message);
                return;
            }
            if (type == "corion.home.shield")
            {
                double Number(string name) => message.TryGetValue(name, out var value) && value is IConvertible number && Convert.ToDouble(number, System.Globalization.CultureInfo.InvariantCulture) is var read && double.IsFinite(read) ? Math.Clamp(read, 0, 20000) : 0;
                var (left, top, width, height) = (Number("x"), Number("y"), Number("width"), Number("height"));
                QueueUi(() => { if (CanUseView() && !tab.IsBurning && IsNormalStartPage(browser.Address)) OpenShieldFromPage(tab, left, top, width, height); });
                return;
            }
            if (type != "corion.navigate" || !message.TryGetValue("text", out var messageText) ||
                messageText is not string text) return;
            QueueUi(() =>
            {
                if (!CanUseView() || tab.IsBurning || !IsStartPage(browser.Address)) return;
                var target = ResolveNavigation(text);
                if (target is not null)
                {
                    RememberSubmittedSearch(tab, text);
                    Navigate(tab, target);
                }
            });
        }
        EventHandler<JavascriptMessageReceivedEventArgs> javascript = (_, e) =>
        {
            // Copy frame values here; CEF frame wrappers cannot outlive the callback.
            if (e.Frame.IsDisposed || !e.Frame.IsValid) return;
            PageMessage(e.Frame.Url, e.Frame.IsMain, e.Message);
        };
        var scriptBridge = new PageScriptBridge(browser, PageMessage);
        browser.IsBrowserInitializedChanged += initialized;
        browser.IsVisibleChanged += visibilityChanged;
        browser.LoadingStateChanged += loading;
        browser.FrameLoadStart += frameStart;
        browser.FrameLoadStart += ChromeWebStoreCompat.OnFrameLoadStart; // QA COR-033
        var searchAdSession = tab.IsPrivate ? tab.Session.SessionId : null;
        browser.FrameLoadStart += (_, e) => SearchAdShield.Apply(e, services.Protection, searchAdSession); // Shield on every search engine
        browser.FrameLoadEnd += frameEnd;
        browser.LoadError += loadError;
        browser.JavascriptMessageReceived += javascript;
        var addressChanged = tab.AddressChangedHandler;
        var titleChanged = tab.TitleChangedHandler;
        tab.DetachBrowserEvents = () =>
        {
            if (Interlocked.Exchange(ref detached, 1) != 0) return;
            services.Documents.Invalidate(tab.Session.SessionId, documentOwner);
            permissionHandler.Dispose();
            draftCaptures.Remove(tab);
            if (tab.IsPrivate) services.SitePermissions.ForgetPrivate(tab.Session.SessionId);
            ClosePhoneHandoff(tab);
            RetireResearchView(tab);
            RetireUpdatesView(tab);
            CancelShortcutIconRequests(tab);
            CancelShortcutMediaRequests(tab);
            CancelHomepageSuggestions(tab);
            detachIdentity();
            pageFilter.Dispose();
            scriptBridge.Dispose();
            if (browser is TabWebBrowser closingShieldView) closingShieldView.PrepareShieldDocument = null;
            if (ReferenceEquals(tab.PageFilter, pageFilter)) tab.PageFilter = null;
            browser.IsBrowserInitializedChanged -= initialized;
            browser.IsVisibleChanged -= visibilityChanged;
            browser.LoadingStateChanged -= loading;
            browser.FrameLoadStart -= frameStart;
            browser.FrameLoadEnd -= frameEnd;
            browser.LoadError -= loadError;
            browser.JavascriptMessageReceived -= javascript;
            BrowserAddressDescriptor.RemoveValueChanged(browser, addressChanged);
            BrowserTitleDescriptor.RemoveValueChanged(browser, titleChanged);
        };
    }

    private bool IsCurrentBrowser(BrowserTab tab, ChromiumWebBrowser browser) =>
        !closed && !closingNativeViews && !tab.BrowserClosing && !browser.IsDisposed && tab.Browser == browser && tabs.Contains(tab);

    private BrowserTab? hideAfterNextFrame;

    private void HideAfterNextFrame(BrowserTab tab)
    {
        hideAfterNextFrame = tab;
        var frames = 0;
        var waitSince = System.Diagnostics.Stopwatch.StartNew();
        EventHandler? onRendering = null;
        onRendering = (_, _) =>
        {
            // A new tab (1 Dec 2026): its page stays hidden until it is ready (~0.8 s for the start page), and the
            // area under the old page was drawn late, so it flashed grey, then bare wallpaper, then the page. Keep the
            // old page up until the new page is shown (at most 1 s), then count the two frames.
            if (activeTab?.Browser is TabWebBrowser incoming && !incoming.IsDisposed &&
                (!incoming.IsBrowserInitialized || incoming.Visibility != Visibility.Visible) &&
                waitSince.ElapsedMilliseconds < 1000) return;
            if (++frames < 2) return; // the first callback comes before that frame is drawn
            CompositionTarget.Rendering -= onRendering;
            if (hideAfterNextFrame != tab) return;
            hideAfterNextFrame = null;
            if (!closed && activeTab != tab && tabs.Contains(tab) && splitLeft is null) SetTabPresented(tab, false);
        };
        CompositionTarget.Rendering += onRendering;
    }

    private void SelectTab(BrowserTab tab, bool allowDuringPurge = false)
    {
        if(tab!=modsEditTab&&!GuardModsIntent(()=>SelectTab(tab,allowDuringPurge)))return;
        if (closed || (clearingBrowsingData && !allowDuringPurge) || !tabs.Contains(tab) || tab.IsBurning || tab.IsTransferring || tab.BurnError is not null ||
            (tab.BrowserClosing && !tab.IsDormant)) return;
        if (!preserveTabSelection) SetSingleTabSelection(tab);
        if (tab.IsDormant) WakeTab(tab);
        WakePresentedSplitCompanion(tab);
        if (tab.Browser is TabWebBrowser readyView && !readyView.Presentation.IsWaiting) QueueDefaultSpeedMaintenance();
        if (activeTab != tab) CloseInspectorForTab(activeTab);
        if (splitLeft is not null && !IsSplitTab(tab)) EndSplitView();
        RevealTabGroup(tab);
        if (keyboardFocusTarget != tab) keyboardFocusTarget = null;
        CloseAllPopups();
        // Drag begins with selection too. Re-selecting the same retained view
        // needs no command rebinding, dashboard reset, or renderer state request.
        // Command identity also lets transfer recovery rebind a replacement view.
        if (activeTab == tab && tab.IsSelected && IsTabPresented(tab) &&
            ReferenceEquals(ForwardButton.Command, tab.Browser.ForwardCommand) &&
            ReloadButton.Command is null)
        {
            if (tab.Browser is TabWebBrowser { Presentation.IsWaiting: true }) _ = TryRevealBrowserAsync(tab, tab.Browser);
            RefreshWorkspaceViews();
            RefreshStartPageVisibility();
            return;
        }
        if (pageFullscreenTab is not null && pageFullscreenTab != tab) EndPageFullscreen(tellPage: true);
        var previous = activeTab;
        if (previous != tab) CancelHomepageSuggestions();
        if (findTab is not null && findTab != tab) CloseFind(false);
        ResetDashboardContext();
        if (previous is not null && previous != tab)
        {
            ScheduleTabPreview(previous);
            RelockSettingsHistory(previous);
            RelockResearch(previous);
            previous.LastActivatedUtc = DateTime.UtcNow;
            previous.IsSelected = false;
        }
        activeTab = tab;
        RefreshPalettePrivacy();
        RefreshWorkspacePrivacy();
        if (tab.IsPrivate) DisposeReadingLibrary();
        RefreshMusicPlaybackScope();
        WatchOwnerState(this, EventArgs.Empty);
        addressEditing = false;
        Title = WindowTitle(tab);
        tab.LastActivatedUtc = DateTime.UtcNow;
        tab.ActivationEpoch++;
        tab.IsSelected = true;
        // The dedicated HwndHost stays attached and measured. Native host
        // visibility switches without CefSharp's WPF-hidden resize to zero.
        // Browser.Visibility remains governed by presentation readiness.
        SetTabPresented(tab, true);
        if (hideAfterNextFrame == tab) hideAfterNextFrame = null;
        ScheduleTabPreview(tab);
        if (previous is not null && previous != tab)
        {
            // The old page stays up until the new state has been drawn: hiding its window first left that area
            // unpainted (grey) for 2-3 frames, because Corion's window is drawn in software.
            if (splitLeft is null && IsTabPresented(previous)) HideAfterNextFrame(previous);
            else SetTabPresented(previous, false);
        }
        RefreshWorkspaceViews();
        if (tab.Browser is TabWebBrowser { Presentation.IsWaiting: true }) _ = TryRevealBrowserAsync(tab, tab.Browser);
        RefreshStartPageVisibility();
        SendSettingsSnapshot(tab, includeHistory: true);
        SendResearchSnapshot(tab);
        SendHuntingSnapshot(tab);
        BackButton.Command = null;
        ForwardButton.Command = tab.Browser.ForwardCommand;
        ReloadButton.Command = null;
        UpdateAddressText(force: true);
        RefreshPrivateIndicator();
        RefreshExtensionPins();
        UpdateAddressIndicators();
        RefreshZoomDisplay();
        RefreshReaderAvailability();
        UpdateDashboard(tab);
        PublishDashboardPreferences(tab);
        KeepSelectedTabHeaderVisible(tab);
    }

    private void SelectTabClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: BrowserTab tab }) SelectTabFromPointer(tab);
    }

    private void NewTabClick(object sender, RoutedEventArgs e) => NewTab();

    private void NewTab()
    {
        if (clearingBrowsingData) return;
        if (isFullscreen) ChangeFullscreen(false);
        AddTab();
        FocusAddressBar();
    }

    private void CloseTabClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: BrowserTab tab }) CloseTab(tab);
    }

    private void CloseTab(BrowserTab tab)
    {
        if(!GuardModsIntent(()=>CloseTab(tab)))return;
        if (closed || clearingBrowsingData || !tabs.Contains(tab) || tab.IsBurning || tab.IsTransferring || tab.BurnError is not null) return;
        // A download belongs to the tab that started it: closing the tab stops it. Ask first.
        var stopAccepted = false;
        if (services.Downloads.ActiveFileNames(tab.DownloadSources) is { Length: > 0 } running)
        {
            var what = running.Length == 1 ? "\"" + running[0] + "\" is still downloading." : running.Length + " files are still downloading.";
            if (CorionMessageBox.Show(this, what + "\n\nClosing this tab stops the download. Close it anyway?",
                    "Close tab?", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            if (closed || clearingBrowsingData || !tabs.Contains(tab) || tab.IsBurning || tab.IsTransferring) return;
            stopAccepted = true;
        }
        if (tabs.Count > 1 && CanHoldClose(tab)) { _ = CloseTabAfterLeaveCheckAsync(tab, stopAccepted); return; }
        FinishCloseTab(tab, stopAccepted);
    }

    // stopAccepted: the user already said yes to stopping this tab's download, so a window close does not ask again.
    private void FinishCloseTab(BrowserTab tab, bool stopAccepted = false)
    {
        if (tabs.Count == 1)
        {
            // Use the normal window teardown so the final view stays attached
            // until disposal, cookies flush, and other windows remain open.
            // The user closed every tab: save this window empty so the next start opens fresh.
            closedAllTabs = true;
            downloadStopAccepted = stopAccepted;
            Close();
            downloadStopAccepted = false;
            if (!closed && !closingNativeViews && !nativeWindowCloseCompleted) closedAllTabs = false; // close was cancelled
            return;
        }
        RememberClosedTab(tab);
        researchViews.Remove(tab);
        tab.ReaderArticle = null; tab.ReaderToken = null;
        var index = tabs.IndexOf(tab);
        var selected = tab == activeTab;
        var wasActiveWindow = IsActive;
        var successor = tabs.Skip(index + 1).Concat(tabs.Take(index).Reverse())
            .FirstOrDefault(entry => !entry.IsBurning && entry.BurnError is null &&
                (!entry.BrowserClosing || entry.IsDormant));
        if (selected && successor is null)
        {
            // Failed/in-flight purges cannot receive focus or keep dead bindings.
            AddTab();
            selected = false;
        }
        RecordTaskbarClosed([tab]);
        RemoveTabFromWorkspace(tab);
        tabs.Remove(tab); if (tab.IsPrivate) privateTabsClosed++;
        if (selected) SelectTab(successor!);
        DisposeTabBrowser(tab);
        closingSessions[tab.Session] = ReleaseClosedSessionAsync(tab);
        SaveSessionSnapshot();
        if (wasActiveWindow) RestoreFocusAfterTabClose();
    }

    /// <summary>
    /// Destroying the focused page's native window hands keyboard focus to
    /// Windows, so Ctrl+T/Ctrl+W stopped working until a click (QA COR-005).
    /// Give focus back to the window and the tab that is now shown.
    /// </summary>
    private void RestoreFocusAfterTabClose()
    {
        void Restore()
        {
            if (closed || activeTab is not { } current) return;
            if (HwndSource.FromVisual(this) is not HwndSource source) return;
            var focus = GetNativeFocus();
            if (focus != 0 && (focus == source.Handle || IsChild(source.Handle, focus))) return;
            Activate();
            if (IsStartPage(current.Address) || current.Browser is not ChromiumWebBrowser view || !view.IsVisible) FocusAddressBar();
            else view.Focus();
        }
        QueueUi(Restore, DispatcherPriority.Input);
        // The native close can finish after the first check; check once more.
        QueueUi(Restore, DispatcherPriority.ContextIdle);
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsChild(nint parent, nint window);

    private void NavigateFromAddressBar(object sender, KeyEventArgs e)
    {
        if (HandleAddressSuggestionKey(e)) return;
        if (e.Key != Key.Enter || activeTab is null || clearingBrowsingData || activeTab.IsBurning || activeTab.BurnError is not null) return;
        e.Handled = true;
        var text = AddressSuggestionsPopup.IsOpen && AddressSuggestions.SelectedItem is AddressSuggestion entry
            ? entry.Query : AddressBar.Text;
        SubmitAddressText(text);
    }

    private void Navigate(BrowserTab tab, string address)
    {
        if(!GuardModsIntent(()=>Navigate(tab,address)))return;
        if (tab.BrowserClosing || tab.Browser.IsDisposed || tab.IsBurning) return;
        if (!IsErrorPage(address)) { tab.FailedAddress = null; tab.ErrorDocumentId = null; }
        address = ResolveTabAddress(address, tab.IsPrivate);
        BeginTrailRoot(tab);
        if (tab.IsPrivate && (ExtensionSupport.IsManagerPage(address) || ExtensionSupport.IsExtensionPage(address)))
        {
            application.OpenExtensionManager();
            return;
        }
        tab.Address = address;
        tab.Session.TrackAddress(address);
        if (activeTab == tab) CloseAllPopups();
        // CEF consumes the constructor address asynchronously; later navigation
        // must wait for native initialization instead of silently being dropped.
        tab.PendingAddress = address;
        if (!tab.Browser.IsBrowserInitialized || !tab.InitializationComplete) return;
        PrepareBrowserPresentation(tab, tab.Browser, address);
        // Native navigation works before a renderer JS context exists and can
        // open privileged chrome:// pages. The implicit initial empty document
        // contributes no extra Back entry; no history reset is necessary.
        if (tab.Browser is TabWebBrowser { CreationAddress: { } created } early)
        {
            early.CreationAddress = null;
            // Already loading since the view was created (see AttachBrowser).
            if (!string.Equals(created, address, StringComparison.Ordinal)) tab.Browser.Load(address);
        }
        else tab.Browser.Load(address);
        tab.PendingAddress = null;
    }

    private void NavigatePendingBootstrap(BrowserTab tab, ChromiumWebBrowser browser)
    {
        if (tab.InitializationComplete && IsBootstrapAddress(browser.Address) && tab.PendingAddress is string pending)
            Navigate(tab, pending);
    }

    private void QueueProtectionUpdate()
    {
        if (Interlocked.Exchange(ref protectionUpdatePending, 1) != 0) return;
        QueueUi(() =>
        {
            Interlocked.Exchange(ref protectionUpdatePending, 0);
            UpdateProtection();
            foreach (var tab in tabs) { UpdateDashboard(tab); SendSettingsSnapshot(tab); }
        });
    }

    private void UpdateDashboard(BrowserTab tab)
    {
        if (!IsCurrentBrowser(tab, tab.Browser) || !IsNormalStartPage(tab.Browser.Address) ||
            !tab.Browser.CorionCanRunScripts()) return;
        var stats = JsonSerializer.Serialize(new
        {
            trackersBlocked = protection.BlockedCount,
            protectionEnabled = protection.IsEnabled,
            // Short, so the chip never cuts it off (QA COR-018); the page adds details in its tooltip.
            protectionLabel = protection.IsEnabled ? "Corion Shield is on." : "Corion Shield is off."
        });
        ExecuteDashboardScript(tab, $"window.corionDashboard?.updateStats({stats});");
    }

    private void UpdateAddressIndicators()
    {
        var address = activeTab?.Browser.Address ?? string.Empty;
        var isWeb = Uri.TryCreate(address, UriKind.Absolute, out var uri) &&
            (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
        UpdateBookmarkIndicator();
        RefreshBookmarksBar();
        AddressLogo.ToolTip = IsStartPage(address) ? "Corion start page • bundled local file" :
            isWeb && uri!.Scheme == Uri.UriSchemeHttps ? "HTTPS address" :
            isWeb ? "HTTP address • connection is not encrypted" : "Internal or local page";
        UpdateProtection();
        UpdateDashboardAvailability();
        RefreshZoomDisplay();
        RefreshReaderAvailability();
        if (activeTab is { } currentTab) _ = RefreshBackAvailabilityAsync(currentTab, currentTab.Browser);
        RefreshReloadAvailability();
        UpdateAddressProgress();
        RefreshDrmHandoff(); // Open in Brave for DRM sites
    }

    private bool TryGetBookmarkAddress(out string address)
    {
        address = string.Empty;
        if (activeTab is not { BrowserClosing: false, IsBurning: false } tab ||
            tab.Browser.IsDisposed || clearingBrowsingData) return false;
        address = tab.Browser.Address;
        return Uri.TryCreate(address, UriKind.Absolute, out var uri) &&
            (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
    }

    private void UpdateBookmarkIndicator()
    {
        var canSave = TryGetBookmarkAddress(out var address);
        var saved = canSave && bookmarks.Any(item => item.Address == address);
        BookmarkButton.IsEnabled = canSave;
        BookmarkGlyph.Fill = saved ? Brushes.Gold : Brushes.Transparent;
        var action = saved ? "Edit bookmark" : "Bookmark page";
        BookmarkButton.ToolTip = UiText.T(canSave ? action : "Open a website to bookmark it"); // QA COR-029
        System.Windows.Automation.AutomationProperties.SetName(BookmarkButton, UiText.T(action));
        System.Windows.Automation.AutomationProperties.SetHelpText(BookmarkButton,
            saved ? "This page is saved. Click to edit its name, folder or remove it." :
            "Click to name and save this bookmark.");
    }

    private void ToggleBookmark(object sender, RoutedEventArgs e)
    {
        OpenBookmarkPopover();
    }

    private void ToggleDock(object sender, RoutedEventArgs e) => ShowNotesTray();

    // Opened from the ≡ menu the tray button is hidden: hang the tray under ≡, right-aligned, as Downloads does.
    private void ShowNotesTray()
    {
        var anchor = DockButton.IsVisible ? DockButton : MenuButton;
        NotesTray.PlacementTarget = anchor;
        NotesTray.HorizontalOffset = anchor == MenuButton ? MenuButton.ActualWidth - 340 : 0;
        ToggleToolbarPopup(NotesTray, anchor);
        if (NotesTray.IsOpen) NotesBox.Focus();
    }

    // The app menu (≡) is built in MainWindow.AppMenu.cs.

    private static void AddMenuItem(ItemsControl menu, string header, string gesture, Action action, bool enabled = true)
    {
        var item = new MenuItem { Header = header, InputGestureText = gesture, IsEnabled = enabled };
        item.Click += (_, _) => action();
        menu.Items.Add(item);
    }

    private void QueueUi(Action action, DispatcherPriority priority = DispatcherPriority.Normal)
    {
        if (closed || Dispatcher.HasShutdownStarted) return;
        Dispatcher.BeginInvoke(priority, new Action(() => { if (!closed) action(); }));
    }

    private void HandleShellShortcut(ShellShortcut shortcut)
    {
        switch (shortcut.Action)
        {
            case ShellAction.ToggleFullscreen: ChangeFullscreen(true); break;
            case ShellAction.Escape:
                if (TabSearchPopup.IsOpen) DismissTabSearchWithFocus();
                else if (HasOpenToolbarFlyout)
                {
                    var anchor = activeFlyoutAnchor;
                    CloseAllPopups();
                    anchor?.Focus();
                }
                else if (findOpen) CloseFind();
                else ChangeFullscreen(false);
                break;
            case ShellAction.NewTab: NewTab(); break;
            case ShellAction.NewPrivateTab: NewPrivateTab(); break;
            case ShellAction.NewWindow: application.NewBrowserWindow(false); break;
            case ShellAction.NewPrivateWindow: application.NewBrowserWindow(true); break;
            case ShellAction.Reload: if (activeTab is not null) RetryNavigation(activeTab); break;
            case ShellAction.ReloadIgnoringCache: if (activeTab is not null) RetryNavigation(activeTab, ignoreCache: true); break;
            case ShellAction.CloseTab: CloseSelectedTabs(); break;
            case ShellAction.ReopenClosedTab: ReopenClosedTab(); break;
            case ShellAction.Find: if (!FocusSettingsSearch()) ShowFind(); break;
            case ShellAction.FindNext: NextFindMatch(false); break;
            case ShellAction.FindPrevious: NextFindMatch(true); break;
            case ShellAction.ZoomIn: ChangeZoom(1); break;
            case ShellAction.ZoomOut: ChangeZoom(-1); break;
            case ShellAction.ZoomReset: ChangeZoom(0); break;
            case ShellAction.FocusAddress:
                if (settings.Current.FloatingAddressBar && OpenFloatingAddress()) break;
                if (isFullscreen) ChangeFullscreen(false);
                FocusAddressBar(); break;
            case ShellAction.SearchTabs:
                if (TabSearchPopup.IsOpen) DismissTabSearchWithFocus();
                else ToggleTabSearch();
                break;
            case ShellAction.Downloads:
                if (isFullscreen) ChangeFullscreen(false);
                ShowDownloads(DownloadsButton.IsVisible ? DownloadsButton : MenuButton, new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                break;
            case ShellAction.CommandPalette: OpenCommandPalette(); break;
            case ShellAction.UnifiedLibrary: OpenUnifiedLibrary(); break;
            case ShellAction.Screenshot: TakeScreenshot(false); break;
            case ShellAction.Performance:
                OpenPerformancePanel();
                break;
            case ShellAction.NextTab: SwitchTabByKeyboard(1); break;
            case ShellAction.PreviousTab: SwitchTabByKeyboard(-1); break;
            case ShellAction.SelectNumberedTab: SwitchTabByKeyboard(0, shortcut.TabNumber); break;
            default: HandleExtraShortcut(shortcut); break;
        }
    }

    private ShellShortcut ResolveWpfShortcut(KeyEventArgs e)
    {
        var modifiers = Keyboard.Modifiers;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        return ShellShortcutResolver.Resolve(KeyInterop.VirtualKeyFromKey(key),
            modifiers.HasFlag(ModifierKeys.Control), modifiers.HasFlag(ModifierKeys.Shift),
            modifiers.HasFlag(ModifierKeys.Alt), modifiers.HasFlag(ModifierKeys.Windows),
            isFullscreen || HasOpenToolbarFlyout || findOpen);
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Handled) return;
        var shortcut = ResolveWpfShortcut(e);
        if (shortcut.Action != ShellAction.None)
        {
            e.Handled = true;
            if (!e.IsRepeat || shortcut.AllowsRepeat) HandleShellShortcut(shortcut);
            return;
        }
        base.OnPreviewKeyDown(e);
    }

    private int privateTabsClosed;

    protected override void OnClosed(EventArgs e)
    {
        CancelTabDrag();
        DisposeProfileSwitcher();
        DisposeEverydayTools();
        ClosePhoneHandoff();
        DisposeUpdatesViews();
        DisposeWatches();
        DisposeShortcutMedia();
        DisposeBrowserTools();
        DisposePerformancePanel();
        duplicateReview?.Close();
        closed = true;
        EndModsEditor();
        DisposeModsVisuals();
        ClearTabPreviews();
        RecordTaskbarClosed(tabs);
        foreach (var tab in tabs) RememberClosedTab(tab);
        DisposePageTools();
        protection.StateChanged -= QueueProtectionUpdate;
        protection.Engine.StatusChanged -= QueueShieldEngineStatus;
        settings.Changed -= ApplyNativePreferences;
        searchHistory.Changed -= SearchHistoryChanged;
        services.Favicons.Changed -= SuggestionIconsChanged;
        loginVault.Changed -= LoginsChanged;
        services.HistoryLock.Changed -= HistoryLockChanged;
        DisposeResearchTrails();
        DisposePageNotes();
        services.Taskbar.Changed -= TaskbarStoreChanged;
        DisposeSharedUserData();
        hibernationTimer.Stop();
        SaveSessionSnapshot();
        DisposeToolbarPopups();
        CancelSearchCompletions();
        searchSuggestions.Dispose();
        CancelShortcutIconRequests();
        CancelHomepageSuggestions();
        DisposeDownloadsPanel();
        DisposeAppearance();
        DisposeTabSearch();
        DisposePaletteAndLibrary();
        DisposeDefaultSpeedMaintenance();
        DisposeBrowserUpdates();
        DisposeProfileExperience();
        DisposeReadingLibrary();
        DisposeWorkspaces();
        activeTab = null;
        AddressBar.ClearValue(TextBox.TextProperty);
        BackButton.Command = ForwardButton.Command = ReloadButton.Command = null;
        try { ShellUserData.WriteNotes(services.Notes); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            CorionMessageBox.Show("Your study notes could not be saved. " + error.Message,
                "Corion", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        foreach (var tab in tabs)
        {
            tab.ReaderArticle = null; tab.ReaderToken = null;
            DisposeTabBrowser(tab, defer: false);
            closingSessions[tab.Session] = ReleaseClosedSessionAsync(tab);
        }
        // OnExit waits for native closure with no WPF dispatcher pumping.
        // Finish all deferred view disposals before entering that wait.
        foreach (var dispose in pendingBrowserDisposals.Values.ToArray()) dispose();
        application.BrowserWindowClosed(this);
        if (IsPrivateWindow && !application.BrowserWindows.Any(window => window != this && window.IsPrivateWindow) &&
            application.BrowserWindows.FirstOrDefault(window => window != this && !window.closed && window.IsVisible && window.WindowState != WindowState.Minimized) is { } left)
            try { new FireOutWindow(left, Math.Max(1, tabs.Count + privateTabsClosed)).Show(); }
            catch (InvalidOperationException) { /* the other window is closing too */ }
        base.OnClosed(e);
    }

    private sealed class ShellKeyboardHandler(MainWindow window) : KeyboardHandler
    {
        protected override bool OnPreKeyEvent(IWebBrowser chromiumWebBrowser, IBrowser browser,
            KeyType type, int windowsKeyCode, int nativeKeyCode, CefEventFlags modifiers,
            bool isSystemKey, ref bool isKeyboardShortcut)
        {
            // A popup window is not the tab: Ctrl+W and the other shortcuts must not act on the window behind it.
            if (browser.IsPopup) return false;
            // Native browser focus bypasses WPF's keyboard event route.
            // Only key-down events carry virtual-key codes. Char events carry
            // character codes, and r/t/z (114/116/122) equal VK_F3/F5/F11.
            if (type == KeyType.Char) return false;
            var shortcut = ShellShortcutResolver.Resolve(windowsKeyCode,
                modifiers.HasFlag(CefEventFlags.ControlDown), modifiers.HasFlag(CefEventFlags.ShiftDown),
                modifiers.HasFlag(CefEventFlags.AltDown), modifiers.HasFlag(CefEventFlags.CommandDown),
                window.isFullscreen || window.toolbarFlyoutOpen || window.findOpen);
            if (shortcut.Action == ShellAction.None) return false;
            isKeyboardShortcut = true;
            if (type == KeyType.RawKeyDown && ((nativeKeyCode & (1 << 30)) == 0 || shortcut.AllowsRepeat))
                window.QueueUi(() => window.HandleShellShortcut(shortcut));
            return true;
        }

        // Called after the page had the key and did not use it; true stops Chromium's own action.
        protected override bool OnKeyEvent(IWebBrowser chromiumWebBrowser, IBrowser browser,
            KeyType type, int windowsKeyCode, int nativeKeyCode, CefEventFlags modifiers, bool isSystemKey) =>
            type != KeyType.Char && ShellShortcutResolver.IsChromiumWindowShortcut(windowsKeyCode,
                modifiers.HasFlag(CefEventFlags.ControlDown), modifiers.HasFlag(CefEventFlags.ShiftDown),
                modifiers.HasFlag(CefEventFlags.AltDown));
    }

    private sealed class ShellLifeSpanHandler(MainWindow window, BrowserTab tab, TaskCompletionSource browserClosed) : LifeSpanHandler
    {
        private int primaryBrowserId;
        // Chromium popup windows this tab opened; they close with the tab.
        private readonly System.Collections.Concurrent.ConcurrentDictionary<int, IBrowser> popups = new();

        /// <summary>
        /// Corion-UI issue 110: a real popup needs Chromium's own window, or it loses window.opener (sign-in and
        /// payment popups report back through it), its POST body and the opener's blob: addresses, and a window the
        /// page writes into itself (empty or about:blank) showed nothing. Plain links still open as Corion tabs.
        /// </summary>
        internal static bool NeedsOwnWindow(string targetUrl, string? targetFrameName, WindowOpenDisposition disposition, bool userGesture)
        {
            if (!userGesture) return false;
            // A POST form sent to a new tab, marked by PageScriptBridge.PostPopupShim: only Chromium's window keeps the form data.
            if (targetFrameName?.StartsWith(PageScriptBridge.PostPopupPrefix, StringComparison.Ordinal) == true) return true;
            if (string.IsNullOrWhiteSpace(targetUrl) || targetUrl.Equals("about:blank", StringComparison.OrdinalIgnoreCase)) return true;
            if (!Uri.TryCreate(targetUrl, UriKind.Absolute, out var uri)) return false;
            if (uri.Scheme == "blob") return true;
            return disposition == WindowOpenDisposition.NewPopup && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
        }

        protected override bool OnBeforePopup(IWebBrowser chromiumWebBrowser, IBrowser browser,
            IFrame frame, string targetUrl, string targetFrameName, WindowOpenDisposition targetDisposition,
            bool userGesture, IPopupFeatures popupFeatures, IWindowInfo windowInfo,
            IBrowserSettings browserSettings, ref bool noJavascriptAccess, out IWebBrowser newBrowser)
        {
            // Keep user-opened web links inside managed tabs. Real popups get Chromium's own window,
            // which is closed with this tab (OnBeforeClose), so none outlives Corion.
            newBrowser = null!;
            if (NeedsOwnWindow(targetUrl, targetFrameName, targetDisposition, userGesture) && !window.closed && !window.clearingBrowsingData &&
                !tab.IsBurning && !tab.BrowserClosing)
            {
                // Corion-UI issue 115: the page goes into a plain Corion window (PopupWindows), not a Chromium browser window.
                var host = PopupWindows.Create(browser, popupFeatures, out var width, out var height);
                if (host != 0) windowInfo.SetAsChild(host, 0, 0, width, height);
                return false;
            }
            var trailOpener = window.ObservedTrailNode(tab);
            var extensionInitiator = !tab.IsPrivate &&
                (ExtensionSupport.IsManagerPage(frame.Url) || ExtensionSupport.IsExtensionPage(frame.Url));
            if (Uri.TryCreate(targetUrl, UriKind.Absolute, out var uri) &&
                ((userGesture && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)) ||
                 (extensionInitiator && ExtensionSupport.IsExtensionPage(uri.AbsoluteUri))))
                window.QueueUi(() =>
                {
                    if (window.clearingBrowsingData || !window.tabs.Contains(tab) || tab.IsBurning ||
                        tab.BrowserClosing || tab.Browser != chromiumWebBrowser) return;
                    window.AddTab(uri.AbsoluteUri,
                        targetDisposition != WindowOpenDisposition.NewBackgroundTab, tab.IsPrivate,
                        trailOpener: trailOpener);
                });
            return true;
        }

        protected override bool DoClose(IWebBrowser chromiumWebBrowser, IBrowser browser)
        {
            if (browser.IsPopup) PopupWindows.Closing(browser);
            return false;
        }

        protected override void OnAfterCreated(IWebBrowser chromiumWebBrowser, IBrowser browser)
        {
            try
            {
                if (browser.IsDisposed) return;
                if (!browser.IsPopup) primaryBrowserId = browser.Identifier;
                else { popups[browser.Identifier] = browser; PopupWindows.Created(browser); }
                if (chromiumWebBrowser.IsDisposed) browser.CloseBrowser(true);
            }
            catch (ObjectDisposedException) { /* Adapter disposal already owns closure. */ }
        }

        protected override void OnBeforeClose(IWebBrowser chromiumWebBrowser, IBrowser browser)
        {
            // OnAfterCreated may race disposal of its borrowed browser wrapper.
            // This callback has a fresh wrapper; a dedicated tab never owns popups.
            if (browser.IsPopup) { popups.TryRemove(browser.Identifier, out _); PopupWindows.Closed(browser); return; }
            if (browser.Identifier == primaryBrowserId || (primaryBrowserId == 0 && !browser.IsPopup))
            {
                foreach (var popup in popups.Values)
                    try { if (!popup.IsDisposed) popup.GetHost().CloseBrowser(true); }
                    catch (ObjectDisposedException) { }
                popups.Clear();
                browserClosed.TrySetResult();
            }
        }
    }
}
