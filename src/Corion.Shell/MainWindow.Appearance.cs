using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;

namespace Corion.Shell;

public partial class MainWindow
{
    private readonly Dictionary<string, Button> utilityButtons = new(StringComparer.Ordinal);
    private BookmarkManagerWindow? bookmarkManager;
    internal event Action? BookmarkUiChanged;

    private void InitializeAppearance()
    {
        utilityButtons.Add("logins", PasswordsButton);
        utilityButtons.Add("player", MediaPlayerButton);
        utilityButtons.Add("music", MusicFinderButton);
        utilityButtons.Add("dock", DockButton);
        utilityButtons.Add("reminders", RemindersButton);
        utilityButtons.Add("calculator", CalculatorButton);
        utilityButtons.Add("hunting", HuntingButton);
        utilityButtons.Add("extensions", ExtensionsButton);
        utilityButtons.Add("downloads", DownloadsButton);
        utilityButtons.Add("settings", SettingsButton);
        utilityButtons.Add("menu", MenuButton);
        FavouritesBar.MouseRightButtonUp += OpenFavouritesBarMenu;
        // Follow Windows High Contrast being switched on or off while Corion runs.
        System.ComponentModel.PropertyChangedEventHandler contrastChanged = (_, change) =>
        {
            if (change.PropertyName == nameof(SystemParameters.HighContrast))
                Dispatcher.BeginInvoke(new Action(ApplyAppearancePreferences));
        };
        SystemParameters.StaticPropertyChanged += contrastChanged;
        Closed += (_, _) => SystemParameters.StaticPropertyChanged -= contrastChanged;
    }

    private Task PrimeVisibleFaviconsAsync()
    {
        if (closed || IsPrivateWindow) return Task.CompletedTask;
        // Capture UI-owned collections here; disk reads and decoding run after the first page reveal.
        var addresses = bookmarks.Take(24).Select(bookmark => bookmark.Address)
            .Concat(searchHistory.Entries.Take(8).Select(entry => SuggestionIcons.SiteAddress(entry.Query)).OfType<string>()).ToArray();
        return Task.Run(() => services.Favicons.PrimeCacheAsync(addresses));
    }

