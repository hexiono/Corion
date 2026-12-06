using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace Corion.Shell;

/// <summary>Explicit captures of browsing arrangements; Study sessions remains the research collection editor.</summary>
internal sealed class WorkspacesWindow : EverydayToolWindow
{
    private readonly MainWindow browserOwner;
    private readonly WorkspaceStore store;
    private readonly ListBox library = new() { DisplayMemberPath = nameof(SavedWorkspace.Name), MinHeight = 150, MaxHeight = 260 };
    private readonly TextBox name = new() { MaxLength = 80, MinHeight = 34, Padding = new Thickness(8) };
    private readonly TextBlock status;
    private readonly TextBlock details;
    private readonly List<Button> actions = [];
    private readonly CancellationTokenSource lifetime = new();
    private bool busy;
    private bool isClosed;

    internal WorkspacesWindow(MainWindow owner, WorkspaceStore store)
        : base(owner, "Workspaces", 740, 740)
    {
        browserOwner = owner; this.store = store;
        Owner = owner; Icon = owner.Icon; FontFamily = owner.FontFamily; FontSize = 13;
        Title = "Workspaces — " + ProfilePaths.CurrentDisplayName;
        Width = 740; Height = 740; MinWidth = 610; MinHeight = 540;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; ShowInTaskbar = false;
        SetResourceReference(BackgroundProperty, "ChromePanel"); SetResourceReference(ForegroundProperty, "ChromeText");
        var body = new DockPanel();
        var header = new StackPanel();
        var title = Text("Workspaces"); title.FontSize = 26; title.FontWeight = FontWeights.SemiBold; header.Children.Add(title);
        header.Children.Add(Text("Save a named window arrangement and return to it later. Profile: " + ProfilePaths.CurrentDisplayName + "."));
        header.Children.Add(Text("Website links, pinned tabs, vertical tabs, groups and split view. Private, local and authentication pages are excluded. No cookies or credentials are copied."));
        header.Children.Add(Text("Study sessions organize research collections. Workspaces capture a window layout. Page notes stay in this profile and are referenced when their original page is opened."));
        DockPanel.SetDock(header, Dock.Top); body.Children.Add(header);

        var footer = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
        footer.Children.Add(Text("Workspace name"));
        name.SetResourceReference(Control.BackgroundProperty, "ChromeInput"); name.SetResourceReference(Control.ForegroundProperty, "ChromeText");
        AutomationProperties.SetName(name, "Workspace name"); footer.Children.Add(name);
        var edit = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        edit.Children.Add(Action("Save current window", SaveAsync)); edit.Children.Add(Action("Rename selected", RenameAsync));
        edit.Children.Add(Action("Delete selected…", DeleteAsync)); footer.Children.Add(edit);
        var open = new WrapPanel();
        open.Children.Add(Action("Add tabs to this window", () => RestoreAsync(false)));
        open.Children.Add(Action("Open in new window", () => RestoreAsync(true)));
        open.Children.Add(Action("Refresh", ReloadAsync)); footer.Children.Add(open);
        status = Text(""); status.MinHeight = 44; AutomationProperties.SetName(status, "Workspace operation status");
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite); footer.Children.Add(status);
        var bottom = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        // Shown only while a workspace is opening, like Study sessions; idle it did nothing and sat beside Close.
        cancelOpening = new Button { Content = "Cancel opening", Padding = new Thickness(12, 7, 12, 7), Margin = new Thickness(0, 0, 8, 0), Visibility = Visibility.Collapsed };
        cancelOpening.Click += (_, _) => currentRestore?.Cancel(); bottom.Children.Add(cancelOpening);
        var close = new Button { Content = "Close", Padding = new Thickness(12, 7, 12, 7), IsCancel = true };
        close.Click += (_, _) => Close(); bottom.Children.Add(close); footer.Children.Add(bottom);
        DockPanel.SetDock(footer, Dock.Bottom); body.Children.Add(footer);

