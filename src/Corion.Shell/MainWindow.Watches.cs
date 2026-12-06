using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Net.NetworkInformation;
using CefSharp;

namespace Corion.Shell;

public partial class MainWindow
{
    internal void OpenNotificationWatch() { if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal; Activate(); OpenWatchInbox(); }
    private DispatcherTimer? watchTimer; private CancellationTokenSource? watchCheck; private WatchBrowserLease? watchLease;
    private int watchOwnerEpoch;
    private bool watchEligible;
    private bool watchScheduleKnown, hasScheduledWatches, watchScheduleLoading, watchScheduleDirty;
    private void InitializeWatches()
    {
        if (IsPrivateWindow) return;
        watchTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromSeconds(30) };
        watchTimer.Tick += WatchTick;
        services.Watches.ScheduleChanged += WatchScheduleChanged;
        Activated += WatchOwnerState; Deactivated += WatchOwnerState; StateChanged += WatchOwnerState;
    }
    private void WatchOwnerState(object? sender, EventArgs e)
    {
        if (watchTimer is null) return;
        var eligible = !closed && !closingNativeViews && watchScheduleKnown && hasScheduledWatches && IsVisible && IsActive && WindowState != WindowState.Minimized && activeTab?.IsPrivate != true;
        if (watchEligible != eligible) { watchEligible = eligible; Interlocked.Increment(ref watchOwnerEpoch); }
        if (eligible) watchTimer.Start();
        else { watchTimer.Stop(); watchCheck?.Cancel(); watchLease?.RequestClose(); }
    }
    private void WatchScheduleChanged() => QueueUi(async () => await RefreshWatchScheduleAsync());
    private async Task RefreshWatchScheduleAsync()
    {
        if (closed || IsPrivateWindow) return;
        if (watchScheduleLoading) { watchScheduleDirty = true; return; }
        watchScheduleLoading = true;
        try
        {
            do
            {
                watchScheduleDirty = false;
                var scheduled = await Task.Run(() => services.Watches.List().Any(record => !record.Paused));
                if (closed) return;
                watchScheduleKnown = true; hasScheduledWatches = scheduled;
                WatchOwnerState(this, EventArgs.Empty);
            } while (watchScheduleDirty);
        }
        catch (Exception error)
        {
            watchScheduleKnown = true; hasScheduledWatches = false;
            WatchOwnerState(this, EventArgs.Empty);
            CrashLog.Write("Watch schedule unavailable; source preserved", error);
        }
        finally { watchScheduleLoading = false; }
    }
    private async void WatchTick(object? sender, EventArgs e)
    {
        if (closed || closingNativeViews || !IsActive || WindowState == WindowState.Minimized || activeTab?.IsPrivate == true || clearingBrowsingData || services.Watches.IsChecking || !NetworkInterface.GetIsNetworkAvailable()) return;
        try
        {
            var records = await Task.Run(services.Watches.List);
            var due = records.Where(r => !r.Paused && (!r.CheckedAt.HasValue || DateTimeOffset.UtcNow - r.CheckedAt.Value >= TimeSpan.FromMinutes(r.IntervalMinutes))).OrderBy(r => r.CheckedAt).FirstOrDefault();
            if (due is not null && IsActive && !services.Watches.IsChecking) await CheckWatchAsync(due.Id);
        }
        catch (OperationCanceledException) { /* Ownership changed; keep the scheduled queue. */ }
        catch (Exception error) { CrashLog.Write("Watch scheduler", error); }
    }
    private async void AddSelectedWatch(BrowserTab tab, PageIdentity page, string selection)
    {
        if (tab.IsPrivate || !CanAnnotate(tab, page)) return;
        try
        {
            var browser = tab.Browser; var response = await browser.CorionEvaluateAsync(CaptureWatchScript);
            if (!CanAnnotate(tab, page) || response.Result is not string payload) throw new InvalidOperationException("The page changed or this region cannot be watched.");
            var capture = JsonSerializer.Deserialize<WatchCapture>(payload, new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? throw new InvalidOperationException("Select readable text in a compact page region.");
            if (capture.Text.Length is 0 or > 4000 || selection.Length > 4000) throw new InvalidOperationException("Select a region with at most 4,000 characters.");
            var generation = services.Watches.Generation; var tool = new StudyToolWindow(this, "Create Corion Watch", "Watch stores this selected region locally. Automatic checks run only while a normal Corion window is active. Temporary checks have no saved logins; open authenticated pages yourself for account-only content.");
            var preview = tool.Input("Watched region", capture.Text, 4000, true); preview.IsReadOnly = true;
            var interval = tool.Choice("Check interval (minutes)", ["15", "30", "60"], "30");
            // One click saves one watch: the button goes away once saved, so a second click cannot add a duplicate.
            Button create = null!;
            create = tool.Button("Create watch", async () =>
            {
                if (!CanAnnotate(tab, page)) throw new InvalidOperationException("The source page changed.");
                var record = new WatchRecord(Guid.NewGuid().ToString("N"), new(Guid.NewGuid().ToString("N"), page.Address, tab.Title.Length > 512 ? tab.Title[..512] : tab.Title, DateTimeOffset.UtcNow), new(selection, "", "", null), capture.Target, capture.Text, int.Parse((string)interval.SelectedItem), false);
                await Task.Run(() => services.Watches.Save(record, generation, true, authorized: () => services.Documents.IsCurrent(page, ((TabWebBrowser)browser).NativeNavigationVersion)), tool.Lifetime.Token); tool.Status.Text = "Watch saved. Open the Watch inbox to check it or review changes.";
                create.Visibility = Visibility.Collapsed; interval.IsEnabled = false;
            });
            tool.Body.Children.Add(create); tool.Show();
        }
        catch (Exception error) { if (!closed) CorionMessageBox.Show(this, error.Message, "Corion Watch"); }
    }
    private sealed record WatchCapture(WatchTarget Target, string Text);
    // A triple-click ends the selection at the start of the next block, so on pages whose paragraphs
    // sit straight in <body> the common ancestor was <body> and every selection was refused.
    // In that case the block where the selection starts is watched.
    private const string CaptureWatchScript = """
        (()=>{ const s=getSelection();if(!s||!s.rangeCount||s.isCollapsed)return null;
        const r=s.getRangeAt(0);let e=r.commonAncestorContainer;if(e.nodeType===3)e=e.parentElement;
        if(e===document.body||e===document.documentElement){let n=r.startContainer;if(n.nodeType!==3&&n.childNodes[r.startOffset])n=n.childNodes[r.startOffset];if(n.nodeType===3)n=n.parentElement;e=n;}
        if(!e||e.closest('input,textarea,[contenteditable],iframe,form')||!e.innerText)return null;
        while(e.parentElement&&e.innerText.trim().length<30&&e.parentElement!==document.body)e=e.parentElement;
        const text=e.innerText.trim();if(text.length>4000||e===document.body)return null;
        let selector='';if(e.id)selector='#'+CSS.escape(e.id);else {let n=e,parts=[];for(let i=0;n&&n!==document.body&&i<12;i++,n=n.parentElement){const a=[...n.parentElement.children].filter(c=>c.tagName===n.tagName);parts.unshift(n.tagName.toLowerCase()+':nth-of-type('+(a.indexOf(n)+1)+')');}selector='body>'+parts.join('>');}
        if(selector.length>1500||document.querySelectorAll(selector).length!==1)return null;
        return JSON.stringify({target:{selector,tag:e.tagName,before:(e.previousElementSibling?.innerText||'').trim().slice(-64),after:(e.nextElementSibling?.innerText||'').trim().slice(0,64)},text});})();
        """;
    private async Task CheckWatchAsync(string id)
    {
        if (!services.Watches.TryBeginCheck()) throw new InvalidOperationException("Another watch is being checked. Try again shortly.");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20)); watchCheck = timeout;
        var deadline = DateTimeOffset.UtcNow.AddSeconds(20); var ownerEpoch = Volatile.Read(ref watchOwnerEpoch);
        WatchRecord? record = null; var generation = services.Watches.Generation; Func<bool> sourceCurrent = () => true;
        bool OwnerCurrent() => !closed && Volatile.Read(ref watchOwnerEpoch) == ownerEpoch && sourceCurrent();
        try
        {
            if (closed || IsPrivateWindow || activeTab?.IsPrivate == true || !IsActive || WindowState == WindowState.Minimized) throw new OperationCanceledException();
            record = await Task.Run(() => services.Watches.List().Single(r => r.Id == id), timeout.Token);
            WatchStatus status; string text = "", detail;
            if (!NetworkInterface.GetIsNetworkAvailable()) { status = WatchStatus.Offline; detail = "Offline. The baseline was kept."; }
            else
            {
                var target = JsonSerializer.Serialize(record.Target, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
                var script = "(()=>{const a=" + target + ";if(document.querySelector('input[type=password]')||/login|signin|sign-in/i.test(location.pathname))return JSON.stringify({login:true});const matches=document.querySelectorAll(a.selector);if(matches.length!==1)return null;const e=matches[0];if(e.tagName!==a.tag||!e.getClientRects().length||e.closest('input,textarea,[contenteditable],form'))return null;const before=(e.previousElementSibling?.innerText||'').trim().slice(-64),after=(e.nextElementSibling?.innerText||'').trim().slice(0,64);if(before!==a.before||after!==a.after)return null;const text=e.innerText.trim();return text.length<=4000?JSON.stringify({text}):null;})();";
                static WatchObservation? Read(NativeRenderer.ScriptResponse response) => response.Result is string payload ? JsonSerializer.Deserialize<WatchObservation>(payload, new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) : null;
                // Always load the source fresh first. An open tab can still show an old copy of the page,
                // so a page that had changed was reported as Unchanged. The open tab is read only when the
                // page needs the user's sign-in, which the temporary check does not have.
                watchLease = new WatchBrowserLease(this, services); await watchLease.OpenAsync(record.Source.Address, timeout.Token);
                var result = await watchLease.View.CorionEvaluateAsync(script).WaitObservedAsync(timeout.Token);
                timeout.Token.ThrowIfCancellationRequested();
                var observed = Read(result); var fromOpenTab = false;
                var existing = observed?.Login == true ? tabs.FirstOrDefault(t => !t.IsPrivate && !t.IsDormant && IsCurrentBrowser(t, t.Browser) && t.Address == record.Source.Address && t.InitializationComplete && !t.IsLoading) : null;
                var observedPage = existing is null ? null : CurrentPage(existing.Session.SessionId);
                var observedVersion = (existing?.Browser as TabWebBrowser)?.NativeNavigationVersion;
                if (existing is not null && observedPage is not null && observedVersion is { } sourceVersion)
                {
                    sourceCurrent = () => services.Documents.IsCurrent(observedPage, sourceVersion) && ((TabWebBrowser)existing.Browser).NativeNavigationVersion == sourceVersion;
                    result = await existing.Browser.CorionEvaluateAsync(script).WaitObservedAsync(timeout.Token);
                    timeout.Token.ThrowIfCancellationRequested();
                    if (!sourceCurrent()) throw new OperationCanceledException("Source page changed during Watch check.");
                    observed = Read(result); fromOpenTab = true;
                }
                if (observed?.Login == true) { status = WatchStatus.NeedsLogin; detail = "Login required. Open the source normally, sign in, then check again. No baseline change."; }
                else if (!result.Success) { status = WatchStatus.Failed; detail = "The page could not be inspected. Baseline kept."; }
                else if (observed?.Text is not { Length: > 0 and <= 4000 }) { status = WatchStatus.MissingTarget; detail = "Region is missing, ambiguous or its surrounding structure changed. Review the source."; }
                else { text = observed.Text; status = CorionWatchStore.Hash(text) == CorionWatchStore.Hash(record.Baseline) ? WatchStatus.Unchanged : WatchStatus.Changed; detail = status == WatchStatus.Changed ? "Selected-region text changed. Review old and new text before accepting it." : "Selected-region text unchanged."; }
                // Only when the tab really gave an answer: "Login required" plus "read from your signed-in tab" contradicted itself.
                if (fromOpenTab && status != WatchStatus.NeedsLogin) detail += " Read from your signed-in tab; reload that tab for the newest text.";
            }
            await Task.Run(() => services.Watches.Complete(record, status, text, detail, generation, () => !timeout.IsCancellationRequested && OwnerCurrent()), timeout.Token);
        }
        catch (Exception error) when (record is not null && OwnerCurrent() &&
            (error is not OperationCanceledException || DateTimeOffset.UtcNow >= deadline))
        {
            // A failed request advances its next scheduled attempt without
            // replacing the baseline, so one broken site cannot starve the rest.
            var detail = error is OperationCanceledException ? "Check timed out after 20 seconds. Baseline kept; try again." : "Check failed. Baseline kept; open the source and retry.";
            await Task.Run(() => services.Watches.Complete(record, WatchStatus.Failed, "", detail, generation, OwnerCurrent));
            CrashLog.Write("Watch check failed", error);
        }
        finally
        {
            if (watchLease is not null) { try { await watchLease.CloseAsync(); } catch (Exception error) { CrashLog.Write("Watch cleanup", error); } watchLease = null; }
            if (watchCheck == timeout) watchCheck = null; services.Watches.EndCheck();
        }
    }
    private sealed record WatchObservation(bool Login, string? Text);
    // Plain words for the inbox; the enum names ("NotChecked", "NeedsLogin") were shown as they are.
    private static string WatchStatusText(WatchStatus status) => status switch
    {
        WatchStatus.NotChecked => "Not checked yet",
        WatchStatus.Unchanged => "Unchanged",
        WatchStatus.Changed => "Changed",
        WatchStatus.Offline => "Offline",
        WatchStatus.NeedsLogin => "Needs sign-in",
        WatchStatus.MissingTarget => "Region not found",
        WatchStatus.Failed => "Check failed",
        _ => status.ToString(),
    };
    private async void OpenWatchInbox()
    {
        if (IsPrivateWindow || activeTab?.IsPrivate == true) return;
        var view = new StudyToolWindow(this, "Corion Watch", "Automatic checks pause when Corion is inactive or minimized. Offline and login failures never replace the baseline. Open a private page in a normal tab before creating a watch."); view.Show();
        try
        {
            var list = view.Library("Select a watch", "Source.Title");
            WatchRecord[] records = [];
            var detailStart = view.Body.Children.Count + 2;
            // Ordinary removal offers a ten-second Undo; Clear browsing data invalidates it.
            WatchUndo? removed = null;
            var undoTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
            Button undoRemove = null!;
            view.Body.Children.Insert(0, view.Button("Refresh Watch library", Refresh));
            undoRemove = view.Button("Undo remove", UndoRemove);
            undoRemove.Visibility = Visibility.Collapsed;
            view.Body.Children.Insert(1, undoRemove);
            void ForgetUndo() { undoTimer.Stop(); removed = null; undoRemove.Visibility = Visibility.Collapsed; }
            undoTimer.Tick += (_, _) => ForgetUndo();
            view.Closed += (_, _) => ForgetUndo();
            async Task UndoRemove()
            {
                if (removed is not { } undo) return;
                ForgetUndo();
                await Task.Run(() => services.Watches.Restore(undo), view.Lifetime.Token);
                if (view.Retired) return;
                await Refresh();
                list.SelectedItem = records.FirstOrDefault(r => r.Id == undo.Record.Id);
                view.Status.Text = "Restored “" + undo.Record.Source.Title + "”.";
            }
            async Task Refresh()
            {
                var selected = (list.SelectedItem as WatchRecord)?.Id;
                records = await Task.Run(services.Watches.List, view.Lifetime.Token); if (view.Retired) return;
                list.ItemsSource = records; list.SelectedItem = records.FirstOrDefault(r => r.Id == selected) ?? records.FirstOrDefault();
                ShowSelection();
                view.Status.Text = records.Length == 0 ? "No watches. Select readable text on a page and choose Watch this region in its right-click menu." : records.Length + " / 20 watches.";
            }
            void ShowSelection()
            {
                while (view.Body.Children.Count > detailStart) view.Body.Children.RemoveAt(detailStart);
                if (list.SelectedItem is WatchRecord record)
                {
                    view.Body.Children.Add(view.Label(record.Source.Title + " · " + record.IntervalMinutes + " min · " + (record.Paused ? "Paused" : WatchStatusText(record.Status))));
                    // A watch that was never checked has no detail; an empty label left a blank gap.
                    var detail = (record.Detail + (record.CheckedAt is { } at ? "\nLast check: " + at.ToLocalTime().ToString("g") : "")).Trim();
                    if (detail.Length > 0) view.Body.Children.Add(view.Label(detail));
                    var old = view.Input("Saved baseline", record.Baseline, 4000, true); old.IsReadOnly = true;
                    if (record.Status == WatchStatus.Changed) { var recent = view.Input("Latest observed text", record.LatestText, 4000, true); recent.IsReadOnly = true; }
                    view.Body.Children.Add(view.Button("Open source", () => { AddTab(record.Source.Address); return Task.CompletedTask; }));
                    view.Body.Children.Add(view.Button("Check now", async () => { Activate(); await CheckWatchAsync(record.Id); await Refresh(); }));
                    view.Body.Children.Add(view.Button(record.Paused ? "Resume" : "Pause", async () => { await Task.Run(() => services.Watches.SetPaused(record.Id, !record.Paused), view.Lifetime.Token); await Refresh(); }));
                    if (record.Status == WatchStatus.Changed) view.Body.Children.Add(view.Button("Accept reviewed text as baseline", async () => { var generation = services.Watches.Generation; await Task.Run(() => services.Watches.Save(record with { Baseline = record.LatestText, Status = WatchStatus.Unchanged }, generation, expected: record), view.Lifetime.Token); await Refresh(); }));
                    view.Body.Children.Add(view.Button("Remove watch", async () =>
                    {
                        if (CorionMessageBox.Show(view, "Remove this watch?", "Watch", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
                        var undo = await Task.Run(() => services.Watches.RemoveWithUndo(record.Id), view.Lifetime.Token);
                        if (view.Retired) return;
                        ForgetUndo();
                        await Refresh();
                        if (undo is null) return;
                        removed = undo; undoRemove.Visibility = Visibility.Visible; undoTimer.Start();
                        view.Status.Text = "Removed “" + record.Source.Title + "”. Undo is available for ten seconds.";
                    }));
                }
            }
            list.SelectionChanged += (_, _) => ShowSelection();
            await Refresh();
        }
        catch (Exception error) { if (!view.Retired) view.Status.Text = error.Message; }
    }
    private void DisposeWatches()
    { services.Watches.ScheduleChanged -= WatchScheduleChanged; if (watchTimer is not null) watchTimer.Tick -= WatchTick; Interlocked.Increment(ref watchOwnerEpoch); watchTimer?.Stop(); watchCheck?.Cancel(); watchLease?.RequestClose(); Activated -= WatchOwnerState; Deactivated -= WatchOwnerState; StateChanged -= WatchOwnerState; }
}
