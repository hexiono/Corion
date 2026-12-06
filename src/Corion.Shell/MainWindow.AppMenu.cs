using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;

namespace Corion.Shell;

/// <summary>
/// The app menu (≡), laid out like Brave's: sections with an icon on every row, shortcuts on the
/// right, chevrons for submenus and a zoom row. At the top sits the tools tray: toolbar icons that
/// were dragged into the menu. Tiles drag back out onto the toolbar; toolbar icons drop in here.
/// All colours are the Chrome* theme brushes, so the menu follows Light, Charcoal, Black and Stone.
/// </summary>
public partial class MainWindow
{
    // 16×16 line icons for rows that have no toolbar glyph of their own.
    private static readonly Dictionary<string, string> MenuIcons = new(StringComparer.Ordinal)
    {
        ["newtab"] = "M2,3 L14,3 L14,13 L2,13 Z M2,6 L14,6 M8,8 L8,12 M6,10 L10,10",
        ["window"] = "M1.5,2.5 L14.5,2.5 L14.5,13.5 L1.5,13.5 Z M1.5,5.5 L14.5,5.5",
        ["private"] = "M1.5,6.5 L14.5,6.5 M4,6.5 L5.2,2.5 L10.8,2.5 L12,6.5 M2.5,11 A2.25,2.25 0 1 1 7,11 A2.25,2.25 0 1 1 2.5,11 M9,11 A2.25,2.25 0 1 1 13.5,11 A2.25,2.25 0 1 1 9,11 M7,10.6 C7.6,10.1 8.4,10.1 9,10.6",
        ["palette"] = "M2,2 L14,2 L14,14 L2,14 Z M5,6 L7,8 L5,10 M8.5,10 L11,10",
        ["library"] = "M2,2 L5,2 L5,14 L2,14 Z M6.5,2 L9.5,2 L9.5,14 L6.5,14 Z M11,3 L13.8,2.2 L15,13.6 L12.2,14.4 Z",
        ["workspaces"] = "M1.5,1.5 L7,1.5 L7,7 L1.5,7 Z M9,1.5 L14.5,1.5 L14.5,7 L9,7 Z M1.5,9 L7,9 L7,14.5 L1.5,14.5 Z M9,9 L14.5,9 L14.5,14.5 L9,14.5 Z",
        ["find"] = "M11,6.5 A4.5,4.5 0 1 1 2,6.5 A4.5,4.5 0 1 1 11,6.5 M10,10 L14.5,14.5",
        ["reopen"] = "M3,5 A6,6 0 1 1 2,10 M1,2 L1,6 L5,6",
        ["screenshot"] = "M1.5,5 L1.5,2 L4.5,2 M11.5,2 L14.5,2 L14.5,5 M14.5,11 L14.5,14 L11.5,14 M4.5,14 L1.5,14 L1.5,11 M5,8 A3,3 0 1 1 11,8 A3,3 0 1 1 5,8",
        ["translate"] = "M1.5,3 L8.5,3 M5,1.5 L5,3 M3,3 C3.5,7 6,9.5 8.5,10.5 M7,3 C6.5,7 4,9.5 1.5,10.5 M9,15 L11.5,8 L14,15 M10,12.5 L13,12.5",
        ["phone"] = "M4.5,1 L11.5,1 L11.5,15 L4.5,15 Z M7,12.5 L9,12.5",
        ["study"] = "M1,4 L8,1.5 L15,4 L8,6.5 Z M4,5.5 L4,10 C6,12 10,12 12,10 L12,5.5 M15,4 L15,8.5",
        ["tabs"] = "M1.5,5 L1.5,14 L14.5,14 L14.5,5 Z M1.5,5 L1.5,2.5 L7,2.5 L8,5",
        ["tools"] = "M10.5,1.5 A3.5,3.5 0 0 0 6.6,6.3 L1.5,11.4 L4.6,14.5 L9.7,9.4 A3.5,3.5 0 0 0 14.5,5.5 L12,8 L8,4 Z",
        ["brush"] = "M14.5,1.5 L7,9 M7,9 C5,8 2.5,9 2.5,11.5 C2.5,13 1.5,14 1,14.5 C4,15 7.5,14 7,9",
        ["profile"] = "M10.5,5 A2.5,2.5 0 1 1 5.5,5 A2.5,2.5 0 1 1 10.5,5 M2.5,14.5 C3,10.5 13,10.5 13.5,14.5",
        ["update"] = "M13,6 A5.5,5.5 0 1 0 13,10 M13,2 L13,6 L9,6 M8,5 L8,8.5 L10,10",
        ["recover"] = "M8,1.5 L14,4 L14,8 C14,11.5 11,14 8,14.5 C5,14 2,11.5 2,8 L2,4 Z M5.5,8 L7.3,9.8 L10.5,6.5",
        ["start"] = "M1.5,7.5 L8,2 L14.5,7.5 M3.5,6 L3.5,14 L12.5,14 L12.5,6 M6.5,14 L6.5,10 L9.5,10 L9.5,14",
        ["close"] = "M3,3 L13,13 M13,3 L3,13",
        ["fullscreen"] = "M1.5,5.5 L1.5,1.5 L5.5,1.5 M10.5,1.5 L14.5,1.5 L14.5,5.5 M14.5,10.5 L14.5,14.5 L10.5,14.5 M5.5,14.5 L1.5,14.5 L1.5,10.5",
        ["exit"] = "M6,2 L2,2 L2,14 L6,14 M10,4.5 L13.5,8 L10,11.5 M13.5,8 L5.5,8",
        ["theme"] = "M8,1.5 A6.5,6.5 0 1 0 8,14.5 Z M8,1.5 A6.5,6.5 0 0 1 8,14.5",
        ["panel"] = "M1.5,2.5 L14.5,2.5 L14.5,13.5 L1.5,13.5 Z M10,2.5 L10,13.5",
        ["notes"] = "M3,1.5 L10,1.5 L13,4.5 L13,14.5 L3,14.5 Z M10,1.5 L10,4.5 L13,4.5 M5.5,8 L10.5,8 M5.5,11 L9,11",
        ["shield"] = "M8,1.5 L14,4 L14,8 C14,11.5 11,14 8,14.5 C5,14 2,11.5 2,8 L2,4 Z",
    };

