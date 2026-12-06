using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace Corion.Shell;

public partial class MainWindow
{
    private CommandPaletteWindow? commandPaletteWindow;
    private CommandPaletteWindow? unifiedLibraryWindow;
    private readonly List<UnifiedLibraryNoteWindow> libraryNotePreviews = [];
    private bool CanUseFinishingTools => !closed && !clearingBrowsingData && !application.IsClearingBrowsingData;
    private bool CanSearchProfileLibrary => CanUseFinishingTools && !IsPrivateWindow && activeTab?.IsPrivate != true;

    internal void OpenCommandPalette()
    {
        if (!CanUseFinishingTools) return;
        if (commandPaletteWindow is { IsVisible: true }) { commandPaletteWindow.Activate(); return; }
        CloseAllPopups();
        MakeCommandPalette().Show();
    }

    private CommandPaletteWindow MakeCommandPalette()
    {
        var sourceTab = activeTab;
        var sourcePage = sourceTab is null ? null : CurrentPage(sourceTab.Session.SessionId);
        var commands = new Dictionary<string, Func<Task>>(StringComparer.Ordinal);
        var rows = new List<LocalSearchItem>();
        void Add(string id, string title, string detail, Func<Task> run, string keywords = "")
        {
            if (!CanSearchProfileLibrary && id is "library" or "workspaces" or "reading" or "savearticle") return;
            var dot = detail.LastIndexOf(" · ", StringComparison.Ordinal);
            commands.Add(id, run); rows.Add(new(id, title, "Command", dot > 0 ? detail[..dot] : detail, keywords, DateTimeOffset.MinValue) { Glyph = PaletteGlyph(id), Keys = dot > 0 ? detail[(dot + 3)..] : "" });
        }
        void Action(string id, string title, string detail, System.Action run, string keywords = "") =>
            Add(id, title, detail, () => { run(); return Task.CompletedTask; }, keywords);
        Action("new", "New tab", "Open a fresh tab · Ctrl+T", NewTab);
        Action("reload", "Reload page", "Refresh the current page · Ctrl+R", () => ReloadCurrent(this, new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)));
        Add("back", "Go back", "Return to the previous page · Alt+Left", NavigateBackAsync);
        Action("forward", "Go forward", "Move forward in this tab · Alt+Right", () =>
        {
            if (ForwardButton.Command?.CanExecute(null) == true) ForwardButton.Command.Execute(null);
        });
        Action("downloads", "Downloads", "Review downloaded files", () => ShowDownloads(this, new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)));
        Action("address", "Search or enter address", "Focus the address bar · Ctrl+L", () => TakeAddressFocus(true), "url location navigate");
        Action("tabs", "Search open tabs", "Find a tab in this window", ToggleTabSearch, "switch");
        Action("settings", "Settings", "Browser preferences and tools", OpenSettingsTab);
        Action("find", "Find on page", "Search text in the current page · Ctrl+F", ShowFind);
        Add("reader", "Reader mode", "Read the current page with fewer distractions", OpenReaderModeAsync);
        if (CanSearchProfileLibrary)
        {
        Action("library", "Search your library", "Bookmarks, searches, notes, research, study sessions and offline articles · Ctrl+Shift+L", OpenUnifiedLibrary, "saved local");
        Action("workspaces", "Workspaces", "Save and restore named tab arrangements", OpenWorkspaces);
        Action("reading", "Reading library", "Your saved offline articles", OpenReadingLibrary, "offline");
        Add("savearticle", "Save article for offline reading", "Save readable content from the current page", SaveCurrentArticleAsync);
        }
        Add("translatepage", "Translate page…", "Choose whether to share this page URL with an online translator", TranslateCurrentPageAsync);
        Add("translatetext", "Translate selected text…", "Choose whether to share selected text with an online translator", TranslateSelectedTextAsync);
        Action("notes", "Page notes", "Open annotations and quotes", OpenPageNotes);
        if (CanSearchProfileLibrary) Action("hunting", "AI Hunting", "Ask your connected AI agent", OpenAiHunting, "ask agent ai openai anthropic");
        Action("calculator", "Calculator", "Quick calculations without leaving the browser", OpenCalculator);
        Action("performance", "Browser health", "Review resource usage and sleeping tabs", OpenPerformancePanel);
        Action("sitecontrols", "Site controls", "Permissions, cookies and storage for this website", OpenSiteControls);
        Action("automaticupdates", "Automatic updates", "Update channel, downloads and restart status", OpenBrowserUpdates);
        if (CanSearchProfileLibrary)
        {
            Action("setup", "Browser setup", "Import bookmarks and choose search, appearance and default browser", OpenBrowserSetup);
            Action("backup", "Backup and recovery", "Export selected content or recover into a separate profile", OpenProfileBackup);
        }
        if (CanSearchProfileLibrary)
        {
            Action("bookmarks", "Bookmarks", "Manage saved websites", () => ShowBookmarkManager());
            Action("history", "Search history", "Review saved searches and privacy controls", () => OpenSettingsTab("history"));
            Action("research", "Research trails", "Explore connections between visited pages", OpenResearchTrails);
            Action("study", "Study sessions", "Manage saved page collections", OpenStudySessions);
            Action("reopen", "Reopen closed tab", "Restore the last normal tab · Ctrl+Shift+T", ReopenClosedTab);
        }
        void Row(string id, string title, string source, string detail, System.Action run, object? icon, object? glyph = null, string search = "", DateTimeOffset at = default, Func<object?>? picture = null)
        {
            if (!commands.TryAdd(id, () => { run(); return Task.CompletedTask; })) return;
            rows.Add(new(id, title, source, detail, search, at) { Icon = icon, Glyph = icon is null ? glyph : null, Picture = picture });
        }
        foreach (var tab in tabs.Where(tab => !tab.IsBurning && (IsPrivateWindow || !tab.IsPrivate)).ToArray())
            Row("opentab:" + tab.Session.SessionId + ":" + tabs.IndexOf(tab), tab.DisplayTitle, "Open tab", tab.PreviewSite, () => { if (tabs.Contains(tab)) SelectTab(tab); }, tab.Favicon, search: tab.Address, at: tab.LastActivatedUtc, picture: () => tab.PreviewImage);
        if (CanSearchProfileLibrary)
        {
            foreach (var mark in services.Bookmarks.ToArray())
                Row("mark:" + mark.Address, mark.Title, "Bookmark", mark.Address, () => { if (PageAnnotationStore.TryAddress(mark.Address, out var to)) AddTab(to); }, services.Favicons.GetCached(mark.Address), search: mark.Folder ?? "");
            foreach (var (section, title, words) in new[] { ("general", "General settings", "startup search engine home"), ("look", "Appearance", "theme tint colour toolbar tabs"), ("mods", "Corion Mods", "layout css"), ("hunting", "AI Hunting settings", "ai agent provider"),
                ("shield", "Shield settings", "ads trackers blocking"), ("history", "Search history", "privacy lock"), ("profiles", "Profiles", "accounts"), ("extensions", "Extensions settings", "addons"), ("updates", "Updates", "version release notes"), ("logins", "Saved logins", "passwords") })
                Row("settings:" + section, title, "Settings", "Open this part of Settings", () => OpenSettingsTab(section), null, PaletteGlyph("settings"), words);
            if (!services.HistoryLock.IsEnabled && services.HistoryLock.LoadError is null)
                foreach (var search in searchHistory.Entries.Take(200).ToArray())
                    Row("past:" + search.Id, search.Query, "History", "Search again · " + search.SearchedAt.LocalDateTime.ToString("g"), () => { if (CanSearchProfileLibrary && !services.HistoryLock.IsEnabled) AddTab(settings.Current.SearchEndpoint.Replace("{query}", Uri.EscapeDataString(search.Query), StringComparison.Ordinal)); }, null, PaletteGlyph("history"), at: search.SearchedAt);
        }
        IReadOnlyList<LocalSearchItem> Suggest(string text)
        {
            var made = new List<LocalSearchItem>();
            var question = PaletteQuestion(text);
            if (CanSearchProfileLibrary && text.Length <= 2000)
                made.Add(new("ask:" + text, text, "AI Hunting", Hunting.AnyConnected ? "Ask your AI agent" : "Connect an AI agent to ask this", "", question ? DateTimeOffset.MaxValue : DateTimeOffset.MinValue) { Glyph = PaletteGlyph("hunting") });
            if (CanUseFinishingTools)
                made.Add(new("web:" + text, text, "Search", "Search the web", "", DateTimeOffset.MinValue) { Glyph = PaletteGlyph("find") });
            return made;
        }
        var opener = Keyboard.FocusedElement;
        var view = new CommandPaletteWindow(this, "Command palette", "Search tabs, bookmarks, history, settings and actions, or ask a question.",
            () => CanUseFinishingTools, async item =>
            {
                RestoreStudyToolFocus(opener);
                if (item.Id.StartsWith("ask:", StringComparison.Ordinal)) { if (CanSearchProfileLibrary) OpenAiHunting("#ask=" + Uri.EscapeDataString(item.Id[4..])); return; }
                if (item.Id.StartsWith("web:", StringComparison.Ordinal)) { if (CanUseFinishingTools) AddTab(settings.Current.SearchEndpoint.Replace("{query}", Uri.EscapeDataString(item.Id[4..]), StringComparison.Ordinal), isPrivate: IsPrivateWindow || activeTab?.IsPrivate == true); return; }
                if (!CanUseFinishingTools || !commands.TryGetValue(item.Id, out var run)) return;
                if (item.Id is "reload" or "back" or "forward" or "reader" or "find" or "savearticle" or "translatepage" or "translatetext" or "sitecontrols")
                {
                    if (activeTab != sourceTab || sourcePage is null || !IsCurrent(sourcePage))
                        throw new InvalidOperationException("The page changed. Open the command palette again for the current page.");
                }
                if (item.Id is "bookmarks" or "history" or "research" or "study" or "reopen" or "library" or "reading" or "workspaces" or "savearticle" or "setup" or "backup")
                    if (!CanSearchProfileLibrary) return;
                await run();
            });
        commandPaletteWindow = view;
        view.Suggest = Suggest;
        view.Closed += (_, _) => { if (commandPaletteWindow == view) commandPaletteWindow = null; if (!view.SuppressReturnFocus) RestoreStudyToolFocus(opener); };
        view.SetEntries(rows, IsPrivateWindow || activeTab?.IsPrivate == true ? "Private session · saved profile content stays hidden." : null);
        return view;
    }

    private static bool PaletteQuestion(string text)
    {
        if (text.EndsWith('?')) return true;
        var first = text.Split(' ', 2)[0].ToLowerInvariant();
        return text.Contains(' ') && first is "who" or "what" or "why" or "how" or "when" or "where" or "which" or "can" or "does" or "is" or "are" or "should" or "explain" or "write" or "summarise" or "summarize";
    }

    private Geometry? PaletteGlyph(string id) => TryFindResource(id switch
    {
        "new" => "PlusGlyph", "reload" => "ReloadGlyph", "back" => "BackGlyph", "forward" => "ForwardGlyph", "downloads" => "DownloadGlyph", "reader" => "ReaderGlyph", "find" or "address" => "ZoomGlyph", // TabSearchGlyph is the ▾ of the tab search button, not a magnifier
        "tabs" => "VerticalTabsGlyph", "settings" or "setup" or "automaticupdates" or "performance" => "SettingsGlyph", "hunting" => "HuntingGlyph", "calculator" => "CalculatorGlyph", "history" or "reopen" => "HistoryGlyph",
        "bookmarks" => "StarGlyph", "sitecontrols" => "KeyGlyph", "workspaces" or "library" or "reading" or "savearticle" or "backup" or "study" or "research" => "FolderGlyph", "notes" => "DockGlyph", _ => "MenuGlyph"
    }) as Geometry;

    internal async void OpenUnifiedLibrary()
    {
        if (!CanUseFinishingTools) return;
        if (!CanSearchProfileLibrary)
        {
            CorionMessageBox.Show(this, "Open a normal tab to search saved profile content. Private tabs do not read your saved library.",
                "Your library", MessageBoxButton.OK, MessageBoxImage.Information); return;
        }
        if (unifiedLibraryWindow is { IsVisible: true }) { unifiedLibraryWindow.Activate(); return; }
        CloseAllPopups();
        var opener = Keyboard.FocusedElement;
        var historyAllowed = !services.HistoryLock.IsEnabled && services.HistoryLock.LoadError is null;
        var lockGeneration = services.HistoryLock.Generation;
        bool Authorized() => CanSearchProfileLibrary && services.HistoryLock.Generation == lockGeneration;
        var bookmarks = services.Bookmarks.ToArray();
        var searches = historyAllowed ? searchHistory.Entries.ToArray() : [];
        var view = new CommandPaletteWindow(this, "Your library", "Search saved local content. Opening a website or rerunning a search connects to the web.", Authorized,
            async item =>
            {
                RestoreStudyToolFocus(opener);
                if (!Authorized()) return;
                var split = item.Id.IndexOf(':');
                var id = item.Id[(split + 1)..];
                switch (item.Source)
                {
                    case "Bookmark":
                        var bookmark = services.Bookmarks.FirstOrDefault(entry => entry.Address == id);
                        if (bookmark is not null && PageAnnotationStore.TryAddress(bookmark.Address, out var bookmarkAddress)) AddTab(bookmarkAddress);
                        break;
                    case "History":
                        if (!historyAllowed || services.HistoryLock.IsEnabled) return;
                        var search = searchHistory.Entries.FirstOrDefault(entry => entry.Id == id);
                        if (search is not null) AddTab(settings.Current.SearchEndpoint.Replace("{query}", Uri.EscapeDataString(search.Query), StringComparison.Ordinal));
                        break;
                    case "Page note":
                        var note = await Task.Run(() => services.PageAnnotations.List().FirstOrDefault(entry => entry.Id == id));
                        if (Authorized() && note is not null)
                        {
                            var preview = new UnifiedLibraryNoteWindow(this, note, () =>
                            {
                                if (CanSearchProfileLibrary) OpenPageNoteSource(note, false);
                            }, () => { if (CanSearchProfileLibrary) OpenPageNotes(); });
                            void ClosePreview() => QueueUi(() => { if (libraryNotePreviews.Contains(preview)) preview.Close(); });
                            services.PageAnnotations.Changed += ClosePreview;
                            preview.Closed += (_, _) => services.PageAnnotations.Changed -= ClosePreview;
                            libraryNotePreviews.Add(preview);
                            preview.Closed += (_, _) => libraryNotePreviews.Remove(preview);
                            preview.Show();
                        }
                        break;
                    case "Research":
                        if (!historyAllowed || services.HistoryLock.IsEnabled) return;
                        var node = await Task.Run(() => services.ResearchTrails.List().FirstOrDefault(entry => entry.Id == id));
                        if (Authorized() && node is not null && PageAnnotationStore.TryAddress(node.Address, out var researchAddress)) AddTab(researchAddress);
                        break;
                    case "Reading": OpenSavedReadingArticle(id); break;
                    case "Study session": await OpenStudyCollectionAsync(id, false, CancellationToken.None); break;
                }
            }, library: true);
        unifiedLibraryWindow = view;
        // A cleared/locked source must not linger in this snapshot, even when another browser window initiated it.
        void Invalidate() => QueueUi(() => { if (!view.Retired) view.CloseForOwnerChange(); });
        ReadingLibraryStore.Shared.Changed += Invalidate;
        services.HistoryLock.Changed += Invalidate;
        services.SearchHistory.Changed += Invalidate;
        services.PageAnnotations.Changed += Invalidate;
        services.ResearchTrails.Changed += Invalidate;
        services.StudySessions.Changed += Invalidate;
        services.BookmarksChanged += Invalidate;
        view.Closed += (_, _) =>
        {
            ReadingLibraryStore.Shared.Changed -= Invalidate; services.HistoryLock.Changed -= Invalidate; services.SearchHistory.Changed -= Invalidate;
            services.PageAnnotations.Changed -= Invalidate; services.ResearchTrails.Changed -= Invalidate;
            services.StudySessions.Changed -= Invalidate; services.BookmarksChanged -= Invalidate;
            if (unifiedLibraryWindow == view) unifiedLibraryWindow = null;
            RestoreStudyToolFocus(opener);
        };
        view.Show();
        try
        {
            var loaded = await Task.Run(() =>
            {
                var rows = new List<LocalSearchItem>(); var unavailable = new List<string>();
                void Read(string source, System.Action read)
                {
                    if (view.Retired) return;
                    try { read(); }
                    catch (Exception error) { unavailable.Add(source); CrashLog.Write("Unified library source unavailable", details: source + ": " + error.GetType().Name); }
                }
                rows.AddRange(bookmarks.Select(entry => new LocalSearchItem("bookmark:" + entry.Address, entry.Title, "Bookmark", entry.Address,
                    entry.Folder ?? "", DateTimeOffset.MinValue)));
                rows.AddRange(searches.Select(entry => new LocalSearchItem("history:" + entry.Id, entry.Query, "History",
                    "Run search again · " + entry.SearchedAt.LocalDateTime.ToString("g"), "", entry.SearchedAt)));
                Read("page notes", () => rows.AddRange(services.PageAnnotations.List().Select(entry => new LocalSearchItem("note:" + entry.Id,
                    entry.Source.Title, "Page note", entry.Note.Length == 0 ? entry.Anchor.Exact : entry.Note,
                    entry.Source.Address + " " + entry.Anchor.Exact + " " + entry.Note, entry.ModifiedAt))));
                if (historyAllowed) Read("research", () => rows.AddRange(services.ResearchTrails.List().Select(entry => new LocalSearchItem("research:" + entry.Id,
                    entry.Title, "Research", entry.Address, entry.Kind, entry.At))));
                Read("study sessions", () => rows.AddRange(services.StudySessions.List().Select(entry => new LocalSearchItem("study:" + entry.Id,
                    entry.Name, "Study session", "Restore " + entry.Tabs.Count + " tabs · " + entry.ModifiedAt.LocalDateTime.ToString("g"),
                    string.Join(" ", entry.Tabs.Select(tab => tab.Title + " " + tab.Address)), entry.ModifiedAt))));
                Read("offline articles", () => rows.AddRange(ReadingLibraryStore.Shared.Search("").Select(entry => new LocalSearchItem("reading:" + entry.Id,
                    entry.Title, "Reading", entry.SourceUrl + " · Saved " + entry.SavedUtc.LocalDateTime.ToString("g"),
                    entry.Byline + " " + entry.SiteName + " " + string.Join(" ", entry.Blocks.Select(block => block.Text)), entry.SavedUtc))));
                var notices = new List<string>();
                if (!historyAllowed) notices.Add("History and research are hidden while the history lock is enabled or unavailable.");
                if (unavailable.Count > 0) notices.Add("Could not read: " + string.Join(", ", unavailable) + ". Other sources are available.");
                return (Rows: (IReadOnlyList<LocalSearchItem>)rows, Notice: notices.Count == 0 ? null : string.Join(" ", notices));
            });
            if (!view.Retired) view.SetEntries(loaded.Rows, loaded.Notice);
        }
        catch (Exception error) { if (!view.Retired) view.SetError("The library could not be loaded. " + error.Message); }
    }

    internal void RefreshPalettePrivacy()
    {
        // The owner invokes this when selection changes, before another tab can reuse these actions.
        commandPaletteWindow?.Close();
        if (!CanSearchProfileLibrary)
        {
            unifiedLibraryWindow?.CloseForOwnerChange();
            foreach (var preview in libraryNotePreviews.ToArray()) preview.Close();
        }
    }

    internal void DisposePaletteAndLibrary()
    {
        commandPaletteWindow?.CloseForOwnerChange(); unifiedLibraryWindow?.CloseForOwnerChange();
        commandPaletteWindow = null; unifiedLibraryWindow = null;
        foreach (var preview in libraryNotePreviews.ToArray()) preview.Close();
        libraryNotePreviews.Clear();
    }
}





