using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace Corion.Shell;

internal abstract class NativeBookmarkWindow : Window
{
    protected NativeBookmarkWindow(Window owner, string title)
    {
        Owner = owner;
        Title = title;
        Icon = owner.Icon;
        FontFamily = owner.FontFamily;
        FontSize = 13;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Resources.MergedDictionaries.Add(owner.Resources);
        SetResourceReference(BackgroundProperty, "ChromePanel");
        SetResourceReference(ForegroundProperty, "ChromeText");
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { Close(); e.Handled = true; } };
        if (UsesInstallerFrame) InstallerToolChrome.Adopt(this); // UI preview: installer style (bookmarks, performance, media library, profile windows)
    }

    /// <summary>Windows that draw their own full-bleed chrome (the floating video) opt out of the installer frame.</summary>
    protected virtual bool UsesInstallerFrame => true;

    protected TextBlock Label(string text, bool secondary = false)
    {
        var label = new TextBlock { Text = text, Margin = new Thickness(0, 0, 0, 6), TextWrapping = TextWrapping.Wrap };
        label.SetResourceReference(TextBlock.ForegroundProperty, secondary ? "ChromeSecondaryText" : "ChromeText");
        return label;
    }

    protected TextBox Input(string text, string name, int maxLength)
    {
        var input = new TextBox { Text = text, MaxLength = maxLength, Style = (Style)FindResource("BookmarkDialogInput"),
            Margin = new Thickness(0, 0, 0, 14) };
        AutomationProperties.SetName(input, name);
        return input;
    }

    protected Button ActionButton(string text, RoutedEventHandler action)
    {
        var button = new Button { Content = text, Style = (Style)FindResource("BookmarkDialogButton"), Margin = new Thickness(0, 0, 6, 0) };
        button.Click += action;
        return button;
    }

    protected ListBox ThemedList(string name)
    {
        var list = new ListBox { BorderThickness = new Thickness(1),
            ItemContainerStyle = (Style)FindResource("BookmarkListItem"),
            HorizontalContentAlignment = HorizontalAlignment.Stretch };
        list.SetResourceReference(Control.BackgroundProperty, "ChromeInput");
        list.SetResourceReference(Control.ForegroundProperty, "ChromeText");
        list.SetResourceReference(Control.BorderBrushProperty, "ChromeDivider");
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        AutomationProperties.SetName(list, name);
        return list;
    }
}

internal sealed class BookmarkEditorWindow : NativeBookmarkWindow
{
    private readonly TextBox titleInput;
    private readonly TextBox addressInput;
    private readonly ListBox folderList;
    private readonly IReadOnlyList<string> folderNames;
    private readonly TextBlock validation;
    internal BookmarkEntry? Result { get; private set; }

    internal BookmarkEditorWindow(Window owner, BookmarkEntry bookmark, IReadOnlyList<string> folders, string title = "Edit bookmark")
        : base(owner, title)
    {
        Width = 480;
        MinWidth = 400;
        Height = 480;
        MinHeight = 440;
        folderNames = folders;
        var layout = new Grid { Margin = new Thickness(20) };
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var fields = new StackPanel();
        fields.Children.Add(Label("Name"));
        titleInput = Input(bookmark.Title, "Bookmark name", 240);
        fields.Children.Add(titleInput);
        fields.Children.Add(Label("Address"));
        addressInput = Input(bookmark.Address, "Bookmark website address", 2048);
        fields.Children.Add(addressInput);
        fields.Children.Add(Label("Folder"));
        layout.Children.Add(fields);

        folderList = ThemedList("Bookmark folder");
        folderList.Margin = new Thickness(0, 0, 0, 12);
        folderList.Items.Add("Favourites bar");
        foreach (var folder in folders) folderList.Items.Add(folder);
        folderList.SelectedIndex = 0;
        for (var index = 0; index < folders.Count; index++)
            if (string.Equals(folders[index], bookmark.Folder, StringComparison.OrdinalIgnoreCase)) folderList.SelectedIndex = index + 1;
        Grid.SetRow(folderList, 1);
        layout.Children.Add(folderList);

        var footer = new StackPanel();
        validation = Label(string.Empty, secondary: true);
        validation.Visibility = Visibility.Collapsed;
        AutomationProperties.SetName(validation, "Bookmark validation message");
        footer.Children.Add(validation);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var save = ActionButton("Save", SaveBookmark);
        save.IsDefault = true;
        actions.Children.Add(save);
        var cancel = ActionButton("Cancel", (_, _) => { DialogResult = false; });
        cancel.IsCancel = true;
        actions.Children.Add(cancel);
        footer.Children.Add(actions);
        Grid.SetRow(footer, 2);
        layout.Children.Add(footer);
        Content = layout;
        Loaded += (_, _) => { titleInput.Focus(); titleInput.SelectAll(); };
    }

    private void SaveBookmark(object sender, RoutedEventArgs e)
    {
        var address = addressInput.Text.Trim();
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            validation.Text = "Enter a complete HTTP or HTTPS website address.";
            validation.Visibility = Visibility.Visible;
            addressInput.Focus();
            return;
        }
        var name = titleInput.Text.Trim();
        var folder = folderList.SelectedIndex > 0 ? folderNames[folderList.SelectedIndex - 1] : null;
        Result = new BookmarkEntry(string.IsNullOrWhiteSpace(name) ? address : name, address, folder);
        DialogResult = true;
    }
}

internal sealed class BookmarkFolderEditorWindow : NativeBookmarkWindow
{
    private readonly TextBox nameInput;
    private readonly TextBlock validation;
    private readonly string? previous;
    private readonly IReadOnlyList<string> folders;
    internal string? FolderName { get; private set; }

    internal BookmarkFolderEditorWindow(Window owner, string? previous, IReadOnlyList<string> folders)
        : base(owner, previous is null ? "New bookmark folder" : "Rename bookmark folder")
    {
        this.previous = previous;
        this.folders = folders;
        Width = 400;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        var layout = new StackPanel { Margin = new Thickness(20) };
        layout.Children.Add(Label("Folder name"));
        nameInput = Input(previous ?? string.Empty, "Bookmark folder name", 80);
        layout.Children.Add(nameInput);
        validation = Label(string.Empty, secondary: true);
        validation.Visibility = Visibility.Collapsed;
        layout.Children.Add(validation);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var save = ActionButton(previous is null ? "Create" : "Rename", SaveFolder);
        save.IsDefault = true;
        actions.Children.Add(save);
        var cancel = ActionButton("Cancel", (_, _) => { DialogResult = false; });
        cancel.IsCancel = true;
        actions.Children.Add(cancel);
        layout.Children.Add(actions);
        Content = layout;
        Loaded += (_, _) => { nameInput.Focus(); nameInput.SelectAll(); };
    }

    private void SaveFolder(object sender, RoutedEventArgs e)
    {
        var name = nameInput.Text.Trim();
        if (name.Length == 0 || folders.Any(folder => !string.Equals(folder, previous, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(folder, name, StringComparison.OrdinalIgnoreCase)))
        {
            validation.Text = name.Length == 0 ? "Enter a folder name." : "A folder with this name already exists.";
            validation.Visibility = Visibility.Visible;
            nameInput.Focus();
            return;
        }
        FolderName = name;
        DialogResult = true;
    }
}