    private void ApplyAppearancePreferences()
    {
        if (closed) return;
        var preferences = AppearancePreferences;
        ShellMotion.SetReduceMotion(this, preferences.ReduceMotion);
        ForgetStartPageSnapshot();
        var high = preferences.UiContrast == "high" || SystemParameters.HighContrast;
        var palette = preferences.ThemePreset switch
        {
            // 5.0 The new age: a private window is always a darker, cooler night (also in the light theme),
            // so it can't be mistaken for a normal window. Plain colours, no glow.
            _ when IsPrivateWindow && !UiOptions.PrivateTorchChrome => new[] { "#08090C", "#0D0F13", "#121419", "#050608", "#0B0C10", "#1E222A", "#5D6675", "#181B21", "#252932", "#20242C", "#F2F4F8", "#AEB4BF", "#8C93A0", "#8C93A0" },
            "black" => new[] { "#000000", "#080808", "#101010", "#000000", "#080808", "#262626", "#686868", "#202020", "#343434", "#363636", "#F5F5F5", "#B8B8B8", "#999999", "#999999" },
            // Light: Brave-like light chrome. Text and icons are dark, so the high-contrast override below differs.
            "light" => new[] { "#F1F3F4", "#FFFFFF", "#FFFFFF", "#FFFFFF", "#E8EAED", "#FFFFFF", "#9AA0A6", "#E6E8EB", "#D9DCE0", "#DADCE0", "#1F1F1F", "#474747", "#6B6B6B", "#3C4043" },
            "stone" => new[] { "#191715", "#211E1B", "#282421", "#12110F", "#201D1A", "#413C36", "#8F8578", "#34302B", "#49423A", "#4A443D", "#FAF7F1", "#C7C0B7", "#AAA298", "#B8ADA0" },
            // UiOptions.PrivateTorchChrome: private windows are a darker cave, with the selected tab lit by torch orange.
            _ when UiOptions.PrivateTorchChrome && IsPrivateWindow => new[] { "#0E0B09", "#120E0B", "#1A1410", "#0A0807", "#100C0A", "#2A1D14", "#D67A34", "#22180F", "#30221A", "#2A2018", "#F3EBDD", "#C9BBA6", "#A39580", "#D67A34" },
            // UiOptions.WarmChrome: the start page's warm brown and cream instead of charcoal.
            _ when UiOptions.WarmChrome => new[] { "#1C1612", "#211A15", "#2A211A", "#140F0C", "#1A1410", "#3A2C22", "#8A6A4E", "#33271F", "#45352A", "#3A2E25", "#F3EBDD", "#C9BBA6", "#A39580", "#B08A66" },
            _ => new[] { "#101010", "#141414", "#181818", "#090909", "#121212", "#303030", "#646464", "#282828", "#383838", "#333333", "#F5F5F5", "#B6B6B6", "#999999", "#999999" }
        };
        string[] keys = ["ChromeBackground", "ChromePanel", "ChromeRaised", "ChromeInput", "ChromeIdleTab",
            "ChromeSelectedTab", "ChromeSelectedEdge", "ChromeHover", "ChromePressed", "ChromeDivider",
            "ChromeText", "ChromeSecondaryText", "ChromeMutedText", "ChromeFocus"];
        if (high && preferences.ThemePreset == "light")
        {
            palette[6] = "#202020";
            palette[9] = "#7A7A7A";
            palette[10] = "#000000";
            palette[11] = "#111111";
            palette[12] = "#2A2A2A";
            palette[13] = "#000000";
        }
        else if (high)
        {
            palette[6] = "#EEEEEE";
            palette[9] = "#808080";
            palette[10] = "#FFFFFF";
            palette[11] = "#EEEEEE";
            palette[12] = "#D8D8D8";
            palette[13] = "#FFFFFF";
        }
        // UI/UX report UX-HC: with Windows High Contrast on, the frame uses the system's
        // High Contrast colours (as Chrome does), not Corion's own greys.
        if (SystemParameters.HighContrast)
        {
            static string Hex(Color color) => "#" + color.R.ToString("X2") + color.G.ToString("X2") + color.B.ToString("X2");
            palette = new[]
            {
                Hex(SystemColors.WindowColor), Hex(SystemColors.WindowColor), Hex(SystemColors.ControlColor), Hex(SystemColors.WindowColor),
                Hex(SystemColors.WindowColor), Hex(SystemColors.ControlColor), Hex(SystemColors.HighlightColor), Hex(SystemColors.ControlColor),
                Hex(SystemColors.ControlColor), Hex(SystemColors.WindowTextColor), Hex(SystemColors.WindowTextColor), Hex(SystemColors.WindowTextColor),
                Hex(SystemColors.GrayTextColor), Hex(SystemColors.HighlightColor)
            };
        }
        for (var index = 0; index < keys.Length; index++)
        {
            var color = (Color)ColorConverter.ConvertFromString(palette[index]);
            if (!high && index <= 9) color = ChromeTints.Mix(color, preferences.ChromeTint, preferences.ThemePreset == "light");
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            Resources[keys[index]] = brush;
        }
        // The toolbar is the selected tab's colour; in the light theme that and ChromeInput are both white, so the
        // address field disappeared. Light uses the window grey for it, as Chrome does; the dark themes keep ChromeInput.
        var lightFields = preferences.ThemePreset == "light" && !IsPrivateWindow && !SystemParameters.HighContrast;
        Resources["ChromeAddressField"] = Resources[lightFields ? "ChromeBackground" : "ChromeInput"];

        // Burn orange for menu text: the pale tone cannot be read on the light menu.
        var burnText = new SolidColorBrush((Color)ColorConverter.ConvertFromString(
            preferences.ThemePreset == "light" && !IsPrivateWindow && !SystemParameters.HighContrast ? "#A34700" : "#FFB36B"));
        burnText.Freeze();
        Resources["ChromeBurnText"] = burnText;

        ApplyCanvasChromePreferences(high);

        // Reorder only the small WPF utility buttons inside their existing strip.
        // The native browser host keeps its visual parent and ownership.
        var order = preferences.ToolbarOrder.Where(utilityButtons.ContainsKey).Where(key => key != "menu")
            .Concat(utilityButtons.Keys.Where(key => key != "menu")).Distinct(StringComparer.Ordinal).Append("menu").ToArray();
        foreach (var divider in UtilityToolstrip.Children.OfType<Border>().ToArray()) UtilityToolstrip.Children.Remove(divider);
        for (var index = 0; index < order.Length; index++)
        {
            var button = utilityButtons[order[index]];
            var previous = UtilityToolstrip.Children.IndexOf(button);
            if (previous != index)
            {
                UtilityToolstrip.Children.Remove(button);
                UtilityToolstrip.Children.Insert(index, button);
            }
            button.Visibility = order[index] != "menu" && preferences.ToolbarHiddenItems.Contains(order[index], StringComparer.Ordinal)
                ? Visibility.Collapsed : Visibility.Visible;
        }
        RefreshProfileSwitcherLayout();
        RefreshUtilityDividers();
        if (activeFlyoutAnchor is { Visibility: Visibility.Collapsed }) CloseAllPopups();
        RefreshBookmarksBar();
        foreach (var tab in tabs.Where(candidate => ExtensionSupport.IsManagerPage(candidate.Address)))
            ApplyExtensionManagerAppearance(tab);
    }

