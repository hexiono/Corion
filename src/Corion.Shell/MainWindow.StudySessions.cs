using System.Windows;
using System.Windows.Threading;

namespace Corion.Shell;

public partial class MainWindow
{
    private StudySessionsWindow? studySessionsWindow;
    private bool studyOpenRunning;

    internal void OpenStudySessions()
    {
        if (closed || clearingBrowsingData) return;
        CloseAllPopups();
        if (studySessionsWindow is null)
        {
            studySessionsWindow = new StudySessionsWindow(this, services.StudySessions);
            studySessionsWindow.Closed += (_, _) => studySessionsWindow = null;
            studySessionsWindow.Show();
        }
        else
        {
            if (studySessionsWindow.WindowState == WindowState.Minimized) studySessionsWindow.WindowState = WindowState.Normal;
            studySessionsWindow.Activate();
        }
    }

    internal void SaveStudySession(bool selectedOnly = false)
    {
        OpenStudySessions();
        studySessionsWindow?.BeginCapture(selectedOnly || selectedTabs.Count > 1);
    }

    /// <summary>Research branches use the same editable preview and durable collection save.</summary>
    internal void SaveStudyBranch(IReadOnlyList<CapturedStudyTab> branch, string? suggestedName = null)
    {
        OpenStudySessions();
        studySessionsWindow?.BeginBranch(branch, suggestedName);
    }

    internal IReadOnlyList<CapturedStudyTab> CaptureStudyTabs(bool selectedOnly = false) =>
        CaptureStudyTabsPreview(selectedOnly).Tabs;