    // Toolbar tools that can live on the toolbar or in the menu: key → (label, glyph resource).
    private static readonly (string Key, string Label, string Glyph)[] ToolbarTools =
    {
        ("player", "Media player", "MediaPlayerGlyph"), ("music", "Music finder", "MusicGlyph"), ("logins", "Logins", "KeyGlyph"),
        ("dock", "Notes tray", "DockGlyph"), ("reminders", "Reminders", "RemindersGlyph"), ("calculator", "Calculator", "CalculatorGlyph"), ("hunting", "AI Hunting", "HuntingGlyph"),
        ("extensions", "Extensions", "ExtensionsGlyph"), ("downloads", "Downloads", "DownloadGlyph"), ("settings", "Settings", "SettingsGlyph"),
    };

    private ContextMenu? appMenu;

    private void OpenAppMenu(object sender, RoutedEventArgs e) => ShowAppMenu();

    private void ShowAppMenu()
    {
        var menu = new ContextMenu { Style = (Style)FindResource("AppMenuStyle") };
        appMenu = menu;
        menu.Closed += (_, _) => { if (ReferenceEquals(appMenu, menu)) appMenu = null; };
        var canCustomize = !IsPrivateWindow && activeTab?.IsPrivate != true;

        // About twenty rows so the whole menu fits on a 1080p screen, like Brave's. Nothing was removed:
        // less-used commands moved into the submenus next to their relatives.
        menu.Items.Add(CreateToolsTrayItem(canCustomize));
        Separate(menu);
        Row(menu, "New tab", "newtab", "Ctrl+T", NewTab);
        Row(menu, "New window", "window", "Ctrl+N", () => application.NewBrowserWindow(false));
        Row(menu, "New private window", "private", "Ctrl+Shift+N", () => application.NewBrowserWindow(true));
        Separate(menu);
        Row(menu, "Command palette", "palette", "Ctrl+K", OpenCommandPalette);
        Row(menu, settings.Current.AiHunting ? "AI Hunting" : "AI Hunting (off)", "@HuntingGlyph", NewTags.IsNew(settings, "hunting") ? UiText.T("New") : "", OpenAiHunting, canCustomize);
        Row(menu, "History and library", "@HistoryGlyph", "Ctrl+Shift+L", OpenUnifiedLibrary, CanSearchProfileLibrary);
        menu.Items.Add(BookmarksSubmenu());
        Row(menu, "Downloads", "@DownloadGlyph", "Ctrl+J", () => { CloseAllPopups(); ShowDownloads(MenuButton, new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); });
        Row(menu, "Saved logins", "@KeyGlyph", "", () => OpenSettingsTab("logins"));
        Row(menu, "Extensions", "@ExtensionsGlyph", "", () => ShowExtensionManager());
        Separate(menu);
        menu.Items.Add(MenuPanel(BuildZoomRow()));
        Separate(menu);
        Row(menu, "Find in page", "find", "Ctrl+F", ShowFind);
        Sub(menu, "Page tools", "screenshot", sub =>
        {
            var reader = Row(sub, "Reader Mode", "@ReaderGlyph", "", () => { }, CanExtractReader());
            reader.Click += async (_, _) => await OpenReaderModeAsync();
            Row(sub, "Screenshot of visible area", "screenshot", "Ctrl+Shift+S", () => TakeScreenshot(false), CanTakeScreenshot);
            Row(sub, "Screenshot of full page", "screenshot", "", () => TakeScreenshot(true), CanTakeScreenshot);
            Separate(sub);
            Row(sub, "Translate page…", "translate", "", async () => await TranslateCurrentPageAsync());
            Row(sub, "Translate selected text…", "translate", "", async () => await TranslateSelectedTextAsync());
            Row(sub, "Save article for offline reading", "@ReaderGlyph", "", async () => await SaveCurrentArticleAsync(), CanSearchProfileLibrary);
            Row(sub, "Offline reading library", "library", "", OpenReadingLibrary, CanSearchProfileLibrary);
            Separate(sub);
            Row(sub, "Share page to phone…", "phone", "", () => SharePageToPhone(), CanUsePageTools(activeTab) &&
                Uri.TryCreate(activeTab?.Address, UriKind.Absolute, out var phoneAddress) && phoneAddress.Scheme is "http" or "https");
        });
        Sub(menu, "Study and research", "study", sub =>
        {
            Row(sub, "Saved study sessions", "study", "", OpenStudySessions);
            Row(sub, "Save this study session…", "study", "", () => SaveStudySession());
            Row(sub, "Page notes", "notes", "", OpenPageNotes);
            Row(sub, "Research trails", "@HistoryGlyph", "", OpenResearchTrails);
            Row(sub, "Research export…", "notes", "", () => OpenResearchExport());
        });
        Sub(menu, "Tabs and workspaces", "tabs", sub =>
        {
            Row(sub, "New private tab", "private", "Ctrl+Shift+P", NewPrivateTab);
            Row(sub, "Workspaces", "workspaces", "", OpenWorkspaces, CanAccessSavedWorkspaces);
            Separate(sub);
            Row(sub, "Search open tabs", "find", "Ctrl+Shift+A", ToggleTabSearch);
            Row(sub, "Find duplicate tabs", "tabs", "", OpenDuplicateTabs);
            Row(sub, "Reopen closed tab", "reopen", "Ctrl+Shift+T", ReopenClosedTab, !IsPrivateWindow && services.ClosedTabs.CanRestore);
            Row(sub, "Close selected tabs", "close", "Ctrl+W", CloseSelectedTabs);
            Row(sub, "Corion start page", "start", "", () => { if (activeTab is not null) Navigate(activeTab, startAddress); });
        });
        Sub(menu, "More tools", "tools", sub =>
        {
            Row(sub, "Performance", "tools", "Shift+Esc", OpenPerformancePanel);
            Row(sub, "Floating media player", "@MediaPlayerGlyph", "", () => { if (activeTab is { } tab) OpenFloatingPlayer(tab); });
            Row(sub, "Music finder", "@MusicGlyph", "", () => { CloseAllPopups(); OpenMusicFinder(MenuButton, new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); });
            Row(sub, "Calculator", "@CalculatorGlyph", "", OpenCalculator);
            Row(sub, "Reminders", "@RemindersGlyph", "", OpenReminders);
            Row(sub, "Corion Watch", "update", "", OpenWatchInbox);
            Separate(sub);
            Row(sub, "Site controls", "shield", "", OpenSiteControls);
            Row(sub, "Website side panels", "panel", "", OpenWebsitePanelManager);
            Row(sub, "Shortcut decks", "workspaces", "", OpenShortcutDecks);
            Row(sub, "Shortcut media library", "library", "", OpenShortcutMediaLibrary);
            Row(sub, "Download rules", "@DownloadGlyph", "", OpenDownloadRules);
            Row(sub, "Saved form drafts", "notes", "", OpenFormDrafts);
            Separate(sub);
            Row(sub, "Browser setup", "start", "", OpenBrowserSetup, CanOpenProfileExperience);
            Row(sub, "Backup and recovery", "recover", "", OpenProfileBackup, CanOpenProfileExperience);
        });
        Separate(menu);
        Sub(menu, "Customize", "brush", sub =>
        {
            Sub(sub, "Theme", "theme", themes =>
            {
                foreach (var (key, label) in new[] { ("light", "Light"), ("charcoal", "Charcoal"), ("black", "Black"), ("stone", "Stone") })
                {
                    var item = Row(themes, label, "theme", "", () => settings.Update("themePreset", key), canCustomize);
                    item.IsChecked = settings.Current.ThemePreset == key;
                }
            });
            Row(sub, "Corion Mods", "@ModsGlyph", "", () => OpenModsManager());
            Row(sub, "Customize appearance", "brush", "", OpenAppearanceEditor, canCustomize);
            Row(sub, "Corion Mods / saved presets", "@ModsGlyph", "", OpenLiveModsEditor, canCustomize);
            Row(sub, "Arrange toolbar", "workspaces", "", OpenToolbarArrangement, canCustomize);
        });
        Row(menu, "Profiles (" + ProfilePaths.CurrentDisplayName + ")", "profile", "", OpenProfilesManager);
        Sub(menu, "Updates", "update", sub =>
        {
            Row(sub, "Automatic updates", "update", "", OpenBrowserUpdates);
            Row(sub, "What's new in " + ReleaseInfo.Short, "notes", NewTags.IsNew(settings, "log") ? UiText.T("New") : "", ShowReleaseLog);
            Row(sub, "Updates and release notes", "notes", "", () => OpenSettingsTab("updates"));
        });
        if (services.Recovery.ReadPending() is not null) Row(menu, "Recover previous session…", "recover", "", OpenRecoveryWindow);
        if (profileClearFailed) Row(menu, "Retry clearing browsing data", "reopen", "", async () => await RetryProfileClearAsync());
        Row(menu, "Settings", "@SettingsGlyph", "", OpenSettingsTab);
        Separate(menu);
        Row(menu, "Exit", "exit", "", Close); // fullscreen is the button on the zoom row (F11)

        // Right edge of the menu under the right edge of ≡, like Brave (12 px is the shadow margin).
        OpenMenu(MenuButton, menu, (popup, target, _) =>
            [new CustomPopupPlacement(new Point(target.Width - popup.Width + 12, target.Height - 6), PopupPrimaryAxis.Horizontal)]);
    }

