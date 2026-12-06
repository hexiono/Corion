using System.Runtime.CompilerServices;
using System.Text.Json;
using CefSharp;
using CefSharp.Wpf.HwndHost;

namespace Corion.Shell;

public partial class MainWindow
{
    private readonly ConditionalWeakTable<TabWebBrowser, TrailNavigationState> trailNavigation = new();
    private readonly Dictionary<BrowserTab, ResearchViewState> researchViews = [];
    private string ResearchAddress => new Uri(System.IO.Path.Combine(AppContext.BaseDirectory, "Pages", "research.html")).AbsoluteUri;
    private bool IsResearchPage(string? address) => SameLocalPage(address, ResearchAddress);
    private sealed class ResearchViewState(PageIdentity page, string documentId)
    {
        internal readonly PageIdentity Page = page;
        internal readonly string DocumentId = documentId;
        internal bool Unlocked;
        internal long LockGeneration = -1;
        internal long Revision;
        internal long SnapshotVersion;
    }
    private void InitializeResearchTrails() => services.ResearchTrails.Changed += ResearchTrailsChanged;
    private void DisposeResearchTrails() { services.ResearchTrails.Changed -= ResearchTrailsChanged; researchViews.Clear(); }
    private void ResearchTrailsChanged() => QueueUi(() => { foreach (var tab in researchViews.Keys.ToArray()) SendResearchSnapshot(tab); });
    private void OpenResearchTrails()
    {
        if (closed || clearingBrowsingData) return;
        CloseAllPopups();
        var existing = tabs.FirstOrDefault(tab => !tab.IsPrivate && !tab.IsBurning && IsResearchPage(tab.Address));
        if (existing is not null) SelectTab(existing); else AddTab(ResearchAddress);
    }
    private string? ObservedTrailNode(BrowserTab tab)
    {
        if (tab.IsPrivate || tab.Browser is not TabWebBrowser browser) return null;
        var state = trailNavigation.GetValue(browser, static _ => new TrailNavigationState());
        lock (state.Gate) return state.Pending is null && state.CurrentNavigationVersion == browser.NativeNavigationVersion ? state.CurrentNodeId : null;
    }
    private void BeginTrailRoot(BrowserTab tab, string? opener = null)
    {
        if (tab.IsPrivate || tab.Browser is not TabWebBrowser view) return;
        var state = trailNavigation.GetValue(view, static _ => new TrailNavigationState());
        lock (state.Gate)
        {
            // An opener belongs to the initial navigation only; later typed navigations are roots.
            if (opener is null && state.HasIntent && state.IntentKind == "opener") opener = state.IntentParent;
            state.HasIntent = true; state.IntentParent = opener; state.IntentGeneration = services.ResearchTrails.ClearGeneration;
            state.IntentKind = opener is null ? state.IntentSearch is null ? "direct" : "search" : "opener";
        }
    }
    private void ObserveTrailNavigation(TabWebBrowser browser, bool isPrivate, string address, TransitionType transition, bool isRedirect, bool userGesture)
    {
        if (isPrivate) return;
        var state = trailNavigation.GetValue(browser, static _ => new TrailNavigationState());
        lock (state.Gate)
        {
            var generation = services.ResearchTrails.ClearGeneration;
            var redirectRequest = !transition.HasFlag(TransitionType.ForwardBack) &&
                (isRedirect || transition.HasFlag(TransitionType.ClientRedirect) || transition.HasFlag(TransitionType.ServerRedirect));
            if (redirectRequest && state.Pending is { } redirect && redirect.ClearGeneration == generation)
            {
                state.Pending = redirect with { Version = browser.NativeNavigationVersion, Excluded = redirect.Excluded || !ResearchTrailStore.TryAddress(address, out _) };
                return;
            }
            var type = transition & TransitionType.SourceMask;
            var kind = transition.HasFlag(TransitionType.ForwardBack) ? "history" : redirectRequest ? "redirect" : type == TransitionType.Reload ? "reload" :
                state.HasIntent ? state.IntentKind : type == TransitionType.Explicit ? "direct" : type == TransitionType.LinkClicked ? "link" :
                type == TransitionType.FormSubmit ? "form" : "navigation";
            var parent = kind == "redirect" ? state.CurrentNodeId : state.HasIntent ? state.IntentParent : kind is "direct" ? null : state.CurrentNodeId;
            state.Pending = new TrailPendingNavigation(browser.NativeNavigationVersion, generation, parent, kind,
                state.IntentSearch, state.HasIntent && state.IntentGeneration != generation || !ResearchTrailStore.TryAddress(address, out _));
            state.HasIntent = false; state.IntentParent = null; state.IntentSearch = null;
            state.CurrentNodeId = null;
        }
    }
    private void RestoreResearchHistoryCursor(BrowserTab tab, ChromiumWebBrowser browser)
    {
        if (browser is not TabWebBrowser view || tab.IsPrivate) return;
        var state = trailNavigation.GetValue(view, static _ => new TrailNavigationState());
        lock (state.Gate)
            if (state.Pending?.Kind is not ("history" or "reload")) return;
        _ = CommitResearchNavigationAsync(tab, browser, browser.Address, 200);
    }
    private async Task CommitResearchNavigationAsync(BrowserTab tab, ChromiumWebBrowser browser, string loadedAddress, int httpStatus)
    {
        if (tab.IsPrivate || tab.IsBurning || clearingBrowsingData || browser is not TabWebBrowser view ||
            !IsCurrentBrowser(tab, browser) || !SamePresentationAddress(browser.Address, loadedAddress) || httpStatus is < 200 or > 599) return;
        var page = CurrentPage(tab.Session.SessionId);
        if (page is null || !SamePresentationAddress(page.Address, loadedAddress)) return;
        var state = trailNavigation.GetValue(view, static _ => new TrailNavigationState());
        TrailPendingNavigation? pending;
        lock (state.Gate) pending = state.Pending;
        if (pending is null || pending.Version != view.NativeNavigationVersion || pending.ClearGeneration != services.ResearchTrails.ClearGeneration) return;
        try
        {
            using var client = browser.GetDevToolsClient();
            var history = await client.Page.GetNavigationHistoryAsync().WaitObservedAsync(TimeSpan.FromSeconds(2));
            if (!IsCurrent(page) || tab.IsBurning || clearingBrowsingData || pending.Version != view.NativeNavigationVersion ||
                pending.ClearGeneration != services.ResearchTrails.ClearGeneration || history.CurrentIndex < 0 || history.CurrentIndex >= history.Entries.Count) return;
            var entry = history.Entries[history.CurrentIndex];
            if (!SamePresentationAddress(entry.Url, page.Address)) return;
            lock (state.Gate)
            {
                if (state.Pending != pending) return;
                state.Pending = null; state.CurrentNavigationVersion = pending.Version;
                if (pending.Excluded) { state.CurrentNodeId = null; return; }
                if (pending.Kind is "history" or "reload")
                {
                    // Reuse the observed native entry ID. Unknown restored entries never fabricate edges.
                    state.CurrentNodeId = state.HistoryNodes.GetValueOrDefault(entry.Id);
                    return;
                }
            }
            var query = pending.SearchEntryId is { } search && searchHistory.Entries.Any(item => item.Id == search) ? search : null;
            var navigation = new PageNavigation(page, browser.Title, pending.ParentNodeId, pending.Kind, query, DateTimeOffset.UtcNow);
            var node = await Task.Run(() =>
            {
                if (!services.Documents.IsCurrent(page, view.NativeNavigationVersion) || view.NativeNavigationVersion != pending.Version)
                    throw new InvalidOperationException("The native document changed before research capture.");
                return pending.Kind == "redirect" ? pending.ParentNodeId is { } redirectedNode ?
                    services.ResearchTrails.UpdateRedirect(redirectedNode, navigation, pending.ClearGeneration) : null :
                    services.ResearchTrails.Record(navigation, pending.ClearGeneration);
            });
            if (node is null || pending.ClearGeneration != services.ResearchTrails.ClearGeneration) return;
            lock (state.Gate)
            {
                state.HistoryNodes[entry.Id] = node.Id;
                if (IsCurrent(page) && pending.Version == view.NativeNavigationVersion && state.Pending is null) state.CurrentNodeId = node.Id;
                if (state.HistoryNodes.Count > ResearchTrailStore.MaximumNodes) state.HistoryNodes.Clear();
            }
        }
        catch (Exception error) { CrashLog.Write("Research navigation capture unavailable", details: error.GetType().Name); }
    }
    private bool CanViewResearch(BrowserTab tab, ResearchViewState state) => !tab.IsPrivate && tab == activeTab &&
        !clearingBrowsingData && IsResearchPage(tab.Browser.Address) && IsCurrent(state.Page) &&
        (!services.HistoryLock.IsEnabled || services.HistoryLock.LoadError is null && state.Unlocked && state.LockGeneration == services.HistoryLock.Generation);
    private void RelockResearch(BrowserTab tab)
    {
        if (!researchViews.TryGetValue(tab, out var state)) return;
        state.Unlocked = false; state.LockGeneration = -1; state.Revision++;
        SendResearchSnapshot(tab);
    }
    /// <summary>Called after owner-scoped document invalidation; late detach cannot retire a replacement handshake.</summary>
    private void RetireResearchView(BrowserTab tab)
    {
        if (!Dispatcher.CheckAccess())
        {
            QueueUi(() => RetireResearchView(tab));
            return;
        }
        if (!researchViews.TryGetValue(tab, out var state) ||
            services.Documents.CurrentPage(tab.Session.SessionId) == state.Page) return;
        state.Unlocked = false; state.LockGeneration = -1;
        state.Revision++; state.SnapshotVersion++;
        researchViews.Remove(tab);
    }
    private async void SendResearchSnapshot(BrowserTab tab, string? error = null)
    {
        if (!researchViews.TryGetValue(tab, out var state) || !IsCurrentBrowser(tab, tab.Browser) ||
            !IsResearchPage(tab.Browser.Address) || !tab.Browser.CorionCanRunScripts() || !IsCurrent(state.Page)) return;
        var allowed = CanViewResearch(tab, state);
        var snapshotVersion = ++state.SnapshotVersion; var revision = state.Revision;
        var clearGeneration = services.ResearchTrails.ClearGeneration;
        IReadOnlyList<TrailNode> rows = []; int retention = 30;
        if (allowed)
            try
            {
                var snapshot = await Task.Run(() => (Nodes: services.ResearchTrails.List(), Days: services.ResearchTrails.RetentionDays));
                rows = snapshot.Nodes; retention = snapshot.Days; error ??= services.ResearchTrails.SaveError;
            }
            catch (Exception failure) { error = failure.Message; }
        if (closed || snapshotVersion != state.SnapshotVersion || revision != state.Revision ||
            !IsCurrent(state.Page) || !IsCurrentBrowser(tab, tab.Browser) || !IsResearchPage(tab.Browser.Address) ||
            allowed && (!CanViewResearch(tab, state) || clearGeneration != services.ResearchTrails.ClearGeneration)) return;
        var payload = JsonSerializer.Serialize(new { documentId = state.DocumentId, revision = state.Revision, allowed,
            lockEnabled = services.HistoryLock.IsEnabled, retentionDays = retention, nodes = rows,
            error = tab.IsPrivate ? "Private tabs do not show saved research trails." : services.HistoryLock.LoadError ?? error }, BridgeJson);
        try { tab.Browser.ExecuteScriptAsync("window.corionResearch?.receive(" + payload + ");"); }
        catch (Exception failure) { CrashLog.Write("Research view refresh unavailable", details: failure.GetType().Name); }
    }
    private void ReceiveResearchMessage(BrowserTab tab, ChromiumWebBrowser browser, string type, IDictionary<string, object> message)
    {
        if (!type.StartsWith("corion.research.", StringComparison.Ordinal) ||
            !message.TryGetValue("documentId", out var docValue) || docValue is not string documentId || documentId.Length is < 1 or > 80) return;
        var sourcePage = services.Documents.CurrentPage(tab.Session.SessionId);
        if (sourcePage is null) return;
        var id = message.TryGetValue("id", out var idValue) ? idValue as string : null;
        var days = message.TryGetValue("days", out var daysValue) ? ReadHistoryEpoch(daysValue) : null;
        QueueUi(async () =>
        {
            if (!IsCurrentBrowser(tab, browser) || tab.IsBurning || !IsResearchPage(browser.Address) || clearingBrowsingData || !IsCurrent(sourcePage)) return;
            if (type == "corion.research.get")
            {
                researchViews[tab] = new ResearchViewState(sourcePage, documentId);
                SendResearchSnapshot(tab); return;
            }
            if (!researchViews.TryGetValue(tab, out var state) || state.DocumentId != documentId || state.Page != sourcePage || !IsCurrent(state.Page)) return;
            try
            {
                if (type is "corion.research.leave" or "corion.research.lock") { RelockResearch(tab); return; }
                if (type == "corion.research.unlock")
                {
                    if (tab.IsPrivate || activeTab != tab || historyPasscodeDialogOpen) throw new InvalidOperationException("Open a normal research view to unlock it.");
                    var generation = services.HistoryLock.Generation; var revision = state.Revision;
                    bool Current() => IsCurrent(state.Page) && activeTab == tab && !clearingBrowsingData &&
                        state.Revision == revision && services.HistoryLock.Generation == generation && IsResearchPage(browser.Address);
                    historyPasscodeDialogOpen = true;
                    try
                    {
                        long? verified = null;
                        var dialog = new HistoryPasscodeWindow(HistoryPasscodeAction.Unlock, async (code, _) =>
                            verified = await services.HistoryLock.ApplyAsync(HistoryPasscodeAction.Unlock, code, "", Current)) { Owner = this };
                        if (dialog.ShowDialog() == true && Current() && verified == services.HistoryLock.Generation)
                        { state.Unlocked = true; state.LockGeneration = verified.Value; state.Revision++; }
                    }
                    finally { historyPasscodeDialogOpen = false; }
                }
                else
                {
                    if (!CanViewResearch(tab, state)) throw new InvalidOperationException("Unlock research trails before viewing or changing them.");
                    if (type == "corion.research.retention") await Task.Run(() => services.ResearchTrails.SetRetention(checked((int)(days ?? 0))));
                    else if (type == "corion.research.clear")
                    {
                        if (CorionMessageBox.Show(this, "Clear all research trails in this profile? Saved study sessions are kept.",
                            "Clear research trails", System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Warning) == System.Windows.MessageBoxResult.Yes)
                            await Task.Run(services.ResearchTrails.Clear);
                    }
                    else if (type is "corion.research.open" or "corion.research.branch" or "corion.research.save" or "corion.research.export")
                    {
                        var expectedView = state;
                        var expectedPage = state.Page;
                        var expectedDocumentId = state.DocumentId;
                        var expectedRevision = state.Revision;
                        var expectedAuthorizationGeneration = state.LockGeneration;
                        var expectedLockGeneration = services.HistoryLock.Generation;
                        var expectedClearGeneration = services.ResearchTrails.ClearGeneration;
                        var branch = await Task.Run(() => services.ResearchTrails.GetBranch(id ?? ""));
                        // The read can wait behind disk work. Its result never carries authorization across that wait.
                        if (!researchViews.TryGetValue(tab, out var registered) || !ReferenceEquals(registered, expectedView) ||
                            registered.Page != expectedPage || registered.DocumentId != expectedDocumentId ||
                            registered.Revision != expectedRevision || registered.LockGeneration != expectedAuthorizationGeneration ||
                            services.HistoryLock.Generation != expectedLockGeneration ||
                            services.ResearchTrails.ClearGeneration != expectedClearGeneration ||
                            !IsCurrentBrowser(tab, browser) || !ReferenceEquals(tab.Browser, browser) ||
                            !IsCurrent(expectedPage) || !CanViewResearch(tab, registered)) return;
                        if (type == "corion.research.open") AddTab(branch[^1].Address);
                        else
                        {
                            if (branch.Count > StudySessionStore.MaximumTabs) throw new InvalidOperationException("This branch exceeds 100 pages. Choose an earlier step.");
                            var captured = branch.Select(node => new CapturedStudyTab(node.Address, node.Title, false, false, null, false, false)).ToArray();
                            if (type == "corion.research.export")
                            {
                                var browserVersion = ((TabWebBrowser)browser).NativeNavigationVersion;
                                OpenResearchExport(captured, () => services.Documents.IsCurrent(expectedPage, browserVersion) &&
                                    services.ResearchTrails.ClearGeneration == expectedClearGeneration && services.HistoryLock.Generation == expectedLockGeneration &&
                                    Volatile.Read(ref expectedView.Revision) == expectedRevision &&
                                    (!services.HistoryLock.IsEnabled || Volatile.Read(ref expectedView.Unlocked)));
                            }
                            else if (type == "corion.research.save") SaveStudyBranch(captured, branch[^1].Title[..Math.Min(80, branch[^1].Title.Length)]);
                            else await OpenStudyCollectionDetailedAsync(new StudyCollection(Guid.NewGuid().ToString("N"), "Research branch", DateTimeOffset.UtcNow, captured),
                                false, CancellationToken.None, null);
                        }
                    }
                }
                SendResearchSnapshot(tab);
            }
            catch (Exception error) { SendResearchSnapshot(tab, error.Message); }
        });
    }
}