    internal (IReadOnlyList<CapturedStudyTab> Tabs, string Exclusions) CaptureStudyTabsPreview(bool selectedOnly)
    {
        Dispatcher.VerifyAccess();
        var source = selectedOnly ? tabs.Where(tab => selectedTabs.Contains(tab)).ToArray() : tabs.ToArray();
        if (selectedOnly && source.Length == 0 && activeTab is { } active) source = [active];
        var eligible = new List<CapturedStudyTab>();
        var reasons = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var tab in source)
        {
            // Count private exclusions without consulting their addresses or titles.
            string? reason = tab.IsPrivate ? "private tabs" :
                tab.IsBurning || tab.BurnError is not null ? "tabs being purged" :
                tab.IsTransferring || tab.BrowserClosing && !tab.IsDormant ? "closing or moving tabs" : null;
            if (reason is null)
            {
                var candidate = RecoveryAddress(tab);
                if (IsStartPage(candidate)) candidate = StudySessionStore.NewTabAddress;
                if (!StudySessionStore.TryNormalizeAddress(candidate, out var address, out var unsupported))
                    reason = unsupported.ToLowerInvariant();
                else if (eligible.Count >= StudySessionStore.MaximumTabs) reason = "tabs beyond the 100-tab limit";
                else
                {
                    var title = new string(tab.Title.Where(character => !char.IsControl(character)).Take(512).ToArray());
                    if (title.Length == 0) title = address == StudySessionStore.NewTabAddress ? "New tab" : address;
                    // Existing groups apply to unpinned top-row tabs only.
                    var group = tab.IsPinned || tab.IsVertical ? null : tab.Group;
                    eligible.Add(new CapturedStudyTab(address, title[..Math.Min(title.Length, 512)], tab.IsPinned,
                        tab.KeepAwake, group?.Name, group?.IsCollapsed ?? false, tab.IsVertical, group?.Id));
                }
            }
            if (reason is not null) reasons[reason] = reasons.GetValueOrDefault(reason) + 1;
        }
        var exclusions = reasons.Count == 0 ? "All captured pages are eligible." :
            "Excluded: " + string.Join("; ", reasons.Select(entry => entry.Value + " " + entry.Key)) + ".";
        return (eligible.AsReadOnly(), exclusions);
    }

    internal async Task OpenStudyCollectionAsync(string id, bool newWindow, CancellationToken cancellationToken)
    {
        var collection = services.StudySessions.List().FirstOrDefault(entry => entry.Id == id) ??
            throw new InvalidOperationException("This study collection is no longer available.");
        var operation = await OpenStudyCollectionDetailedAsync(collection, newWindow, cancellationToken, null);
        var failures = operation.Results.Count(entry => entry.State == StudyOpenEntryState.Failed);
        if ((failures > 0 || operation.Warning is not null) && !closed)
        {
            OpenStudySessions();
            studySessionsWindow?.ShowOperation(operation);
        }
    }

    internal Task<StudyCollectionOpenOperation> RetryStudyCollectionAsync(StudyCollectionOpenOperation operation,
        CancellationToken cancellationToken, IProgress<StudyOpenProgress>? progress) =>
        OpenStudyCollectionDetailedAsync(operation.Collection, false, cancellationToken, progress, operation);

    internal async Task<StudyCollectionOpenOperation> OpenStudyCollectionDetailedAsync(StudyCollection collection,
        bool newWindow, CancellationToken cancellationToken, IProgress<StudyOpenProgress>? progress,
        StudyCollectionOpenOperation? retry = null)
    {
        Dispatcher.VerifyAccess();
        if (studyOpenRunning) throw new InvalidOperationException("A collection is already opening in this window.");
        if (closed || clearingBrowsingData || application.IsClearingBrowsingData)
            throw new InvalidOperationException("Wait until the browser is available before opening this collection.");
        studyOpenRunning = true;
        var operation = retry ?? new StudyCollectionOpenOperation(collection);
        var entries = retry is null ? Enumerable.Range(0, collection.Tabs.Count).ToArray() :
            operation.Results.Where(entry => entry.State == StudyOpenEntryState.Failed).Select(entry => entry.Index).ToArray();
        var newlyOpened = new List<BrowserTab>();
        var createdWindow = false;
        try
        {
            if (entries.Length == 0) return operation;
            if (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    if (operation.Target is null || operation.Target.closed)
                    {
                        operation.Groups.Clear();
                        // Successful entries keep their outcome, but references owned by the retired
                        // target cannot position headers in its replacement or recreate those entries.
                        operation.OpenedTabs.Clear();
                        operation.Target = newWindow || IsPrivateWindow || retry is not null
                            ? application.CreateDetachedBrowserWindow(isPrivate: false) : this;
                        createdWindow = operation.Target is not null && operation.Target != this;
                    }
                    if (operation.Target is null) throw new InvalidOperationException("A normal browser window could not be created.");
                    // A private source always opens a normal owner, visibly labeled by its existing chrome.
                    operation.Target.receivingTab = false;
                }
                catch (Exception error)
                {
                    foreach (var entry in entries) operation.SetResult(entry, StudyOpenEntryState.Failed, error.Message);
                    CrashLog.Write("Study collection destination could not be created", error);
                    return operation;
                }
            }
            for (var position = 0; position < entries.Length; position++)
            {
                var index = entries[position];
                if (cancellationToken.IsCancellationRequested || closed || clearingBrowsingData || application.IsClearingBrowsingData)
                {
                    foreach (var pending in entries.Skip(position)) operation.SetResult(pending, StudyOpenEntryState.Cancelled, "Opening was cancelled.");
                    break;
                }
                var target = operation.Target!;
                if (target.closed || target.clearingBrowsingData || target.IsPrivateWindow)
                {
                    foreach (var pending in entries.Skip(position)) operation.SetResult(pending, StudyOpenEntryState.Failed, "The normal destination window is unavailable.");
                    break;
                }
                var saved = collection.Tabs[index];
                if (!StudySessionStore.TryNormalizeAddress(saved.Address, out var address, out var reason))
                    operation.SetResult(index, StudyOpenEntryState.Skipped, reason);
                else
                {
                    BrowserTab? opened = null;
                    try
                    {
                        opened = target.AddTab(address, select: false, isPrivate: false, pinned: saved.IsPinned,
                            keepAwake: saved.KeepAwake, isVertical: saved.IsVertical, dormant: true);
                        if (opened is null) throw new InvalidOperationException("The browsing profile could not create a tab.");
                        operation.OpenedTabs[index] = opened;
                        opened.Title = saved.Title;
                        if (saved.GroupName is not null && !saved.IsPinned && !saved.IsVertical)
                        {
                            var key = operation.GroupKeys[index];
                            if (!operation.Groups.TryGetValue(key, out var group))
                                operation.Groups[key] = group = new TabGroup(Guid.NewGuid().ToString("N"), saved.GroupName, false)
                                    { IsCollapsed = saved.GroupCollapsed };
                            opened.Group = group;
                        }
                        if (retry is not null) target.PositionRetriedStudyTab(operation, index, opened);
                        newlyOpened.Add(opened);
                        operation.SetResult(index, StudyOpenEntryState.Opened);
                    }
                    catch (Exception error)
                    {
                        // Retain a successfully inserted header; retry must never duplicate it.
                        if (opened is not null && target.tabs.Contains(opened))
                        {
                            operation.OpenedTabs[index] = opened;
                            newlyOpened.Add(opened);
                            operation.SetResult(index, StudyOpenEntryState.Opened);
                            operation.Warning = "Some added tabs could not restore all layout details. " + error.Message;
                            CrashLog.Write("Study tab layout could not be fully restored", error);
                        }
                        else
                        {
                            operation.SetResult(index, StudyOpenEntryState.Failed, error.Message);
                            CrashLog.Write("Study collection entry could not be opened", error);
                        }
                    }
                }
                progress?.Report(new StudyOpenProgress(position + 1, entries.Length, $"Processed {position + 1} of {entries.Length} saved entries…"));
                // Headers are cheap. Yield after bounded batches; only selection wakes a renderer.
                if ((position + 1) % 5 == 0) await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.Background);
            }
            if (operation.Target is { closed: false } destination && newlyOpened.Count > 0)
            {
                try
                {
                    destination.RefreshTabGroupStrip();
                    if (newlyOpened.Any(tab => tab.IsVertical)) destination.SetVerticalSidebarOpen(true);
                    // Existing work stays in place. New windows need one live viewport.
                    if (destination.activeTab is null)
                    {
                        var first = newlyOpened.FirstOrDefault(tab => tab.Group is not { IsCollapsed: true }) ?? newlyOpened[0];
                        var collapsed = first.Group?.IsCollapsed ?? false;
                        destination.SelectTab(first);
                        if (collapsed && first.Group is { } group) { group.IsCollapsed = true; destination.RefreshTabGroupStrip(); }
                    }
                    destination.SaveSessionSnapshot();
                }
                catch (Exception error)
                {
                    operation.Warning = "The tab headers were added, but the browser could not finish their layout or active view. " + error.Message;
                    CrashLog.Write("Study collection layout could not finish", error);
                }
            }
            return operation;
        }
        finally
        {
            studyOpenRunning = false;
            if (createdWindow && operation.Target is { closed: false } empty && empty.tabs.Count == 0) empty.Close();
        }
    }

    private void PositionRetriedStudyTab(StudyCollectionOpenOperation operation, int entryIndex, BrowserTab created)
    {
        Dispatcher.VerifyAccess();
        if (operation.Target != this || closed || !tabs.Contains(created)) return;

        bool IsSibling(KeyValuePair<int, BrowserTab> entry)
        {
            var candidate = entry.Value;
            if (candidate == created || !tabs.Contains(candidate) || candidate.IsPrivate || candidate.IsBurning ||
                candidate.IsTransferring || candidate.BurnError is not null || candidate.BrowserClosing && !candidate.IsDormant ||
                candidate.IsPinned != created.IsPinned || candidate.IsVertical != created.IsVertical) return false;
            // A user can pin, regroup or transfer a successful tab between attempts. Its saved
            // relationship is no longer an insertion anchor until its current layout matches.
            var saved = operation.Collection.Tabs[entry.Key];
            if (candidate.IsPinned != saved.IsPinned || candidate.IsVertical != saved.IsVertical) return false;
            var expectedGroup = !saved.IsPinned && !saved.IsVertical && saved.GroupName is not null
                ? operation.Groups.GetValueOrDefault(operation.GroupKeys[entry.Key]) : null;
            return candidate.Group == expectedGroup;
        }

        BrowserTab GroupBoundary(BrowserTab sibling, bool first)
        {
            // Insert before/after a different group as a complete block, so normalization does
            // not move the retried header past its anchor or split unrelated grouped work.
            if (sibling.Group is not { } group || group == created.Group || sibling.IsPinned || sibling.IsVertical)
                return sibling;
            var members = tabs.Where(tab => tab.Group == group && tab.IsPinned == created.IsPinned &&
                tab.IsVertical == created.IsVertical);
            return first ? members.First() : members.Last();
        }

        var later = operation.OpenedTabs.Where(entry => entry.Key > entryIndex && IsSibling(entry))
            .OrderBy(entry => entry.Key).Select(entry => entry.Value).FirstOrDefault();
        var earlier = operation.OpenedTabs.Where(entry => entry.Key < entryIndex && IsSibling(entry))
            .OrderByDescending(entry => entry.Key).Select(entry => entry.Value).FirstOrDefault();
        var currentIndex = tabs.IndexOf(created);
        int insertion;
        if (later is not null)
        {
            insertion = tabs.IndexOf(GroupBoundary(later, first: true));
            if (earlier is not null && tabs.IndexOf(earlier) >= tabs.IndexOf(later))
                operation.Warning = "Existing collection tabs were rearranged. Retried entries used the next surviving sibling without moving existing tabs.";
        }
        else if (earlier is not null)
            insertion = tabs.IndexOf(GroupBoundary(earlier, first: false)) + 1;
        else return; // No owned sibling survives in this partition; AddTab's partition end is safe.

        // ObservableCollection.Move uses the index after removal. Only the new managed header
        // moves; browser containers, surviving siblings and unrelated tab order are retained.
        if (currentIndex < insertion) insertion--;
        insertion = Math.Clamp(insertion, 0, tabs.Count - 1);
        if (currentIndex != insertion) tabs.Move(currentIndex, insertion);
    }
}

