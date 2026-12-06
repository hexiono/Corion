using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;

namespace Corion.Shell;

/// <summary>
/// Standard browser shortcuts that did nothing in the QA report (COR-010, COR-013):
/// Alt+Home, Alt+F/E, Shift+Alt+T, F10, F6, Ctrl+Shift+M, Shift+Alt+N, Ctrl+D,
/// Ctrl+Shift+D and Alt+Space. Alt+D, Ctrl+E and Ctrl+F4 reuse existing actions.
/// </summary>
public partial class MainWindow
{
    private bool HandleExtraShortcut(ShellShortcut shortcut)
    {
        switch (shortcut.Action)
        {
            case ShellAction.GoHome:
                if (activeTab is { } tab && !clearingBrowsingData && !tab.IsBurning) Navigate(tab, startAddress);
                return true;
            case ShellAction.OpenMenu:
                if (isFullscreen) ChangeFullscreen(false);
                CloseAllPopups();
                ShowAppMenu();
                return true;
            case ShellAction.FocusToolbar: FocusToolbar(); return true;
            case ShellAction.CycleFocus: CycleFocusRegion(forward: true); return true;
            case ShellAction.CycleFocusBack: CycleFocusRegion(forward: false); return true;
            case ShellAction.Profiles:
                if (isFullscreen) ChangeFullscreen(false);
                OpenProfileSwitcher();
                return true;
            case ShellAction.SplitView:
                if (splitLeft is not null) EndSplitView();
                else if (activeTab is { } current) StartSplitView(current);
                return true;
            case ShellAction.BookmarkPage:
                if (isFullscreen) ChangeFullscreen(false);
                OpenBookmarkPopover();
                return true;
            case ShellAction.BookmarkAllTabs: BookmarkAllTabs(); return true;
            case ShellAction.SystemMenu:
                // Alt+Space then X maximizes, N minimizes, as in every Windows app.
                var origin = PointToScreen(new Point(8, 32));
                var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
                SystemCommands.ShowSystemMenu(this, new Point(origin.X / dpi.DpiScaleX, origin.Y / dpi.DpiScaleY));
                return true;
        }
        return false;
    }

    /// <summary>Gives Win32 focus back to the WPF window, then focuses a toolbar control.</summary>
    private void FocusShellElement(UIElement element)
    {
        if (HwndSource.FromVisual(this) is HwndSource source) SetNativeFocus(source.Handle);
        element.Focus();
        Keyboard.Focus(element);
    }

    private void FocusToolbar()
    {
        if (isFullscreen) ChangeFullscreen(false);
        CloseAllPopups();
        UIElement target = BackButton.IsEnabled ? BackButton : ReloadButton.IsEnabled ? ReloadButton : MenuButton;
        FocusShellElement(target);
    }

    /// <summary>F6 / Shift+F6: address bar → toolbar → page, like Chrome.</summary>
    private void CycleFocusRegion(bool forward)
    {
        if (isFullscreen) ChangeFullscreen(false);
        var region = AddressBar.IsKeyboardFocusWithin ? 0 : NavigationToolbar.IsKeyboardFocusWithin ? 1 : 2;
        var next = forward ? (region + 1) % 3 : (region + 2) % 3;
        switch (next)
        {
            case 0: FocusAddressBar(); break;
            case 1: FocusToolbar(); break;
            default:
                if (activeTab?.Browser is { IsVisible: true } view && !IsStartPage(activeTab.Address))
                {
                    keyboardFocusTarget = null;
                    view.Focus();
                }
                else FocusAddressBar();
                break;
        }
    }

    /// <summary>Ctrl+Shift+D: saves every open web page into one new bookmark folder.</summary>
    private void BookmarkAllTabs()
    {
        if (closed || clearingBrowsingData) return;
        var pages = tabs.Where(tab => !tab.IsBurning && Uri.TryCreate(tab.Address, UriKind.Absolute, out var uri) &&
                (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            .Select(tab => (Address: tab.Address!, Title: string.IsNullOrWhiteSpace(tab.Title) ? tab.Address! : tab.Title.Trim()))
            .DistinctBy(page => page.Address).ToArray();
        if (pages.Length == 0)
        {
            CorionMessageBox.Show(this, "There are no open web pages to bookmark.", "Bookmark all tabs", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var folders = GetBookmarkFolders();
        var baseName = "Tabs " + DateTime.Now.ToString("d MMM yyyy HH:mm", CultureInfo.CurrentCulture);
        var folder = baseName;
        for (var i = 2; folders.Contains(folder, StringComparer.OrdinalIgnoreCase); i++) folder = baseName + " (" + i + ")";
        // Corion keeps one bookmark per address, so pages that are already
        // bookmarked stay where they are instead of moving into the new folder.
        var next = bookmarks.ToList();
        var added = 0;
        foreach (var page in pages.Where(page => !next.Any(item => item.Address == page.Address)))
        {
            next.Add(new BookmarkEntry(page.Title.Length > 180 ? page.Title[..180] : page.Title, page.Address, folder));
            added++;
        }
        var kept = pages.Length - added;
        if (added == 0)
        {
            CorionMessageBox.Show(this, "All open pages are already bookmarked.", "Bookmark all tabs", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (SaveBookmarksAndFolders(next, folders.Append(folder)))
        {
            UpdateBookmarkIndicator();
            CorionMessageBox.Show(this, $"Saved {added} tab{(added == 1 ? "" : "s")} in the bookmark folder \"{folder}\"." +
                (kept > 0 ? $" {kept} already bookmarked {(kept == 1 ? "page stays" : "pages stay")} in {(kept == 1 ? "its" : "their")} current place." : ""),
                "Bookmark all tabs", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }
}

public partial class MainWindow
{
    /// <summary>Middle-click on a tab closes it, as in every other browser (QA COR-013).</summary>
    private void CloseTabOnMiddleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle || sender is not FrameworkElement { DataContext: BrowserTab tab }) return;
        e.Handled = true;
        if (clearingBrowsingData || tab.IsBurning || tab.IsTransferring) return;
        CloseTab(tab);
    }
}