        var center = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        details = Text("Select a saved workspace. Opening adds tabs; your existing tabs are kept.");
        DockPanel.SetDock(details, Dock.Bottom); center.Children.Add(details);
        library.SetResourceReference(Control.BackgroundProperty, "ChromeInput"); library.SetResourceReference(Control.ForegroundProperty, "ChromeText");
        AutomationProperties.SetName(library, "Saved workspaces");
        library.SelectionChanged += (_, _) =>
        {
            if (library.SelectedItem is not SavedWorkspace selected) return;
            name.Text = selected.Name;
            details.Text = $"{selected.Tabs.Count} tabs · saved {selected.ModifiedAt.LocalDateTime:g}" +
                (selected.SplitLeft is not null ? " · split view" : "") +
                $"\n{selected.Tabs.Count(tab => tab.IsPinned)} pinned · {selected.Tabs.Count(tab => tab.IsVertical)} vertical · " +
                $"{selected.Tabs.Where(tab => tab.GroupKey is not null).Select(tab => tab.GroupKey).Distinct().Count()} groups";
        };
        center.Children.Add(library); body.Children.Add(center);
        Body.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { Close(); e.Handled = true; } };
        Closed += (_, _) => { isClosed = true; currentRestore?.Cancel(); lifetime.Cancel(); library.ItemsSource = null; name.Clear(); details.Text = ""; lifetime.Dispose(); };
        Loaded += async (_, _) => await ExecuteAsync(ReloadAsync);
    }

    private CancellationTokenSource? currentRestore;
    private readonly Button cancelOpening;

    private TextBlock Text(string value)
    {
        var text = new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
        text.SetResourceReference(TextBlock.ForegroundProperty, "ChromeText"); return text;
    }

    private Button Action(string label, Func<Task> operation)
    {
        var button = new Button { Content = label, Padding = new Thickness(11, 8, 11, 8), Margin = new Thickness(0, 0, 7, 7), MinHeight = 34 };
        button.SetResourceReference(Control.BackgroundProperty, "ChromeBackground"); button.SetResourceReference(Control.ForegroundProperty, "ChromeText");
        AutomationProperties.SetName(button, label); button.Click += async (_, _) => await ExecuteAsync(operation); actions.Add(button); return button;
    }

    private void RequireNormal()
    {
        if (isClosed || !browserOwner.CanAccessSavedWorkspaces) throw new InvalidOperationException("Workspaces are available from normal browsing only.");
    }

    private async Task ExecuteAsync(Func<Task> operation)
    {
        if (busy || isClosed) return;
        busy = true; foreach (var button in actions) button.IsEnabled = false;
        try { RequireNormal(); status.Text = "Working…"; await operation(); }
        catch (OperationCanceledException) { if (!isClosed) status.Text = "Opening cancelled. Tabs already added were kept."; }
        catch (Exception error) { if (!isClosed) status.Text = error.Message; CrashLog.Write("Workspace operation failed", error); }
        finally { busy = false; if (!isClosed) foreach (var button in actions) button.IsEnabled = true; }
    }

    private async Task ReloadAsync()
    {
        RequireNormal();
        var selected = (library.SelectedItem as SavedWorkspace)?.Id;
        library.ItemsSource = null;
        var entries = await Task.Run(store.List, lifetime.Token);
        if (isClosed || !browserOwner.CanAccessSavedWorkspaces) return;
        library.ItemsSource = entries.OrderByDescending(item => item.ModifiedAt).ToArray();
        library.SelectedItem = entries.FirstOrDefault(item => item.Id == selected);
        status.Text = entries.Count == 0 ? "No workspaces yet. Enter a name and choose Save current window." : $"{entries.Count} saved workspaces.";
    }

    private async Task SaveAsync()
    {
        RequireNormal();
        var capture = browserOwner.CaptureNamedWorkspace(name.Text);
        await Task.Run(() => store.Save(capture.Workspace), lifetime.Token);
        if (isClosed) return;
        await ReloadAsync(); status.Text = "Saved “" + capture.Workspace.Name + "”. " + capture.Exclusions;
        library.SelectedItem = (library.ItemsSource as IEnumerable<SavedWorkspace>)?.FirstOrDefault(item => item.Id == capture.Workspace.Id);
    }

    private SavedWorkspace Selection() => library.SelectedItem as SavedWorkspace ?? throw new InvalidOperationException("Select a saved workspace first.");

    private async Task RenameAsync()
    {
        RequireNormal(); var selected = Selection(); var nextName = WorkspaceStore.ValidateName(name.Text);
        await Task.Run(() => store.Rename(selected.Id, nextName), lifetime.Token);
        if (!isClosed) { await ReloadAsync(); status.Text = "Workspace renamed."; }
    }

    private async Task DeleteAsync()
    {
        RequireNormal(); var selected = Selection();
        if (CorionMessageBox.Show(this, "Delete “" + selected.Name + "”? Your open tabs will stay in place.", "Delete workspace", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        RequireNormal(); await Task.Run(() => store.Delete(selected.Id), lifetime.Token);
        if (!isClosed) { name.Clear(); details.Text = "Workspace deleted. Open tabs were kept."; await ReloadAsync(); status.Text = "Workspace deleted."; }
    }

    private async Task RestoreAsync(bool newWindow)
    {
        RequireNormal(); var selected = Selection();
        // Resolve from disk again so external edits/deletions and validation are respected.
        var current = (await Task.Run(store.List, lifetime.Token)).FirstOrDefault(item => item.Id == selected.Id)
            ?? throw new InvalidOperationException("This workspace is no longer available. Refresh the list.");
        RequireNormal();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        currentRestore = cancellation; cancelOpening.Visibility = Visibility.Visible;
        try { var result = await browserOwner.RestoreNamedWorkspaceAsync(current, newWindow, cancellation.Token); if (!isClosed) status.Text = result; }
        finally { currentRestore = null; if (!isClosed) cancelOpening.Visibility = Visibility.Collapsed; }
    }
}
