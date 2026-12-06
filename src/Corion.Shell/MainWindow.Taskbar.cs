using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using CefSharp.Wpf.HwndHost;

namespace Corion.Shell;

public partial class MainWindow
{
    public bool IsPrivateWindow { get; }
    internal bool IsShellClosed => closed;
    internal bool HasBurningTabs => receivingTab || tabs.Any(tab => tab.IsBurning || tab.IsTransferring);
    private bool updatingSharedNotes;
    private string? taskbarRecordError;
    private DispatcherOperation? taskbarSettingsRefresh;

    private string WindowTitle(BrowserTab tab) => DescribeTab(tab, 1).Title +
        (IsPrivateWindow ? " — Corion (Private window)" : " — Corion") +
        (ProfilePaths.IsDefault ? string.Empty : " - " + ProfilePaths.CurrentDisplayName);

    internal IEnumerable<SavedTab> ExportSessionTabs() => tabs.Where(tab => !tab.IsPrivate && !tab.IsBurning && !tab.IsTransferring && tab.BurnError is null && !IsReaderPage(tab.Address))
        .Select(tab => new SavedTab(IsErrorPage(tab.Address) && tab.FailedAddress is not null ? tab.FailedAddress : IsSettingsPage(tab.Address) ? "corion://settings" : IsStartPage(tab.Address) ? "corion://start" : tab.Address,
            tab.Session.SessionId, tab.IsPinned, tab.KeepAwake, tab.Group?.Id, tab.Group?.Name, tab.Group?.IsCollapsed ?? false, tab.IsVertical, tab == activeTab,
            tab == splitLeft ? 1 : tab == splitRight ? 2 : 0));

    /// <summary>Opens a link or file handed over by Windows or another app (already validated).</summary>
    internal void OpenExternalAddress(string url)
    {
        if (clearingBrowsingData || closed) return;
        AddTab(url);
        if (isFullscreen) ChangeFullscreen(false);
    }

    internal void OpenTaskbarDestination(string url)
    {
        if (clearingBrowsingData || closed) return;
        AddTab(TaskbarStore.NormalizeUrl(url));
        if (isFullscreen) ChangeFullscreen(false);
    }
    internal void OpenTaskbarSettings() => OpenSettingsTab("taskbar");
    internal void OpenTaskbarNewTab()
    {
        if (clearingBrowsingData || closed) return;
        NewTab();
        if (isFullscreen) ChangeFullscreen(false);
    }
    internal void CompleteBrowsingPurge() { if (closeAfterPurge) QueueUi(Close); }
    internal void RefreshTaskbarStatus() => TaskbarStoreChanged();

    private void RecordTaskbarVisit(BrowserTab tab, ChromiumWebBrowser browser, string url, int status)
    {
        // Close history needs a successful current document, even when recording is off.
        if (!SamePresentationAddress(browser.Address, url)) return;
        tab.TaskbarDocumentAddress = status is >= 200 and < 400 ? url : null;
        if (tab.IsPrivate || tab.IsBurning || clearingBrowsingData || !settings.Current.ShowTaskbarHistory || status is < 200 or >= 400 ||
            !SamePresentationAddress(browser.Address, url)) return;
        try { url = TaskbarStore.NormalizeUrl(url); }
        catch (ArgumentException) { return; /* Internal/non-web URLs never enter history. */ }
        try
        {
            if (tab.HistorySuppressedAddress is { } suppressed)
            {
                tab.HistorySuppressedAddress = null;
                if (SamePresentationAddress(suppressed, url)) return;
            }
            services.Taskbar.RecordVisit(url, browser.Title, tab.Session.SessionId);
            taskbarRecordError = null;
        }
        catch (Exception error) when (TaskbarStore.IsStorageFailure(error))
        { taskbarRecordError = "Taskbar history could not be saved. " + error.Message; }
    }

    private void RecordTaskbarClosed(IEnumerable<BrowserTab> entries)
    {
        if (clearingBrowsingData || !settings.Current.ShowTaskbarHistory) return;
        var records = new List<TaskbarClosed>();
        foreach (var tab in entries.Where(tab => !tab.IsPrivate && !tab.IsBurning && tab.BurnError is null))
        {
            if (tab.TaskbarDocumentAddress is null || !SamePresentationAddress(tab.TaskbarDocumentAddress, tab.Address)) continue;
            try
            {
                var url = TaskbarStore.NormalizeUrl(tab.Address);
                records.Add(new(Guid.NewGuid().ToString("N"), url, TaskbarStore.CleanTitle(tab.Title, url),
                    tab.Session.SessionId, DateTimeOffset.UtcNow));
            }
            catch (ArgumentException) { }
        }
        try { services.Taskbar.RecordClosed(records); taskbarRecordError = null; }
        catch (Exception error) when (TaskbarStore.IsStorageFailure(error))
        { taskbarRecordError = "Recently closed tabs could not be saved. " + error.Message; }
    }

    private void TaskbarStoreChanged()
    {
        if (closed || taskbarSettingsRefresh is { Status: DispatcherOperationStatus.Pending }) return;
        taskbarSettingsRefresh = Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            taskbarSettingsRefresh = null;
            if (closed) return;
            foreach (var tab in tabs.ToArray())
                if (tab.SettingsDocumentId is not null) SendSettingsSnapshot(tab, includeTaskbar: true);
        }));
    }

    private void InitializeSharedUserData()
    {
        PageNotesTrayButton.Click += PageNotesTrayClicked;
        NotesBox.Text = services.Notes;
        NotesBox.TextChanged += SharedNotesEdited;
        services.NotesChanged += ApplySharedNotes;
        services.BookmarksChanged += SharedBookmarksChanged;
    }
    private void SharedNotesEdited(object sender, TextChangedEventArgs e)
    { if (!updatingSharedNotes) services.SetNotes(NotesBox.Text); }
    private void ApplySharedNotes()
    {
        if (closed || NotesBox.Text == services.Notes) return;
        updatingSharedNotes = true;
        try { NotesBox.Text = services.Notes; } finally { updatingSharedNotes = false; }
    }
    private void SharedBookmarksChanged() { if (!closed) { UpdateBookmarkIndicator(); RefreshBookmarksBar(); BookmarkUiChanged?.Invoke(); } }
    private void DisposeSharedUserData()
    {
        PageNotesTrayButton.Click -= PageNotesTrayClicked;
        NotesBox.TextChanged -= SharedNotesEdited;
        services.NotesChanged -= ApplySharedNotes;
        services.BookmarksChanged -= SharedBookmarksChanged;
    }
    private void PageNotesTrayClicked(object sender, RoutedEventArgs e) => OpenPageNotes();
}