    private void RefreshBookmarksBar()
    {
        if (closed) return;
        var mode = settings.Current.BookmarksBarMode;
        var address = activeTab?.Address;
        var visible = !isFullscreen && mode != "hidden" &&
            (mode == "always" || activeTab is not null && IsStartPage(address));
        // An empty bar only held a hint row; it stays away until the first bookmark or folder exists (29 Nov).
        if (visible && !bookmarks.Any() && !GetBookmarkFolders().Any()) visible = false;
        FavouritesBar.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        BookmarksRow.Height = new GridLength(visible ? 34 : 0); // UI preview: room for the rounded chips
        FavouritesItems.Children.Clear();
        if (!visible) return;

        // Keep the compact strip bounded; the manager retains access to every entry.
        const int maximumItems = 24;
        var rootBookmarks = bookmarks.Where(bookmark => string.IsNullOrWhiteSpace(bookmark.Folder)).Take(maximumItems + 1).ToArray();
        var folders = GetBookmarkFolders().Take(maximumItems + 1).ToArray();
        foreach (var bookmark in rootBookmarks.Take(maximumItems))
            FavouritesItems.Children.Add(CreateBookmarkButton(bookmark));
        foreach (var folder in folders.Take(Math.Max(0, maximumItems - FavouritesItems.Children.Count)))
        {
            var button = new Button { Style = (Style)FindResource("BookmarkBarButton"), ToolTip = folder };
            var icon = new Path { Data = (Geometry)FindResource("FolderGlyph"), Width = 16, Height = 16,
                Stretch = Stretch.Uniform, StrokeThickness = 1.4 };
            icon.SetResourceReference(Shape.StrokeProperty, "ChromeSecondaryText");
            button.Content = CreateBookmarkButtonContent(icon, folder);
            AutomationProperties.SetName(button, "Bookmark folder: " + folder);
            button.Click += (_, _) => OpenBookmarkFolder(button, folder);
            button.PreviewMouseRightButtonUp += (_, e) => { e.Handled = true; OpenBookmarkFolderActions(button, folder); };
            FavouritesItems.Children.Add(button);
        }
        if (rootBookmarks.Length + folders.Length > maximumItems)
        {
            var more = new Button { Style = (Style)FindResource("BookmarkBarButton"), Content = "More bookmarks…", ToolTip = "Open every bookmark and folder in the manager" };
            AutomationProperties.SetName(more, "More bookmarks and folders");
            more.Click += (_, _) => ShowBookmarkManager();
            FavouritesItems.Children.Add(more);
        }

        if (FavouritesItems.Children.Count == 0)
        {
            var hint = new Button { Content = "Add bookmarks with the star · Manage folders", Style = (Style)FindResource("BookmarkBarButton"),
                MaxWidth = 320, ToolTip = "Save a website with the bookmark star, or create a folder" };
            hint.SetResourceReference(Control.ForegroundProperty, "ChromeSecondaryText");
            if (UiOptions.PlainBookmarksHint)
            {
                hint.Content = "Bookmark a site with the star and it shows up here";
                hint.Background = Brushes.Transparent; hint.BorderThickness = new Thickness(0); hint.FontStyle = FontStyles.Italic;
                hint.SetResourceReference(Control.ForegroundProperty, "ChromeMutedText");
            }
            hint.Click += ManageFavouritesClick;
            FavouritesItems.Children.Add(hint);
            // Close the hint (and the empty bar with it).
            var dismiss = new Button { Style = (Style)FindResource("ToolbarButton"), Width = 22, Height = 22, Margin = new Thickness(2, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center, ToolTip = "Hide this hint" };
            var x = new Path { Data = (Geometry)FindResource("CloseGlyph"), Style = (Style)FindResource("Glyph"), Width = 9, Height = 9 };
            dismiss.Content = x;
            AutomationProperties.SetName(dismiss, "Hide the bookmarks hint");
            dismiss.Click += (_, _) => { BookmarkHintDismissed = true; RefreshBookmarksBar(); };
            FavouritesItems.Children.Add(dismiss);
        }
    }

    private static string BookmarkHintMarker => ProfilePaths.FilePath("bookmark-hint-dismissed");

    private bool BookmarkHintDismissed
    {
        get { try { return File.Exists(BookmarkHintMarker); } catch { return false; } }
        set { try { if (value) File.WriteAllText(BookmarkHintMarker, DateTime.UtcNow.ToString("O")); else File.Delete(BookmarkHintMarker); } catch { } }
    }

    private Button CreateBookmarkButton(BookmarkEntry bookmark)
    {
        var button = new Button { Style = (Style)FindResource("BookmarkBarButton"), ToolTip = bookmark.Title + "\n" + bookmark.Address };
        button.Content = CreateBookmarkButtonContent(new Image { Source = GetBookmarkIcon(bookmark.Address), Width = 16, Height = 16 }, bookmark.Title);
        AutomationProperties.SetName(button, bookmark.Title);
        button.Click += (_, _) => NavigateToBookmark(bookmark);
        button.PreviewMouseRightButtonUp += (_, e) => { e.Handled = true; OpenBookmarkActions(button, bookmark); };
        return button;
    }

    private Grid CreateBookmarkButtonContent(FrameworkElement icon, string title)
    {
        var content = new Grid();
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        icon.VerticalAlignment = VerticalAlignment.Center;
        content.Children.Add(icon);
        var display = AppearanceOptions.From(AppearancePreferences).BookmarkDisplay;
        var label = new TextBlock { Text = display == "short" && title.Length > 16 ? title[..16] + "…" : title,
            Visibility = display == "icons" ? Visibility.Collapsed : Visibility.Visible, Margin = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        Grid.SetColumn(label, 1);
        content.Children.Add(label);
        return content;
    }

    private ContextMenu CreateBookmarkMenu() => new() { Style = (Style)FindResource("TabMenuStyle") };

    private void AddBookmarkCommand(ContextMenu menu, string title, Action command, bool enabled = true)
    {
        var item = new MenuItem { Header = title, Style = (Style)FindResource("TabMenuItemStyle"), IsEnabled = enabled };
        item.Click += (_, _) => command();
        menu.Items.Add(item);
    }

    private void OpenBookmarkFolder(Button anchor, string folder)
    {
        var menu = CreateBookmarkMenu();
        foreach (var bookmark in bookmarks.Where(item => string.Equals(item.Folder, folder, StringComparison.OrdinalIgnoreCase)).Take(50))
        {
            var item = new MenuItem { Header = CreateBookmarkButtonContent(new Image { Source = GetBookmarkIcon(bookmark.Address), Width = 16, Height = 16 }, bookmark.Title),
                ToolTip = bookmark.Address, Style = (Style)FindResource("TabMenuItemStyle") };
            AutomationProperties.SetName(item, bookmark.Title);
            item.Click += (_, _) => NavigateToBookmark(bookmark);
            menu.Items.Add(item);
        }
        if (menu.Items.Count == 0) AddBookmarkCommand(menu, "This folder is empty", () => { }, false);
        menu.Items.Add(new Separator { Style = (Style)FindResource("AppMenuSeparatorStyle") });
        AddBookmarkCommand(menu, "Open all in tabs", () => OpenBookmarkFolderInTabs(folder, this), menu.Items.Count > 1);
        AddBookmarkCommand(menu, "Manage this folder…", () => ShowBookmarkManager(folder));
        OpenMenu(anchor, menu);
    }

    private void OpenBookmarkFolderActions(Button anchor, string folder)
    {
        var menu = CreateBookmarkMenu();
        AddBookmarkCommand(menu, "Open all in tabs", () => OpenBookmarkFolderInTabs(folder, this),
            bookmarks.Any(item => string.Equals(item.Folder, folder, StringComparison.OrdinalIgnoreCase)));
        AddBookmarkCommand(menu, "Rename folder…", () => EditBookmarkFolder(folder));
        AddBookmarkCommand(menu, "Manage bookmarks…", () => ShowBookmarkManager(folder));
        AddBookmarkCommand(menu, "Remove folder (keep bookmarks)", () => DeleteBookmarkFolder(folder));
        OpenMenu(anchor, menu);
    }

    private void OpenBookmarkActions(Button anchor, BookmarkEntry bookmark)
    {
        var menu = CreateBookmarkMenu();
        AddBookmarkCommand(menu, "Open bookmark", () => NavigateToBookmark(bookmark));
        AddBookmarkCommand(menu, "Edit bookmark / move to folder…", () => EditBookmark(bookmark));
        AddBookmarkCommand(menu, "Remove bookmark", () => DeleteBookmark(bookmark));
        AddBookmarkCommand(menu, "Manage bookmarks…", () => ShowBookmarkManager(bookmark.Folder));
        OpenMenu(anchor, menu);
    }

    private void OpenFavouritesBarMenu(object sender, MouseButtonEventArgs e)
    {
        if (e.Handled) return;
        e.Handled = true;
        var menu = CreateBookmarkMenu();
        AddBookmarkCommand(menu, "New folder…", () => EditBookmarkFolder(null));
        AddBookmarkCommand(menu, "Manage bookmarks…", () => ShowBookmarkManager());
        OpenMenu(ManageFavouritesButton, menu);
    }

    private void ManageFavouritesClick(object sender, RoutedEventArgs e) => ShowBookmarkManager();

    private void ShowBookmarkManager(string? folder = null)
    {
        if (closed) return;
        CloseAllPopups();
        if (bookmarkManager is not null) { bookmarkManager.Activate(); return; }
        bookmarkManager = new BookmarkManagerWindow(this, folder);
        try { bookmarkManager.ShowDialog(); }
        finally { bookmarkManager = null; }
    }

    internal IReadOnlyList<BookmarkEntry> SavedBookmarks => bookmarks;
    internal ImageSource GetBookmarkIcon(string address) => services.Favicons.GetCached(address, IsPrivateWindow);
    internal IReadOnlyList<string> GetBookmarkFolders() => services.BookmarkFolders
        .Concat(bookmarks.Select(item => item.Folder).OfType<string>()).Where(name => !string.IsNullOrWhiteSpace(name))
        .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToArray();

    internal BookmarkEntry? CurrentPageBookmark()
    {
        if (!TryGetBookmarkAddress(out var address) || activeTab is null) return null;
        var title = activeTab.Title;
        return new BookmarkEntry(string.IsNullOrWhiteSpace(title) ? address : title, address);
    }

    internal void NavigateToBookmark(BookmarkEntry bookmark)
    {
        if (!closed && activeTab is { IsBurning: false, IsTransferring: false }) Navigate(activeTab, bookmark.Address);
    }

    internal bool SaveBookmark(BookmarkEntry? previous, BookmarkEntry updated)
    {
        var next = bookmarks.ToList();
        var index = previous is null ? -1 : next.IndexOf(previous);
        if (previous is not null && index < 0) return false;
        if (next.Where((_, itemIndex) => itemIndex != index).Any(item => item.Address == updated.Address))
        {
            CorionMessageBox.Show(bookmarkManager ?? (Window)this, "This address is already bookmarked. Edit the existing bookmark instead.",
                "Corion", MessageBoxButton.OK, MessageBoxImage.Information);
            return false;
        }
        if (index < 0) next.Add(updated); else next[index] = updated;
        return SaveBookmarkCollection(next);
    }

    /// <summary>Moves a bookmark into a folder, or out of all folders when <paramref name="folder"/> is null (QA COR-022).</summary>
    internal bool MoveBookmarkToFolder(BookmarkEntry bookmark, string? folder)
    {
        var current = bookmarks.FirstOrDefault(item => item.Address == bookmark.Address);
        if (current is null || string.Equals(current.Folder, folder, StringComparison.OrdinalIgnoreCase)) return false;
        return SaveBookmark(current, current with { Folder = folder });
    }

    /// <summary>Puts <paramref name="moving"/> just before or after <paramref name="target"/> (QA COR-022).</summary>
    internal bool ReorderBookmark(BookmarkEntry moving, BookmarkEntry target, bool after)
    {
        var next = bookmarks.ToList();
        var from = next.FindIndex(item => item.Address == moving.Address);
        if (from < 0 || next.FindIndex(item => item.Address == target.Address) < 0) return false;
        var item = next[from];
        next.RemoveAt(from);
        var to = next.FindIndex(entry => entry.Address == target.Address) + (after ? 1 : 0);
        next.Insert(to, item);
        return SaveBookmarkCollection(next);
    }

    /// <summary>Opens every bookmark in a folder as tabs; asks first for a big folder (QA COR-023).</summary>
    internal void OpenBookmarkFolderInTabs(string folder, Window owner)
    {
        var pages = bookmarks.Where(item => string.Equals(item.Folder, folder, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (pages.Length == 0 || closed || clearingBrowsingData) return;
        if (pages.Length > 15 && CorionMessageBox.Show(owner, $"Open {pages.Length} tabs from \"{folder}\"?", "Open all in tabs",
            MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        for (var i = 0; i < pages.Length; i++) AddTab(pages[i].Address, select: i == 0);
    }

    internal bool DeleteBookmark(BookmarkEntry bookmark)
    {
        var next = bookmarks.ToList();
        if (!next.Remove(bookmark)) return false;
        return SaveBookmarkCollection(next);
    }

    private bool SaveBookmarkCollection(List<BookmarkEntry> next)
    {
        if (closed || clearingBrowsingData) return false;
        try
        {
            ShellUserData.WriteBookmarks(next);
            bookmarks.Clear();
            bookmarks.AddRange(next);
            services.NotifyBookmarksChanged();
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ReportBookmarkError(error);
            return false;
        }
    }

    internal bool SaveBookmarkFolder(string? previous, string name)
    {
        if (closed || clearingBrowsingData || string.IsNullOrWhiteSpace(name)) return false;
        name = name.Trim();
        var existing = GetBookmarkFolders();
        if (existing.Any(folder => !string.Equals(folder, previous, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(folder, name, StringComparison.OrdinalIgnoreCase))) return false;
        var nextFolders = existing.Where(folder => !string.Equals(folder, previous, StringComparison.OrdinalIgnoreCase)).Append(name).ToArray();
        var next = bookmarks.Select(item => previous is not null && string.Equals(item.Folder, previous, StringComparison.OrdinalIgnoreCase)
            ? item with { Folder = name } : item).ToList();
        return SaveBookmarksAndFolders(next, nextFolders);
    }

    internal bool DeleteBookmarkFolder(string folder)
    {
        var nextFolders = GetBookmarkFolders().Where(name => !string.Equals(name, folder, StringComparison.OrdinalIgnoreCase)).ToArray();
        var next = bookmarks.Select(item => string.Equals(item.Folder, folder, StringComparison.OrdinalIgnoreCase)
            ? item with { Folder = null } : item).ToList();
        return SaveBookmarksAndFolders(next, nextFolders);
    }

    private bool SaveBookmarksAndFolders(List<BookmarkEntry> next, IEnumerable<string> nextFolders)
    {
        if (closed || clearingBrowsingData) return false;
        var originalFolders = services.BookmarkFolders.ToArray();
        var folderSnapshot = nextFolders.ToArray();
        try
        {
            ShellUserData.WriteBookmarkFolders(folderSnapshot);
            try { ShellUserData.WriteBookmarks(next); }
            catch
            {
                // A failed bookmark write retains the previous list. Restore
                // the folder names too; any rollback failure is logged.
                try { ShellUserData.WriteBookmarkFolders(originalFolders); }
                catch (Exception rollback) when (rollback is IOException or UnauthorizedAccessException)
                { CrashLog.Write("Bookmark folder rollback failed", rollback); }
                throw;
            }
            bookmarks.Clear();
            bookmarks.AddRange(next);
            services.BookmarkFolders.Clear();
            services.BookmarkFolders.AddRange(folderSnapshot);
            services.NotifyBookmarksChanged();
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ReportBookmarkError(error);
            return false;
        }
    }

    private void ReportBookmarkError(Exception error) => CorionMessageBox.Show(bookmarkManager ?? (Window)this,
        "The bookmark change could not be saved. " + error.Message, "Corion", MessageBoxButton.OK, MessageBoxImage.Error);

    internal void EditBookmark(BookmarkEntry bookmark)
    {
        CloseAllPopups();
        var editor = new BookmarkEditorWindow(bookmarkManager ?? (Window)this, bookmark, GetBookmarkFolders());
        if (editor.ShowDialog() == true && editor.Result is { } result) SaveBookmark(bookmark, result);
    }

    /// <summary>Creates or renames a folder; returns the saved name, or null when nothing was saved.</summary>
    internal string? EditBookmarkFolder(string? folder)
    {
        CloseAllPopups();
        var editor = new BookmarkFolderEditorWindow(bookmarkManager ?? (Window)this, folder, GetBookmarkFolders());
        return editor.ShowDialog() == true && editor.FolderName is { } name && SaveBookmarkFolder(folder, name) ? name : null;
    }

    private void DisposeAppearance()
    {
        FavouritesBar.MouseRightButtonUp -= OpenFavouritesBarMenu;
        bookmarkManager?.Close();
        bookmarkManager = null;
        utilityButtons.Clear();
    }
}
