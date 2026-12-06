using System.IO;
using System.Text.Json;
using System.Windows;
using CefSharp;
using CefSharp.Wpf.HwndHost;

namespace Corion.Shell;

public partial class MainWindow
{
    private static readonly JsonSerializerOptions BridgeJson = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private bool clearingBrowsingData => application.IsClearingBrowsingData;
    private string? settingsPageNotice;
    private bool profileClearFailed;

    private static bool SameLocalPage(string? address, string expectedAddress) =>
        Uri.TryCreate(address, UriKind.Absolute, out var current) && current.IsFile &&
        Uri.TryCreate(expectedAddress, UriKind.Absolute, out var expected) &&
        string.Equals(current.Host, expected.Host, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(current.LocalPath, expected.LocalPath, StringComparison.OrdinalIgnoreCase);

    private bool IsSettingsPage(string? address) => SameLocalPage(address, settingsAddress);

    private string ResolveInternalAddress(string address) =>
        string.Equals(address.TrimEnd('/'), "corion://research", StringComparison.OrdinalIgnoreCase) ? ResearchAddress :
        string.Equals(address.TrimEnd('/'), "corion://hunting", StringComparison.OrdinalIgnoreCase) ? HuntingAddress :
        string.Equals(address.TrimEnd('/'), "corion://engines", StringComparison.OrdinalIgnoreCase) ? EnginesPageAddress :
        string.Equals(address.TrimEnd('/'), "corion://factcheck", StringComparison.OrdinalIgnoreCase) ? FactCheckPageAddress :
        string.Equals(address.TrimEnd('/'), "corion://settings", StringComparison.OrdinalIgnoreCase) ? settingsAddress :
        string.Equals(address.TrimEnd('/'), "corion://extensions", StringComparison.OrdinalIgnoreCase) ? ExtensionSupport.ManagerAddress :
        string.Equals(address.TrimEnd('/'), "corion://start", StringComparison.OrdinalIgnoreCase) ? startAddress : address;

    private string? ResolveNavigation(string text)
    {
        var value = text.Trim();
        if (value.StartsWith("corion://", StringComparison.OrdinalIgnoreCase))
        {
            var resolved = ResolveInternalAddress(value);
            return resolved == value ? null : resolved;
        }
        return NavigationRouter.Resolve(value, settings.Current.SearchEndpoint);
    }

    private void OpenSettingsTab() => OpenSettingsTab(null);

    private static bool IsSettingsSection(string? section) => section is "history" or "logins" or "taskbar" or "updates" or "performance" or "hunting" or "general" or "look" or "mods" or "shield" or "profiles" or "extensions" or "study" or "about" or "companion" or "manage" or "payments";

    private void OpenSettingsTab(string? section)
    {
        if (clearingBrowsingData) return;
        CloseAllPopups();
        if (isFullscreen) ChangeFullscreen(false);
        var existing = tabs.FirstOrDefault(tab => !tab.IsPrivate && !tab.IsBurning && tab.BurnError is null &&
            IsSettingsPage(tab.Address));
        if (IsSettingsSection(section) && existing is not null &&
            (existing.SettingsDocumentId is null || !existing.Browser.CorionCanRunScripts())) existing = null;
        if (existing is not null)
        {
            SelectTab(existing);
            if (IsSettingsSection(section))
            {
                // A fragment navigation resets the native document handshake
                // without reloading the page. Select the category in place.
                var expected = JsonSerializer.Serialize(settingsAddress);
                existing.Browser.ExecuteScriptAsync("(() => { const expected = new URL(" + expected + "); " +
                    "const current = new URL(location.href); if (current.protocol === expected.protocol && " +
                    "current.hostname.toLowerCase() === expected.hostname.toLowerCase() && " +
                    "decodeURIComponent(current.pathname).toLowerCase() === decodeURIComponent(expected.pathname).toLowerCase()) " +
                    "window.corionSettings?.showSection(" + JsonSerializer.Serialize(section) + "); })();");
            }
        }
        else AddTab(settingsAddress + (IsSettingsSection(section) ? "#" + section : string.Empty));
    }

    private void OpenDashboardSettings(object sender, RoutedEventArgs e) => OpenSettingsTab();

    private void ReceiveSettingsMessage(BrowserTab tab, ChromiumWebBrowser browser, string type,
        IDictionary<string, object> message)
    {
        if (type == "corion.settings.tools.open") { ReceiveStudyToolsMessage(tab, browser, message); return; }
        if (type.StartsWith("corion.settings.updates.", StringComparison.Ordinal))
        { ReceiveUpdatesMessage(tab, browser, type, message); return; }
        if (!type.StartsWith("corion.settings.profiles.", StringComparison.Ordinal) && !type.StartsWith("corion.settings.cards.", StringComparison.Ordinal) && type is not ("corion.settings.get" or "corion.settings.set" or "corion.settings.clear" or "corion.settings.customization.open" or "corion.settings.mods.open" or "corion.settings.panels.open" or "corion.settings.shield.refresh" or
            "corion.settings.study.open" or "corion.settings.study.clear" or "corion.settings.pagenotes.open" or "corion.settings.pagenotes.clear" or "corion.settings.recovery.open" or "corion.settings.homepage.open" or "corion.settings.media.open" or
            "corion.settings.reminders.open" or "corion.settings.calculator.open" or "corion.settings.music.external" or
            "corion.settings.history.remove" or "corion.settings.history.clear" or "corion.settings.history.open" or
            "corion.settings.history.section" or "corion.settings.history.lock" or "corion.settings.history.unlock" or
            "corion.settings.history.enable" or "corion.settings.history.change" or "corion.settings.history.disable" or "corion.settings.history.reset" or
            "corion.settings.logins.add" or "corion.settings.logins.update" or "corion.settings.logins.remove" or
            "corion.settings.logins.clear" or "corion.settings.logins.open" or "corion.settings.logins.import" or
            "corion.settings.extensions.manage" or "corion.settings.extensions.install" or "corion.settings.extensions.store" or
            "corion.settings.taskbar.add" or "corion.settings.taskbar.edit" or "corion.settings.taskbar.remove" or
            "corion.settings.taskbar.up" or "corion.settings.taskbar.down" or "corion.settings.taskbar.restore" or "corion.settings.taskbar.clear" or "corion.settings.taskbar.recover") ||
            !message.TryGetValue("documentId", out var docValue) || docValue is not string documentId ||
            documentId.Length is 0 or > 80 ||
            !message.TryGetValue("requestId", out var requestValue) || requestValue is not string requestId ||
            requestId.Length is 0 or > 64) return;
        var key = message.TryGetValue("key", out var keyValue) ? keyValue as string : null;
        var notesSourcePage = services.Documents.CurrentPage(tab.Session.SessionId);
        var value = message.TryGetValue("value", out var settingValue) ? settingValue : null;
        var historyEpoch = ReadHistoryEpoch(message.TryGetValue("historyEpoch", out var epochValue) ? epochValue : null);
        if ((type == "corion.settings.get" || type.StartsWith("corion.settings.history.", StringComparison.Ordinal)) && historyEpoch is null) return;
        QueueUi(async () =>
        {
            if (!IsCurrentBrowser(tab, browser) || tab.IsBurning ||
                !IsSettingsPage(browser.Address)) return;
            if (type == "corion.settings.get")
            {
                RelockSettingsHistory(tab, send: false);
                tab.SettingsDocumentId = documentId;
                tab.IsHistorySection = value is true;
                tab.HistorySectionEpoch = historyEpoch!.Value;
                settings.Reload();
            }
            else if (tab.SettingsDocumentId != documentId) return;
            if (type == "corion.settings.history.section")
            {
                if (value is not bool isHistorySection) return;
                if (historyEpoch!.Value < tab.HistorySectionEpoch) return;
                tab.IsHistorySection = isHistorySection;
                tab.HistorySectionEpoch = historyEpoch.Value;
                if (!isHistorySection) RelockSettingsHistory(tab, send: false);
                SendSettingsSnapshot(tab, includeHistory: true);
                return;
            }
            string? error = null, notice = type == "corion.settings.get" ? settingsPageNotice : null;
            try
            {
                if (type == "corion.settings.set")
                {
                    if (key is null || value is null) throw new ArgumentException("A preference and value are required.");
                    if (key == "defaultProtectionEnabled")
                    {
                        if (value is not bool enabled) throw new ArgumentException("Shield default must be Hunting or Relaxing.");
                        if (!enabled && ProfileRules.IsOff("shield")) throw new InvalidOperationException("Shield can't be turned off in this profile.");
                        protection.IsEnabled = enabled;
                    }
                    else if (key == "aiHunting" && value is true && !Hunting.AnyConnected) { OpenAiHunting(); throw new InvalidOperationException("AI Hunting is disabled. Connect your AI agent first."); }
                    else settings.Update(key, value);
                }
                else if (type == "corion.settings.music.external")
                {
                    if (tab.IsPrivate || activeTab != tab || clearingBrowsingData)
                        throw new InvalidOperationException("Open normal Settings to launch Spotify outside Corion.");
                    var opened = OpenInVideoBrowser("https://open.spotify.com/", isPrivate: false);
                    notice = "Spotify opened in " + opened + ". Playback and sign-in use " + opened + "'s own profile.";
                }
                else if (type == "corion.settings.customization.open")
                {
                    ShowNativeCustomization();
                    notice = "Corion Mods live editor opened.";
                }
                else if (type is "corion.settings.reminders.open" or "corion.settings.calculator.open")
                {
                    if (activeTab != tab || clearingBrowsingData) throw new InvalidOperationException("Open the current Settings tab to use this tool.");
                    if (type == "corion.settings.reminders.open")
                    {
                        if (tab.IsPrivate || !CanOpenProfileReminders) throw new InvalidOperationException("Open normal Settings to manage your saved reminders.");
                        OpenReminders(); notice = "Reminders opened. Alerts run while Corion is open and catch up after a restart.";
                    }
                    else { OpenCalculator(); notice = "Calculator opened. Its history stays in that window."; }
                }
                else if (type.StartsWith("corion.settings.cards.", StringComparison.Ordinal))
                {
                    if (tab.IsPrivate || activeTab != tab || clearingBrowsingData) throw new InvalidOperationException("Open normal Settings to use your cards.");
                    notice = await ApplyCardAction(type["corion.settings.cards.".Length..], key);
                }
                else if (type.StartsWith("corion.settings.profiles.", StringComparison.Ordinal))
                {
                    if (tab.IsPrivate || activeTab != tab || clearingBrowsingData)
                        throw new InvalidOperationException("Open normal Settings to manage profiles.");
                    notice = await ApplyProfileAction(type["corion.settings.profiles.".Length..], documentId, key, value);
                }
                else if (type == "corion.settings.mods.open")
                {
                    if (tab.IsPrivate) throw new InvalidOperationException("Open a normal Settings tab to save profile Mods.");
                    OpenModsManager(value is "private-sound");
                    notice = "Corion Mods opened in a native window.";
                }
                else if (type is "corion.settings.pagenotes.open" or "corion.settings.pagenotes.clear")
                {
                    if (tab.IsPrivate || activeTab != tab || clearingBrowsingData || notesSourcePage is null || !IsCurrent(notesSourcePage))
                        throw new InvalidOperationException("Open normal Settings to manage saved page notes.");
                    if (type == "corion.settings.pagenotes.open") { OpenPageNotes(); notice = "Page notes opened."; }
                    else if (CorionMessageBox.Show(this, "Delete all page notes in this profile? Plain study notes and open pages are kept. This cannot be undone.",
                        "Clear page notes", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
                    {
                        if (!IsCurrent(notesSourcePage) || tab.SettingsDocumentId != documentId || clearingBrowsingData) return;
                        await Task.Run(services.PageAnnotations.Clear);
                        if (!IsCurrent(notesSourcePage) || tab.SettingsDocumentId != documentId || clearingBrowsingData) return;
                        notice = "Page notes cleared.";
                    }
                }
                else if (type is "corion.settings.study.open" or "corion.settings.study.clear" or "corion.settings.recovery.open" or "corion.settings.homepage.open" or "corion.settings.media.open")
                {
                    if (tab.IsPrivate) throw new InvalidOperationException("Open a normal Settings tab to manage saved study sessions and homepage media.");
                    if (clearingBrowsingData) throw new InvalidOperationException("Browsing data is being cleared.");
                    switch (type)
                    {
                        case "corion.settings.study.open":
                            OpenStudySessions();
                            notice = "Saved study sessions opened.";
                            break;
                        case "corion.settings.study.clear":
                            if (CorionMessageBox.Show(this, "Delete all saved study sessions from this profile? Open tabs will remain. This cannot be undone.",
                                "Corion study sessions", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
                            { services.StudySessions.Clear(); notice = "Saved study sessions cleared."; }
                            break;
                        case "corion.settings.recovery.open":
                            OpenRecoveryWindow();
                            notice = "Recovery opened if a previous session is available.";
                            break;
                        case "corion.settings.homepage.open":
                            OpenAppearanceEditor();
                            notice = "Homepage customization opened.";
                            break;
                        case "corion.settings.media.open":
                            OpenShortcutMediaLibrary();
                            notice = "Shortcut media library opened.";
                            break;
                    }
                }
                else if (type == "corion.settings.panels.open")
                {
                    OpenWebsitePanelManager();
                    notice = "Website panel opened.";
                }
                else if (type == "corion.settings.shield.refresh")
                {
                    await protection.Engine.RefreshAsync();
                    notice = "Brave filters updated. Reload open sites to apply the new page filters.";
                }
                else if (type.StartsWith("corion.settings.extensions.", StringComparison.Ordinal))
                {
                    if (clearingBrowsingData) throw new InvalidOperationException("Browsing data is being cleared.");
                    if (type == "corion.settings.extensions.store") OpenExtensionStore();
                    else ShowExtensionManager(installFromFolder: type == "corion.settings.extensions.install");
                }
                else if (type.StartsWith("corion.settings.taskbar.", StringComparison.Ordinal))
                {
                    if (tab.IsPrivate) throw new InvalidOperationException("Open Settings in a normal window to manage taskbar Favourites.");
                    if (clearingBrowsingData) throw new InvalidOperationException("Browsing data is being cleared.");
                    var action = type["corion.settings.taskbar.".Length..];
                    if (action is "add" or "edit")
                    {
                        if (value is not IDictionary<string, object> fields ||
                            !fields.TryGetValue("title", out var titleValue) || titleValue is not string title || title.Length > 120 ||
                            !fields.TryGetValue("url", out var urlValue) || urlValue is not string url || url.Length > 2048)
                            throw new ArgumentException("A website name and address are required.");
                        if (action == "add") services.Taskbar.AddFavourite(title, url);
                        else services.Taskbar.EditFavourite(key ?? string.Empty, title, url);
                    }
                    else if (action == "recover")
                    {
                        if (CorionMessageBox.Show(this, "Reset unreadable taskbar data? Corion will first keep an untouched backup, then reset taskbar history and Favourites. You may need to add your Favourites again.\n\nThe backup contains previous browsing metadata and is kept until you delete it yourself.",
                            "Recover Corion taskbar data", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
                        {
                            var backup = services.Taskbar.RecoverUnreadable();
                            notice = backup is null ? "Taskbar data is readable again; your entries were kept." : "Taskbar data reset. Backup saved to: " + backup;
                        }
                    }
                    else if (action == "clear")
                    {
                        if (CorionMessageBox.Show(this, "Clear Most visited, Recently visited and Recently closed taskbar history? Your Favourites will be kept.",
                            "Corion taskbar", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                            services.Taskbar.ClearHistory();
                    }
                    else if (action == "remove")
                    {
                        if (CorionMessageBox.Show(this, "Remove this website from taskbar Favourites?", "Corion taskbar",
                            MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes) services.Taskbar.RemoveFavourite(key ?? string.Empty);
                    }
                    else if (action == "restore") services.Taskbar.RestoreFavourite(key ?? string.Empty);
                    else services.Taskbar.MoveFavourite(key ?? string.Empty, action == "up" ? -1 : 1);
                    taskbarRecordError = null;
                }
                else if (type.StartsWith("corion.settings.logins.", StringComparison.Ordinal))
                {
                    if (tab.IsPrivate) throw new InvalidOperationException("Open a normal Settings tab to manage saved logins.");
                    if (clearingBrowsingData) throw new InvalidOperationException("Browsing data is being cleared.");
                    if (type == "corion.settings.logins.add") AddLoginManually();
                    else if (type == "corion.settings.logins.import") OpenLoginImport();
                    else if (type == "corion.settings.logins.clear")
                    {
                        if (CorionMessageBox.Show(this, "Delete all saved logins from this computer? This cannot be undone.",
                            "Corion saved logins", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
                            loginVault.Clear();
                    }
                    else
                    {
                        var entry = key is not null && Guid.TryParseExact(key, "N", out _)
                            ? loginVault.Summaries.FirstOrDefault(item => item.Id == key) : null;
                        if (entry is null) throw new ArgumentException("This saved login no longer exists.");
                        if (type == "corion.settings.logins.update") EditSavedLogin(entry.Id);
                        else if (type == "corion.settings.logins.open") AddTab(entry.Origin);
                        else if (CorionMessageBox.Show(this, "Delete the saved login for " + entry.Username + " at " + entry.Origin + "?",
                            "Corion saved logins", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                            loginVault.Remove(entry.Id);
                    }
                }
                else if (type.StartsWith("corion.settings.history.", StringComparison.Ordinal))
                {
                    if (historyEpoch != tab.HistorySectionEpoch) throw new InvalidOperationException("Search History has changed. Wait for the current view to connect.");
                    if (tab.IsPrivate) throw new InvalidOperationException("Open a normal Settings tab to manage search history.");
                    if (clearingBrowsingData) throw new InvalidOperationException("Browsing data is being cleared.");
                    var action = type["corion.settings.history.".Length..];
                    if (action is "enable" or "unlock" or "change" or "disable" or "lock" or "reset")
                        await ManageHistoryLockAsync(tab, browser, action);
                    else if (!CanViewSettingsHistory(tab))
                        throw new InvalidOperationException("Unlock Search History before viewing or changing saved searches.");
                    else if (type == "corion.settings.history.clear")
                    {
                        searchHistory.Clear();
                        searchHistoryError = null;
                    }
                    else
                    {
                        var entry = key is not null && Guid.TryParseExact(key, "N", out _)
                            ? searchHistory.Entries.FirstOrDefault(item => item.Id == key) : null;
                        if (entry is null) throw new ArgumentException("This search is no longer in history.");
                        if (type == "corion.settings.history.remove") searchHistory.Remove(entry.Id);
                        else
                        {
                            var target = ResolveNavigation(entry.Query);
                            if (target is not null && AddTab(target) is { } openedTab)
                                RememberSubmittedSearch(openedTab, entry.Query);
                        }
                    }
                }
                else if (type == "corion.settings.clear")
                {
                    if (tab.IsPrivate) throw new InvalidOperationException("Open normal Settings to clear saved profile data. Private tabs only hold temporary website data.");
                    if (CorionMessageBox.Show(this, "Clear browsing data for profile “" + ProfilePaths.CurrentDisplayName + "”?\n\n" +
                        "This closes its open normal and private tabs, signs websites out, and removes website cookies/cache/storage, installed extensions and their data, search and taskbar history, site zoom levels, research trails, recovery snapshots, rescued drafts, AI Hunting chats, Watches and notification receipts.\n\n" +
                        "Bookmarks, saved logins, study sessions, page notes, workspaces, offline articles, permission choices, download rules, downloaded files and appearance settings are kept. Delete saved collections separately in their libraries. Other profiles are unaffected. This cannot be undone.",
                        "Clear Corion profile data", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
                    { SendSettingsSnapshot(tab, requestId, notice: "Clear cancelled. No data changed."); return; }
                    application.BeginBrowsingPurge();
                    try { Chats.Clear(); notice = await ClearBrowsingDataAsync(tab); }
                    finally { application.FinishBrowsingPurge(); }
                }
                else if (settings.LoadError is Exception loadError)
                    error = "Saved settings could not be loaded: " + loadError.Message;
            }
            catch (Exception failure) { error = failure.Message; }
            SendSettingsSnapshot(tab, requestId, error, notice,
                includeHistory: type == "corion.settings.get" || type.StartsWith("corion.settings.history.", StringComparison.Ordinal),
                includeLogins: type == "corion.settings.get" || type.StartsWith("corion.settings.logins.", StringComparison.Ordinal),
                includeTaskbar: type == "corion.settings.get" || type.StartsWith("corion.settings.taskbar.", StringComparison.Ordinal),
                includeProfiles: type == "corion.settings.get" || type.StartsWith("corion.settings.profiles.", StringComparison.Ordinal),
                includeCards: type == "corion.settings.get" || type.StartsWith("corion.settings.cards.", StringComparison.Ordinal));
            if (type == "corion.settings.get" && notice == settingsPageNotice) settingsPageNotice = null;
        });
    }

    private void SendSettingsSnapshot(BrowserTab tab, string requestId = "", string? error = null, string? notice = null,
        bool includeHistory = false, bool includeLogins = false, bool includeTaskbar = false, bool includeProfiles = false, bool includeCards = false)
    {
        if (tab.SettingsDocumentId is not { } documentId || !IsCurrentBrowser(tab, tab.Browser) ||
            !IsSettingsPage(tab.Browser.Address) || !tab.Browser.CorionCanRunScripts()) return;
        var current = settings.Current;
        var historyAllowed = CanViewSettingsHistory(tab);
        var payload = JsonSerializer.Serialize(new
        {
            documentId, requestId,
            preferences = new
            {
                current.StartupBehavior, current.UiLanguage, current.SearchEndpoint, current.SearchSuggestionsEnabled, current.ClockFont, current.QuickbarPosition,
                current.BackgroundDim, current.ShieldAggressiveness, current.HibernationMinutes, current.TabMemoryLimitMb, current.PerformanceMode, current.ReduceMotion, current.AskToSaveLogins, current.AskToSaveCards, current.ShowTaskbarHistory,
                current.ThemePreset, current.UiContrast, current.BookmarksBarMode,
                current.ShowHomeLogo, current.ShowHomeClock, current.ShowHomeShortcuts, current.ShowHomeBlockedCount, current.AutoHomeShortcuts,
                current.ToolbarOrder, current.ToolbarHiddenItems, current.ShowTabPreviews, current.DownloadRingColor, current.DownloadNotifications, current.WatchNotifications,
                current.BrowserLayout, current.CenteredAddressBar, current.MinimalUrl, current.AddressLoadingProgress, current.FramelessMode, current.RoundedWebFrame,
                current.SidePeek, current.FollowWindowsTheme, current.ChromeTint, current.TabSize, current.ScrollingTabs, current.FloatingAddressBar, current.AiHunting, current.HomeSky, current.DayNight, current.Companion, current.CompanionVoice, current.CompanionSize, current.CompanionFurs, current.HomeWeather, current.WeatherPlace,
                current.PrivateAudioEnabled, current.PrivateAudioMuted, current.PrivateAudioVolume,
                current.MusicWidgetEnabled, current.MusicPlayerSource, current.MusicPlayerCustomUrl, current.VideoBrowser,
                defaultProtectionEnabled = protection.IsEnabled
            },
            hunting = tab.IsPrivate ? null : new { connected = Hunting.AnyConnected, agent = AiHunting.NameOf(Hunting.Default), level = Hunting.Level, agents = Hunting.Providers().Where(item => item.Connected).Select(item => new { item.Id, item.Name, item.Kind, item.Model, isDefault = item.Id == Hunting.Default }).ToArray() },
            darkTheme = current.DarkTheme,
            newTags = NewTags.Unseen(settings),
            version = ReleaseInfo.DisplayVersion,
            privateSoundSelected = current.PrivateAmbientTrack.Length > 0,
            shieldEngineStatus = protection.Engine.StatusText,
            shieldEngineReady = protection.Engine.IsReady,
            history = !historyAllowed ? [] : includeHistory ? searchHistory.Entries.Select(entry => new { entry.Id, entry.Query, entry.SearchedAt }).ToArray() : null,
            historyAllowed,
            historyEpoch = tab.HistorySectionEpoch,
            historyAccessRevision = tab.HistoryAccessRevision,
            historyLockEnabled = services.HistoryLock.IsEnabled,
            historyLockManageAllowed = !tab.IsPrivate,
            historyLockError = services.HistoryLock.LoadError,
            historyError = tab.IsPrivate ? "Private tabs do not show saved search history." :
                historyAllowed ? searchHistory.LoadError?.Message ?? searchHistory.SaveError?.Message ?? searchHistoryError : null,
            logins = includeLogins && !tab.IsPrivate ? loginVault.Summaries : null,
            loginsAllowed = !tab.IsPrivate,
            loginsError = tab.IsPrivate ? "Open a normal Settings tab to manage saved logins." : loginVault.LoadError,
            favourites = includeTaskbar ? (tab.IsPrivate ? [] : services.Taskbar.Favourites.Select(entry =>
                new { entry.Id, entry.Title, entry.Url, hidden = services.Taskbar.IsHidden(entry.Url) }).ToArray()) : null,
            taskbarAllowed = !tab.IsPrivate,
            taskbarNeedsRecovery = !tab.IsPrivate && services.Taskbar.LoadError is not null,
            taskbarError = tab.IsPrivate ? "Open Settings in a normal window to manage Favourites." : services.Taskbar.LoadError ?? services.Taskbar.SaveError ?? taskbarRecordError,
            taskbarStatus = application.Taskbar?.LastError,
            profiles = includeProfiles && !tab.IsPrivate ? ProfilesForSettings(documentId) : null,
            cards = includeCards && !tab.IsPrivate ? CardsForSettings() : null,
            shieldTotals = new { today = protection.Stats.Totals().Today, week = protection.Stats.Totals().Week, all = protection.Stats.Totals().All, days = protection.Stats.LastDays(7) },
            wordmarkPicture = ModsMediaStore.Resolve(current.Customization?.WordmarkPicture ?? "")?.AbsoluteUri,
            notificationStatus = WindowsNotificationAdapter.LastError,
            error, notice
        }, BridgeJson);
        var expected = JsonSerializer.Serialize(settingsAddress);
        tab.Browser.ExecuteScriptAsync("(() => { const expected = new URL(" + expected + "); " +
            "const current = new URL(location.href); if (current.protocol === expected.protocol && " +
            "current.hostname.toLowerCase() === expected.hostname.toLowerCase() && " +
            "decodeURIComponent(current.pathname).toLowerCase() === decodeURIComponent(expected.pathname).toLowerCase()) " +
            "window.corionSettings?.receive(" + payload + "); })();");
    }

    private void ApplyNativePreferences()
    {
        if (!Dispatcher.CheckAccess()) { QueueUi(ApplyNativePreferences); return; }
        if (closed) return;
        var finishLookChange = BeginLookChange();
        ApplyLanguagePreference();
        ApplyAppearancePreferences();
        ApplyShellPresentation();
        ApplyBrowserLayout();
        ApplyModsPreferences();
        ApplyModsVisuals();
        ApplyMusicWidgetPreferences();
        RefreshShortcutFolders();
        RefreshExtensionPins();
        if (!settings.Current.ShowTabPreviews)
        { ClearTabPreviews(); }
        UpdateAddressText();
        CancelSearchCompletions(clearCache: !OnlineSearchSuggestionsEnabled);
        CancelHomepageSuggestions(clearCache: !OnlineSearchSuggestionsEnabled);
        if (addressEditing && AddressSuggestionsPopup.IsOpen) QueueAddressSuggestionsRefresh();
        protection.StrictBlocking = settings.Current.ShieldAggressiveness == "strict";
        foreach (var tab in tabs)
        {
            ApplyDashboardAppearance(tab);
            if (CanUseLogins(tab, tab.Browser) && tab.Browser.CorionCanRunScripts())
            {
                tab.Browser.ExecuteScriptAsync("window.corionLoginCaptureEnabled=" + (settings.Current.AskToSaveLogins ? "true" : "false") + ";");
                InstallLoginObserver(tab, tab.Browser, tab.Browser.Address);
            }
            SendSettingsSnapshot(tab);
        }
        ApplyTabOptions();
        UpdateSidePeekWatch();
        UpdateCompanion();
        RefreshHuntingViews();
        finishLookChange();
    }

    private void ApplyDashboardAppearance(BrowserTab tab, bool preview = false)
    {
        if (IsPrivateStartPage(tab.Browser.Address)) { ApplyPrivateHomepagePreferences(tab); return; }
        if (!IsCurrentBrowser(tab, tab.Browser) || !IsNormalStartPage(tab.Browser.Address)) return;
        var current = AppearancePreferences;
        // Provider labels apply immediately. Legacy dashboard appearance must
        // finish its adoption handshake before native values can replace it.
        var appearance = JsonSerializer.Serialize(new { clockFont = settings.HasSavedPreferences ? current.ClockFont : null,
            quickbarPosition = settings.HasSavedPreferences ? current.QuickbarPosition : null,
            backgroundDim = settings.HasSavedPreferences ? (double?)current.BackgroundDim : null,
            themePreset = current.ThemePreset, uiContrast = current.UiContrast,
            showHomeLogo = current.ShowHomeLogo, showHomeClock = current.ShowHomeClock,
            showHomeShortcuts = current.ShowHomeShortcuts, showHomeBlockedCount = current.ShowHomeBlockedCount,
            version = ReleaseInfo.DisplayVersion, testerBuild = AppEdition.IsSeparate, preview, reduceMotion = current.ReduceMotion, composition = current.Appearance,
            mods = BuildModsDashboardPayload(), homeSky = current.HomeSky, dayNight = current.DayNight,
            weather = current.HomeWeather && current.WeatherPlace.Length > 0 ? HomeWeather.Latest : null,
            searchEndpoint = current.SearchEndpoint, searchProvider = NavigationRouter.SearchProviderName(current.SearchEndpoint),
            autoShortcuts = current.AutoHomeShortcuts, topSites = current.AutoHomeShortcuts && !IsPrivateWindow ? HomeTopSites() : [] }, BridgeJson);
        ExecuteDashboardScript(tab, "window.corionDashboard?.updatePreferences(" + appearance + ");");
        if(tab!=modsEditTab) PublishSavedModsVisuals(tab);
        if (current.HomeWeather && current.WeatherPlace.Length > 0 && !IsPrivateWindow) _ = RefreshHomeWeatherAsync(current.WeatherPlace);
    }

    /// <summary>Most visited sites for the start page (one per site, internal pages left out), with the icon when Corion has it.</summary>
    private object[] HomeTopSites()
    {
        try
        {
            return services.Taskbar.MostVisited().Where(site => !FaviconService.IsInternalAddress(site.Url)).Take(16)
                .Select(site => (object)new { url = site.Url, title = site.Title, icon = IconDataUri(services.Favicons.GetCached(site.Url)) }).ToArray();
        }
        catch (Exception error) when (TaskbarStore.IsStorageFailure(error) || error is InvalidOperationException or UriFormatException) { return []; }
    }

    private static string? IconDataUri(System.Windows.Media.ImageSource image)
    {
        if (image is not System.Windows.Media.Imaging.BitmapSource bitmap || ReferenceEquals(image, FaviconService.GlobeIcon) || ReferenceEquals(image, FaviconService.CorionIcon)) return null;
        try
        {
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
            using var stream = new MemoryStream();
            encoder.Save(stream);
            return stream.Length < 40_000 ? "data:image/png;base64," + Convert.ToBase64String(stream.ToArray()) : null;
        }
        catch (Exception error) when (error is NotSupportedException or InvalidOperationException or ArgumentException) { return null; }
    }

    private async Task RefreshHomeWeatherAsync(string place)
    {
        var before = HomeWeather.Latest;
        var now = await HomeWeather.ReadAsync(place);
        if (closed || now is null || now == before || !settings.Current.HomeWeather || settings.Current.WeatherPlace != place) return;
        var script = "window.corionDashboard?.updatePreferences(" + JsonSerializer.Serialize(new { homeSky = settings.Current.HomeSky, dayNight = settings.Current.DayNight, weather = now }, BridgeJson) + ");";
        foreach (var tab in tabs.Where(tab => IsCurrentBrowser(tab, tab.Browser) && IsNormalStartPage(tab.Browser.Address))) ExecuteDashboardScript(tab, script);
    }

    private void RestoreStartupTabs()
    {
        if (application.TryRestoreGroupedStartup(this)) return;
        BrowserTab? restoredSelection = null;
        if (settings.Current.StartupBehavior == "restore")
        {
            try
            {
                foreach (var saved in SessionSnapshotStore.Read().Take(100))
                {
                    try
                    {
                        var restored = AddTab(saved.Address, false, false, saved.SessionId, saved.IsPinned, saved.KeepAwake, isVertical: saved.IsVertical, dormant: true);
                        if (restored is not null)
                        {
                            RestoreTabGroup(restored, saved);
                            RestoreSavedTabState(restored, saved);
                            if (saved.IsSelected && restoredSelection is null) restoredSelection = restored;
                        }
                    }
                    catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
                    { System.Diagnostics.Trace.TraceWarning("A saved tab could not be restored: {0}", failure.Message); }
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
            {
                CorionMessageBox.Show("Some previous tabs could not be restored. " + error.Message,
                    "Corion", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        if (tabs.Count == 0) AddTab();
        else
        {
            RefreshTabGroupStrip();
            if (tabs.Any(tab => tab.IsVertical)) SetVerticalSidebarOpen(true);
            SelectTab(restoredSelection ?? tabs[0]);
            RestoreSavedSplitView();
        }
    }

    private void SaveSessionSnapshot(bool requireSuccess = false)
    {
        try
        {
            application.SaveBrowserSession(this, requireSuccess);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            if (requireSuccess) throw;
            System.Diagnostics.Trace.TraceError("Session snapshot could not be saved: {0}", error);
        }
    }
}
