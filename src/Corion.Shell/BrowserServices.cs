namespace Corion.Shell;

/// <summary>One set of user stores per CEF-owning application, shared by all windows.</summary>
internal sealed class BrowserServices
{
    public SitePermissionStore SitePermissions { get; } = new();
    public FormDraftStore FormDrafts { get; } = new();
    public DownloadRuleStore DownloadRules { get; } = new();
    public CorionWatchStore Watches { get; } = new();
    public AppearancePresetStore AppearancePresets { get; } = new();
    public NotificationReceiptStore NotificationReceipts { get; } = new();
    internal DownloadCompletionNotifier CompletionNotices { get; }
    public TabSessionFactory Sessions { get; } = new();
    public ClosedTabStore ClosedTabs { get; } = new();
    public SiteZoomStore SiteZoom { get; } = new();
    public SettingsStore Settings { get; } = new();
    public PageDocumentCoordinator Documents { get; } = new();
    public StudySessionStore StudySessions { get; } = new();
    public PageAnnotationStore PageAnnotations { get; } = new();
    public ResearchTrailStore ResearchTrails { get; } = new();
    public RecoveryCoordinator Recovery { get; } = new();
    public ReleaseFeedClient ReleaseUpdates { get; } = new();
    public HomeShortcutStore HomeShortcuts { get; } = new();
    public ShortcutMediaStore ShortcutMedia { get; }
    public SearchHistoryStore SearchHistory { get; } = new();
    public HistoryLockStore HistoryLock { get; } = new();
    public LoginVault Logins { get; } = new();
    public TrackerProtection Protection { get; } = new();
    public TaskbarStore Taskbar { get; } = new();
    public DownloadService Downloads { get; } = new();
    public FaviconService Favicons { get; }
    public List<BookmarkEntry> Bookmarks { get; } = ShellUserData.ReadBookmarks();
    public List<string> BookmarkFolders { get; } = ShellUserData.ReadBookmarkFolders();
    public string Notes { get; private set; } = ShellUserData.ReadNotes();
    public event Action? NotesChanged;
    public event Action? BookmarksChanged;
    public BrowserServices()
    {
        Downloads.Rules = DownloadRules;
        CompletionNotices = new DownloadCompletionNotifier(this);
        SearchHistory.Clearing += ResearchTrails.Clear;
        SearchHistory.RemovingSession += ResearchTrails.RemoveSession;
        SearchHistory.QueryReferencesChanged += () => ResearchTrails.QueueQueryLinkRemoval(SearchHistory.Entries.Select(entry => entry.Id).ToHashSet(StringComparer.Ordinal));
        ResearchTrails.SetKnownQueryReferences(SearchHistory.Entries.Select(entry => entry.Id).ToHashSet(StringComparer.Ordinal));
        Favicons = new FaviconService(Protection.PrepareIconRequest);
        ShortcutMedia = new ShortcutMediaStore(HomeShortcuts);
        ShortcutMedia.ExtraReference=id=>Settings.Current.Customization?.Shortcuts.Any(s=>s.AssetId==id)==true;
        // QA COR-031: Chromium's own "Save password?" bubble follows Corion's setting.
        Sessions.ChromiumPasswordSaving = Settings.Current.AskToSaveLogins;
        Settings.Changed += () => Sessions.ChromiumPasswordSaving = Settings.Current.AskToSaveLogins;
    }
    private int optionalMaintenanceStarted;
    internal bool OptionalMaintenanceStarted => Volatile.Read(ref optionalMaintenanceStarted) != 0;
    internal void StartOptionalMaintenance()
    {
        if (Interlocked.Exchange(ref optionalMaintenanceStarted, 1) != 0) return;
        ResearchTrails.QueueQueryLinkRemoval(SearchHistory.Entries.Select(entry => entry.Id).ToHashSet(StringComparer.Ordinal));
    }
    public void SetNotes(string value) { if (Notes == value) return; Notes = value; NotesChanged?.Invoke(); }
    public void NotifyBookmarksChanged() => BookmarksChanged?.Invoke();
}