    // ---------- rows ----------

    private MenuItem Row(ItemsControl parent, string header, string icon, string gesture, Action action, bool enabled = true)
    {
        var item = new MenuItem { Header = header, InputGestureText = gesture, IsEnabled = enabled, Style = (Style)FindResource("AppMenuItemStyle"), Icon = MenuIcon(icon) };
        item.Click += (_, _) => action();
        parent.Items.Add(item);
        return item;
    }

    private MenuItem Sub(ItemsControl parent, string header, string icon, Action<MenuItem> build)
    {
        var item = new MenuItem { Header = header, Style = (Style)FindResource("AppMenuItemStyle"), Icon = MenuIcon(icon) };
        build(item);
        parent.Items.Add(item);
        return item;
    }

    private void Separate(ItemsControl parent) => parent.Items.Add(new Separator { Style = (Style)FindResource("AppMenuSeparatorStyle") });

    private MenuItem MenuPanel(FrameworkElement content) => new() { Header = content, Style = (Style)FindResource("AppMenuPanelStyle") };

    /// <summary>"@Name" uses a toolbar glyph resource; anything else a key in <see cref="MenuIcons"/>.</summary>
    private Path MenuIcon(string name)
    {
        var data = name.StartsWith('@') ? (Geometry)FindResource(name[1..])
            : name.StartsWith("page:", StringComparison.Ordinal) ? Geometry.Parse(PageMenuIcons.TryGetValue(name[5..], out var p) ? p : PageMenuIcons["dot"])
            : Geometry.Parse(MenuIcons.TryGetValue(name, out var d) ? d : MenuIcons["tools"]);
        var path = new Path { Data = data, Width = 16, Height = 16, Stretch = Stretch.Uniform, StrokeThickness = 1.4,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round };
        path.SetResourceReference(Shape.StrokeProperty, "ChromeSecondaryText");
        return path;
    }