/// <summary>An individual open owns its target, fresh groups and per-entry outcome, including retries.</summary>
internal sealed class StudyCollectionOpenOperation
{
    internal StudyCollection Collection { get; }
    internal MainWindow? Target { get; set; }
    internal string? Warning { get; set; }
    internal Dictionary<string, TabGroup> Groups { get; } = new(StringComparer.Ordinal);
    internal Dictionary<int, BrowserTab> OpenedTabs { get; } = [];
    internal string[] GroupKeys { get; }
    private readonly Dictionary<int, StudyOpenEntryResult> results = [];
    internal IReadOnlyList<StudyOpenEntryResult> Results => results.Values.OrderBy(entry => entry.Index).ToArray();
    internal StudyCollectionOpenOperation(StudyCollection collection)
    {
        Collection = collection;
        GroupKeys = new string[collection.Tabs.Count];
        var groupKey = 0;
        string? previousName = null;
        string? previousKey = null;
        bool previousCollapsed = false;
        for (var index = 0; index < collection.Tabs.Count; index++)
        {
            var tab = collection.Tabs[index];
            if (tab.GroupName != previousName || tab.GroupCollapsed != previousCollapsed || tab.GroupKey != previousKey) groupKey++;
            // Schema-1 records written before GroupKey existed retain their contiguous-name fallback.
            GroupKeys[index] = tab.GroupKey is { } savedKey ? "saved:" + savedKey : "run:" + groupKey;
            previousName = tab.GroupName;
            previousKey = tab.GroupKey;
            previousCollapsed = tab.GroupCollapsed;
        }
    }
    internal void SetResult(int index, StudyOpenEntryState state, string? error = null) =>
        results[index] = new StudyOpenEntryResult(index, state, error);
}
