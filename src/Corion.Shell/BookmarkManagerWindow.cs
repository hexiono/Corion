using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace Corion.Shell;

internal sealed class BookmarkManagerWindow : NativeBookmarkWindow
{
    private readonly MainWindow shell;
    private readonly ListBox folders;
    private readonly ListBox entries;
    private readonly TextBlock empty;
    private readonly Button edit, remove, renameFolder, removeFolder, openAll;
    private bool refreshing;
    private string? selectedFolder;
    private Point dragStart;
    private BookmarkEntry? dragCandidate;
    private const string DragFormat = "Corion.Bookmark";
    private sealed record FolderChoice(string? Name) { public override string ToString() => Name ?? "All bookmarks"; }

    internal BookmarkManagerWindow(MainWindow shell, string? folder) : base(shell, "Favourites and folders")
    {
        this.shell = shell;
        selectedFolder = folder;
        Width = 720; Height = 470; MinWidth = 580; MinHeight = 350;
        var layout = new Grid { Margin = new Thickness(16) };
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.Children.Add(Label("Save a page with the star. Edit bookmarks to choose a folder.", secondary: true));
        var lists = new Grid { Margin = new Thickness(0, 8, 0, 12) };
        lists.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(165) });
        lists.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        folders = ThemedList("Bookmark folders");
        folders.Margin = new Thickness(0, 0, 10, 0);
        folders.SelectionChanged += (_, _) =>
        {
            if (refreshing) return;
            selectedFolder = (folders.SelectedItem as FolderChoice)?.Name;
            RefreshEntries();
        };
        // Drop a bookmark on a folder to move it there; "All bookmarks" takes it
        // out of its folder (QA COR-022).
        folders.AllowDrop = true;
        folders.DragOver += (_, e) => { e.Effects = e.Data.GetDataPresent(DragFormat) && FolderAt(e) is not null ? DragDropEffects.Move : DragDropEffects.None; e.Handled = true; };
        folders.Drop += (_, e) =>
        {
            if (e.Data.GetData(DragFormat) is BookmarkEntry bookmark && FolderAt(e) is { } target) shell.MoveBookmarkToFolder(bookmark, target.Name);
            e.Handled = true;
        };
        lists.Children.Add(folders);
        var entrySurface = new Grid();
        entries = ThemedList("Saved bookmarks");
        entries.SelectionChanged += (_, _) => UpdateActions();
        entries.MouseDoubleClick += (_, _) => { if (SelectedBookmark is { } bookmark) shell.NavigateToBookmark(bookmark); };
        // Drag a bookmark up or down to reorder it.
        entries.AllowDrop = true;
        entries.PreviewMouseLeftButtonDown += (_, e) => { dragStart = e.GetPosition(entries); dragCandidate = (ItemAt(e.OriginalSource) as ListBoxItem)?.Tag as BookmarkEntry; };
        entries.PreviewMouseMove += (_, e) =>
        {
            if (e.LeftButton != MouseButtonState.Pressed || dragCandidate is not { } dragged) return;
            var delta = e.GetPosition(entries) - dragStart;
            if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            dragCandidate = null;
            DragDrop.DoDragDrop(entries, new DataObject(DragFormat, dragged), DragDropEffects.Move);
        };
        entries.DragOver += (_, e) => { e.Effects = e.Data.GetDataPresent(DragFormat) ? DragDropEffects.Move : DragDropEffects.None; e.Handled = true; };
        entries.Drop += (_, e) =>
        {
            if (e.Data.GetData(DragFormat) is not BookmarkEntry dragged) return;
            e.Handled = true;
            if (ItemAt(e.OriginalSource) is ListBoxItem { Tag: BookmarkEntry target } item && target != dragged)
                shell.ReorderBookmark(dragged, target, after: e.GetPosition(item).Y > item.ActualHeight / 2);
        };
        entrySurface.Children.Add(entries);
        empty = Label("No bookmarks in this folder yet.", secondary: true);
        empty.Margin = new Thickness(18);
        empty.IsHitTestVisible = false;
        empty.VerticalAlignment = VerticalAlignment.Center;
        entrySurface.Children.Add(empty);
        Grid.SetColumn(entrySurface, 1); lists.Children.Add(entrySurface);
        Grid.SetRow(lists, 1); layout.Children.Add(lists);

        var actions = new WrapPanel();
        var addPage = ActionButton("Add page", (_, _) =>
        {
            if (shell.CurrentPageBookmark() is not { } page) return;
            // A page that is already saved opens its bookmark for editing, so changes are not lost on Save.
            if (shell.SavedBookmarks.FirstOrDefault(item => item.Address == page.Address) is { } saved) { shell.EditBookmark(saved); return; }
            var editor = new BookmarkEditorWindow(this, page with { Folder = selectedFolder }, shell.GetBookmarkFolders(), "Add bookmark");
            if (editor.ShowDialog() == true && editor.Result is { } added) shell.SaveBookmark(null, added);
        });
        addPage.IsEnabled = shell.CurrentPageBookmark() is not null;
        if (!addPage.IsEnabled)
        {
            // The hint is only for the disabled button; WPF hides tooltips on disabled buttons unless asked.
            addPage.ToolTip = "Open a website before adding the current page";
            ToolTipService.SetShowOnDisabled(addPage, true);
        }
        actions.Children.Add(addPage);
        edit = ActionButton("Edit", (_, _) => { if (SelectedBookmark is { } bookmark) shell.EditBookmark(bookmark); });
        actions.Children.Add(edit);
        remove = ActionButton("Remove", (_, _) => { if (SelectedBookmark is { } bookmark) shell.DeleteBookmark(bookmark); });
        actions.Children.Add(remove);
        actions.Children.Add(ActionButton("New folder", (_, _) => shell.EditBookmarkFolder(null)));
        // Keep the renamed folder selected instead of falling back to All bookmarks.
        renameFolder = ActionButton("Rename folder", (_, _) =>
        {
            if (selectedFolder is { } name && shell.EditBookmarkFolder(name) is { } renamed) { selectedFolder = renamed; Refresh(); }
        });
        actions.Children.Add(renameFolder);
        removeFolder = ActionButton("Remove folder", (_, _) => { if (selectedFolder is { } name) shell.DeleteBookmarkFolder(name); });
        actions.Children.Add(removeFolder);
        openAll = ActionButton("Open all in tabs", (_, _) => { if (selectedFolder is { } name) shell.OpenBookmarkFolderInTabs(name, this); });
        actions.Children.Add(openAll);
        actions.Children.Add(ActionButton("Import HTML…", (_, _) => shell.ImportBookmarks()));
        actions.Children.Add(ActionButton("Export HTML…", (_, _) => shell.ExportBookmarks()));
        // Wrapped rows keep an 8 px gap; Done stands alone on the right as the window's main button.
        foreach (Button button in actions.Children) button.Margin = new Thickness(0, 0, 8, 8);
        actions.Margin = new Thickness(0, 0, 0, -8);
        var done = ActionButton("Done", (_, _) => Close());
        done.Style = (Style)FindResource("FlyoutPrimaryButton");
        done.Margin = new Thickness(8, 0, 0, 0);
        done.VerticalAlignment = VerticalAlignment.Bottom;
        var footer = new DockPanel();
        DockPanel.SetDock(done, Dock.Right); footer.Children.Add(done);
        footer.Children.Add(actions);
        Grid.SetRow(footer, 2); layout.Children.Add(footer);
        Content = layout;
        shell.BookmarkUiChanged += Refresh;
        Closed += (_, _) => shell.BookmarkUiChanged -= Refresh;
        Refresh();
    }

    private static DependencyObject? ItemAt(object? source)
    {
        for (var node = source as DependencyObject; node is not null; node = System.Windows.Media.VisualTreeHelper.GetParent(node))
            if (node is ListBoxItem) return node;
        return null;
    }

    private static FolderChoice? FolderAt(DragEventArgs e) => (ItemAt(e.OriginalSource) as ListBoxItem)?.DataContext as FolderChoice;

    private BookmarkEntry? SelectedBookmark => (entries.SelectedItem as ListBoxItem)?.Tag as BookmarkEntry;

    private void Refresh()
    {
        refreshing = true;
        try
        {
            var names = shell.GetBookmarkFolders();
            if (selectedFolder is not null)
                selectedFolder = names.FirstOrDefault(name => string.Equals(name, selectedFolder, StringComparison.OrdinalIgnoreCase));
            folders.Items.Clear();
            folders.Items.Add(new FolderChoice(null));
            foreach (var name in names) folders.Items.Add(new FolderChoice(name));
            folders.SelectedItem = folders.Items.Cast<FolderChoice>().First(item => item.Name == selectedFolder);
        }
        finally { refreshing = false; }
        RefreshEntries();
    }

    private void RefreshEntries()
    {
        var previous = SelectedBookmark?.Address;
        entries.Items.Clear();
        foreach (var bookmark in shell.SavedBookmarks.Where(item => selectedFolder is null ||
            string.Equals(item.Folder, selectedFolder, StringComparison.OrdinalIgnoreCase)))
        {
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.Children.Add(new Image { Source = shell.GetBookmarkIcon(bookmark.Address), Width = 16, Height = 16,
                Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center });
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = bookmark.Title, TextTrimming = TextTrimming.CharacterEllipsis });
            var url = new TextBlock { Text = bookmark.Address, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis };
            url.SetResourceReference(TextBlock.ForegroundProperty, "ChromeSecondaryText");
            text.Children.Add(url); Grid.SetColumn(text, 1); row.Children.Add(text);
            var entry = new ListBoxItem { Content = row, Tag = bookmark, ToolTip = bookmark.Address };
            AutomationProperties.SetName(entry, bookmark.Title); // screen readers read the bookmark, not the control type
            entries.Items.Add(entry);
            if (bookmark.Address == previous) entries.SelectedItem = entry;
        }
        empty.Visibility = entries.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateActions();
    }

    private void UpdateActions()
    {
        // SelectionChanged may fire while the constructor is assigning actions.
        if (edit is null) return;
        edit.IsEnabled = remove.IsEnabled = SelectedBookmark is not null;
        renameFolder.IsEnabled = removeFolder.IsEnabled = openAll.IsEnabled = selectedFolder is not null;
    }
}