    private MenuItem BookmarksSubmenu()
    {
        var saved = new MenuItem { Header = "Bookmarks", Style = (Style)FindResource("AppMenuItemStyle"), Icon = MenuIcon("@StarGlyph") };
        saved.Items.Add(new MenuItem { Header = "Loading…", IsEnabled = false, Style = (Style)FindResource("AppMenuItemStyle") });
        var built = false;
        saved.SubmenuOpened += (_, _) =>
        {
            if (built) return;
            built = true;
            saved.Items.Clear();
            Row(saved, "Manage bookmarks and folders", "@FolderGlyph", "", () => ShowBookmarkManager());
            Separate(saved);
            var any = false;
            foreach (var bookmark in bookmarks.Where(item => Uri.TryCreate(item.Address, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https").Take(30))
            {
                any = true;
                var item = new MenuItem { Header = bookmark.Title, ToolTip = bookmark.Address, Style = (Style)FindResource("AppMenuItemStyle"),
                    Icon = new Image { Source = GetBookmarkIcon(bookmark.Address), Width = 16, Height = 16 } };
                item.Click += (_, _) => { if (activeTab is not null) Navigate(activeTab, bookmark.Address); };
                saved.Items.Add(item);
            }
            if (!any) saved.Items.Add(new MenuItem { Header = "No saved bookmarks yet", IsEnabled = false, Style = (Style)FindResource("AppMenuItemStyle") });
        };
        return saved;
    }

    // ---------- zoom row ----------

    private FrameworkElement BuildZoomRow()
    {
        var row = new Grid { Margin = new Thickness(10, 0, 8, 0), MinHeight = 30 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var icon = MenuIcon("@ZoomGlyph");
        icon.VerticalAlignment = VerticalAlignment.Center;
        icon.HorizontalAlignment = HorizontalAlignment.Left;
        row.Children.Add(icon);
        var label = new TextBlock { Text = "Zoom", VerticalAlignment = VerticalAlignment.Center };
        label.SetResourceReference(TextBlock.ForegroundProperty, "ChromeText");
        Grid.SetColumn(label, 1);
        row.Children.Add(label);

        var controls = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(controls, 2);
        var percent = new TextBlock { Width = 46, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FontSize = 12.5 };
        percent.SetResourceReference(TextBlock.ForegroundProperty, "ChromeText");
        void Refresh() => percent.Text = (activeTab?.ZoomPercent ?? 100) + "%";
        Refresh();
        controls.Children.Add(MenuZoomButton("M3,8 L13,8", "Zoom out", () => { ChangeZoom(-1); Refresh(); }));
        controls.Children.Add(percent);
        controls.Children.Add(MenuZoomButton("M3,8 L13,8 M8,3 L8,13", "Zoom in", () => { ChangeZoom(1); Refresh(); }));
        var divider = new Border { Width = 1, Height = 18, Margin = new Thickness(6, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center };
        divider.SetResourceReference(Border.BackgroundProperty, "ChromeDivider");
        controls.Children.Add(divider);
        controls.Children.Add(MenuZoomButton(MenuIcons["fullscreen"], "Fullscreen (F11)", () => { appMenu?.SetCurrentValue(ContextMenu.IsOpenProperty, false); ChangeFullscreen(true); }));
        row.Children.Add(controls);
        return row;
    }

    private Button MenuZoomButton(string glyph, string name, Action action)
    {
        var button = new Button { Style = (Style)FindResource("ToolbarButton"), Width = 28, Height = 26, ToolTip = name,
            Content = new Path { Data = Geometry.Parse(glyph), Style = (Style)FindResource("Glyph"), Width = 12, Height = 12 } };
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) => action();
        return button;
    }
}
