using System.Windows;
using System.Windows.Controls;

namespace Corion.Shell;

public partial class MainWindow
{
    private void OpenBookmarkPopover()
    {
        if (!BeginToolbarFlyout(BookmarkButton) || CurrentPageBookmark() is not { } page) return;
        var previous = bookmarks.FirstOrDefault(item => item.Address == page.Address);
        var entry = previous ?? page;
        var content = new StackPanel();
        content.Children.Add(FlyoutText(previous is null ? "Save bookmark" : "Edit bookmark", heading: true));
        content.Children.Add(FlyoutText("Name"));
        var name = new TextBox { Text = entry.Title, MaxLength = 180, Style = (Style)FindResource("FlyoutInput") }; // UI preview: rounded field
        System.Windows.Automation.AutomationProperties.SetName(name, "Bookmark name");
        content.Children.Add(name);
        var label = FlyoutText("Folder — leave empty for the bar"); label.Margin = new Thickness(0, 10, 0, 4);
        content.Children.Add(label);
        var folder = new ComboBox { IsEditable = true, Text = entry.Folder ?? string.Empty,
            ItemsSource = GetBookmarkFolders(), MinHeight = 30, MaxDropDownHeight = 200,
            Style = (Style)FindResource("FlyoutFolderCombo") };
        System.Windows.Automation.AutomationProperties.SetName(folder, "Bookmark folder");
        content.Children.Add(folder);
        var error = FlyoutText(string.Empty); error.Margin = new Thickness(0, 8, 0, 0);
        content.Children.Add(error);
        var popup = CreateShellFlyout(BookmarkButton, content, 310);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        var save = FlyoutButton("Save", () =>
        {
            var title = name.Text.Trim(); var folderName = folder.Text.Trim();
            if (title.Length == 0 || folderName.Length > 80) { error.Text = "Enter a name and a folder of up to 80 characters."; return; }
            var updated = new BookmarkEntry(title, entry.Address, folderName.Length == 0 ? null : folderName);
            if (!SaveBookmark(previous, updated)) { error.Text = "Could not save this bookmark. Try again."; return; }
            CloseAllPopups(); UpdateBookmarkIndicator(); BookmarkButton.Focus();
        });
        // UI preview: white Save on the right, quieter Remove / Cancel.
        save.Style = (Style)FindResource("FlyoutPrimaryButton"); save.Width = double.NaN; save.MinWidth = 90; save.IsDefault = true;
        actions.HorizontalAlignment = HorizontalAlignment.Right;
        if (previous is not null) actions.Children.Add(FlyoutButton("Remove", () =>
        {
            if (!DeleteBookmark(previous)) { error.Text = "Could not remove this bookmark. Try again."; return; }
            CloseAllPopups(); UpdateBookmarkIndicator(); BookmarkButton.Focus();
        }));
        var cancel = FlyoutButton("Cancel", CloseAllPopups); cancel.Width = double.NaN; cancel.Margin = new Thickness(0, 0, 8, 0);
        actions.Children.Add(cancel);
        save.Margin = new Thickness(0); actions.Children.Add(save);
        content.Children.Add(actions);
        // Ctrl+D from a web page: the page holds Win32 focus, and the window would hand focus straight back to it.
        // Move focus to the star first (as a click on it does), then into the name box, so typing goes to the box.
        FocusShellElement(BookmarkButton);
        activeToolbarPopup = popup; activeFlyoutAnchor = BookmarkButton;
        popup.IsOpen = true; toolbarFlyoutOpen = popup.IsOpen;
        name.Focus(); System.Windows.Input.Keyboard.Focus(name); name.SelectAll();
    }
}
