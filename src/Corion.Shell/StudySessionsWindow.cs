using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;

namespace Corion.Shell;

/// <summary>A bounded native library. Editors remain local until durable storage succeeds.</summary>
internal sealed class StudySessionsWindow : Window
{
    private readonly MainWindow browserOwner;
    private readonly StudySessionStore store;
    private readonly ObservableCollection<StudyCollection> visibleCollections = [];
    private readonly ObservableCollection<CapturedStudyTab> previewTabs = [];
    private readonly ListBox library;
    private readonly ListBox preview;
    private readonly TextBox filter;
    private readonly TextBox name;
    private readonly TextBlock previewHeading;
    private readonly TextBlock excluded;
    private readonly TextBlock status;
    private readonly ProgressBar progress;
    private readonly Button cancel;
    private readonly Button retry;
    private readonly Button viewResults;
    private readonly Button recoverPrevious;
    private readonly Button undo;
    private readonly Button save;
    private readonly List<Button> mutatingButtons = [];
    private readonly DispatcherTimer filterTimer = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private readonly DispatcherTimer undoTimer = new() { Interval = TimeSpan.FromSeconds(10) };
    private IReadOnlyList<StudyCollection> allCollections = [];
    private string? editingId;
    private bool capturePreview;
    private bool refreshing;
    private bool opening;
    private bool isClosed;
    private bool updatingEditor;
    private StudyCollection? deletedCollection;
    private int deletedPosition;
    private int deletionGeneration;
    private CancellationTokenSource? openCancellation;
    private StudyCollectionOpenOperation? lastOpen;

    internal StudySessionsWindow(MainWindow owner, StudySessionStore store)
    {
        browserOwner = owner;
        this.store = store;
        Owner = owner;
        Resources.MergedDictionaries.Add(owner.Resources); // before the glass, so a light theme can't override it
        InstallerToolChrome.Adopt(this, minimize: true); // UI preview: installer style
        Title = "Study sessions — " + ProfilePaths.CurrentDisplayName;
        Icon = owner.Icon;
        FontFamily = owner.FontFamily;
        FontSize = 13;
        Width = 900; MinWidth = 700;
        Height = Math.Min(780, SystemParameters.WorkArea.Height); MinHeight = 510;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(BackgroundProperty, "ChromePanel");
        SetResourceReference(ForegroundProperty, "ChromeText");
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            if (opening) openCancellation?.Cancel(); else Close();
            e.Handled = true;
        };

        var layout = new DockPanel { Margin = new Thickness(20) };
        var header = new StackPanel();
        header.Children.Add(Label("Study sessions", heading: true));
        header.Children.Add(Label("Profile: " + ProfilePaths.CurrentDisplayName +
            ". Saved collections contain links and tab layout. Reopened pages use this profile’s normal browsing context.", secondary: true));
        var captureActions = new WrapPanel { Margin = new Thickness(0, 2, 0, 12) };
        captureActions.Children.Add(ActionButton("Save selected tabs…", () => BeginCapture(true)));
        captureActions.Children.Add(ActionButton("Save current window…", () => BeginCapture(false)));
        recoverPrevious = ActionButton("Recover previous session…", owner.OpenRecoveryWindow);
        captureActions.Children.Add(recoverPrevious);
        captureActions.Children.Add(ActionButton("Export selected collection…", ExportSelected));
        header.Children.Add(captureActions);
        DockPanel.SetDock(header, Dock.Top);
        layout.Children.Add(header);

        var footer = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        progress = new ProgressBar { Height = 4, Minimum = 0, Maximum = 100, Visibility = Visibility.Collapsed };
        footer.Children.Add(progress);
        status = Label(string.Empty, secondary: true);
        status.MinHeight = 38;
        AutomationProperties.SetName(status, "Study session status");
        footer.Children.Add(status);
        var footerActions = new DockPanel();
        var close = Button("Close", () => Close());
        close.HorizontalAlignment = HorizontalAlignment.Right;
        DockPanel.SetDock(close, Dock.Right);
        footerActions.Children.Add(close);
        var extraActions = new WrapPanel();
        cancel = Button("Cancel opening", () => openCancellation?.Cancel());
        cancel.Visibility = Visibility.Collapsed;
        retry = Button("Retry failed entries", async () => await OpenAsync(false, retryFailed: true));
        retry.Visibility = Visibility.Collapsed;
        viewResults = Button("View open results", ShowDetailedResults);
        viewResults.Visibility = Visibility.Collapsed;
        undo = Button("Undo deletion", UndoDelete);
        undo.Visibility = Visibility.Collapsed;
        extraActions.Children.Add(cancel); extraActions.Children.Add(retry); extraActions.Children.Add(viewResults); extraActions.Children.Add(undo);
        extraActions.Children.Add(Button("Retry library read", () => Execute(() => { store.Reload(); RefreshLibrary(); })));
        footerActions.Children.Add(extraActions);
        footer.Children.Add(footerActions);
        DockPanel.SetDock(footer, Dock.Bottom);
        layout.Children.Add(footer);

        var columns = new Grid();
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.42, GridUnitType.Star) });
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.58, GridUnitType.Star) });
        var libraryPanel = new DockPanel();
        filter = Input("Filter study collections", 80);
        filter.ToolTip = "Filter by collection name, page title or destination";
        // The box had only a tooltip; show what it filters until something is typed.
        var filterBox = WithHint(filter, "Filter by name, page title or address"); filterBox.Margin = new Thickness(0, 0, 0, 8);
        DockPanel.SetDock(filterBox, Dock.Top);
        libraryPanel.Children.Add(filterBox);
        library = List(visibleCollections, CollectionTemplate());
        AutomationProperties.SetName(library, "Saved study collections");
        library.SelectionChanged += (_, _) => { if (!refreshing) ShowSelected(); };
        libraryPanel.Children.Add(library);
        columns.Children.Add(libraryPanel);

        var editor = new DockPanel();
        Grid.SetColumn(editor, 2);
        var editHeader = new StackPanel();
        editHeader.Children.Add(Label("Collection name"));
        name = Input("Collection name", 80);
        name.TextChanged += (_, _) => { if (!updatingEditor && !refreshing) capturePreview = true; };
        editHeader.Children.Add(name);
        var editActions = new WrapPanel { Margin = new Thickness(0, 8, 0, 8) };
        save = ActionButton("Save preview", SavePreview);
        editActions.Children.Add(save);
        editActions.Children.Add(ActionButton("Rename", RenameSelected));
        editActions.Children.Add(ActionButton("Update from selected tabs…", () => UpdateCapture(true)));
        editActions.Children.Add(ActionButton("Update from current window…", () => UpdateCapture(false)));
        editHeader.Children.Add(editActions);
        previewHeading = Label("Select a collection or capture tabs.");
        excluded = Label(string.Empty, secondary: true);
        editHeader.Children.Add(previewHeading);
        editHeader.Children.Add(excluded);
        DockPanel.SetDock(editHeader, Dock.Top);
        editor.Children.Add(editHeader);
        var bottomActions = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        var previewActions = new WrapPanel();
        previewActions.Children.Add(ActionButton("Remove selected from preview", RemovePreviewTabs));
        previewActions.Children.Add(ActionButton("Delete collection", DeleteSelected));
        bottomActions.Children.Add(previewActions);
        var openActions = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        openActions.Children.Add(ActionButton(owner.IsPrivateWindow ? "Open in normal window" : "Open here", async () => await OpenAsync(false)));
        openActions.Children.Add(ActionButton("Open in new normal window", async () => await OpenAsync(true)));
        bottomActions.Children.Add(openActions);
        bottomActions.Children.Add(Label("Opening adds saved tabs. Background tabs stay asleep until selected. Ctrl/Shift selects several preview rows.", secondary: true));
        DockPanel.SetDock(bottomActions, Dock.Bottom);
        editor.Children.Add(bottomActions);
        preview = List(previewTabs, TabTemplate());
        preview.SelectionMode = SelectionMode.Extended;
        preview.MinHeight = 96; // at least two rows, never a sliver
        AutomationProperties.SetName(preview, "Included tabs in source order");
        editor.Children.Add(preview);
        columns.Children.Add(editor);
        layout.Children.Add(columns);
        Content = layout;
        NativeToolAccessibility.Attach(this, layout);

        filterTimer.Tick += (_, _) => { filterTimer.Stop(); ApplyFilter(); };
        filter.TextChanged += (_, _) =>
        {
            filterTimer.Stop();
            if (filter.Text.Length == 0) ApplyFilter(); else filterTimer.Start();
        };
        undoTimer.Tick += (_, _) => ForgetUndo();
        store.Changed += StoreChanged;
        Activated += (_, _) => RefreshRecoveryAvailability();
        Closed += (_, _) =>
        {
            isClosed = true;
            openCancellation?.Cancel();
            filterTimer.Stop(); ForgetUndo();
            store.Changed -= StoreChanged;
        };
        RefreshLibrary();
        RefreshRecoveryAvailability();
    }

    private void ExportSelected()
    {
        if (library.SelectedItem is StudyCollection collection) browserOwner.OpenResearchExport(collection.Tabs);
        else status.Text = "Select a saved collection first.";
    }
    internal void BeginCapture(bool selectedOnly)
    {
        if (opening) return;
        var capture = browserOwner.CaptureStudyTabsPreview(selectedOnly);
        editingId = null;
        SetName("Study collection");
        SetPreview(capture.Tabs, capture.Exclusions, true);
        status.Text = previewTabs.Count == 0 ? "No eligible normal tabs to save. Choose normal web pages or New tab." :
            "Review the included tabs, remove any rows you do not want, and enter a name before saving.";
        name.Focus(); name.SelectAll();
    }

    internal void BeginBranch(IReadOnlyList<CapturedStudyTab> branch, string? suggestedName)
    {
        if (opening) return;
        editingId = null;
        SetName(string.IsNullOrWhiteSpace(suggestedName) ? "Research branch" : suggestedName[..Math.Min(suggestedName.Length, 80)]);
        var eligible = branch.Where(tab => tab is not null && StudySessionStore.TryNormalizeAddress(tab.Address, out _, out _)).Take(100).ToArray();
        SetPreview(eligible, branch.Count == eligible.Length ? "All branch pages are eligible." :
            $"Excluded {branch.Count - eligible.Length} unsupported, sensitive or excess branch entries.", true);
        status.Text = eligible.Length == 0 ? "This branch contains no eligible normal links." : "Review this branch before saving.";
        name.Focus(); name.SelectAll();
    }

    private void UpdateCapture(bool selectedOnly)
    {
        if (library.SelectedItem is not StudyCollection selected) { status.Text = "Select the collection to update first."; return; }
        var capture = browserOwner.CaptureStudyTabsPreview(selectedOnly);
        editingId = selected.Id;
        SetName(selected.Name);
        SetPreview(capture.Tabs, capture.Exclusions, true);
        status.Text = "Review the replacement tabs, then choose Save update. The saved collection changes only after a successful save.";
    }

    private void ShowSelected()
    {
        if (library.SelectedItem is not StudyCollection collection)
        {
            if (!capturePreview) { editingId = null; SetName(string.Empty); SetPreview([], string.Empty, false); }
            return;
        }
        editingId = collection.Id;
        SetName(collection.Name);
        SetPreview(collection.Tabs, "Pins, Keep awake, groups and sidebar membership are saved with each link.", false);
    }

    private void SetPreview(IEnumerable<CapturedStudyTab> tabs, string exclusions, bool capture)
    {
        capturePreview = capture;
        previewTabs.Clear();
        foreach (var tab in tabs) previewTabs.Add(tab);
        excluded.Text = exclusions;
        UpdatePreviewHeading();
    }

    private void SetName(string value)
    {
        updatingEditor = true;
        try { name.Text = value; }
        finally { updatingEditor = false; }
    }

    private void UpdatePreviewHeading()
    {
        previewHeading.Text = previewTabs.Count + " included tab" + (previewTabs.Count == 1 ? string.Empty : "s") + " • source order";
        save.Content = editingId is null ? "Save collection" : "Save update";
        save.IsEnabled = !opening && previewTabs.Count > 0;
    }

    private void RemovePreviewTabs()
    {
        foreach (var tab in preview.SelectedItems.Cast<CapturedStudyTab>().ToArray()) previewTabs.Remove(tab);
        capturePreview = true;
        UpdatePreviewHeading();
        status.Text = "Preview edited. Choose Save to keep these changes.";
    }

    private void SavePreview() => Execute(() =>
    {
        var validName = StudySessionStore.ValidateName(name.Text);
        var existingId = editingId;
        var current = store.List();
        var namedTarget = current.FirstOrDefault(item => item.Id == existingId);
        var matching = current.Where(item => item.Id != existingId &&
            string.Equals(item.Name, validName, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (matching.Length > 0 && (namedTarget is null || !string.Equals(namedTarget.Name, validName, StringComparison.OrdinalIgnoreCase)))
        {
            var decision = ChooseDuplicateName(validName, matching);
            if (decision.Choice == 0) return;
            existingId = decision.Choice == 1 ? decision.ExistingId : null;
        }
        var saved = store.Save(validName, previewTabs.ToArray(), existingId);
        editingId = saved.Id;
        capturePreview = false;
        RefreshLibrary(saved.Id);
        status.Text = "Saved “" + saved.Name + "” with " + saved.Tabs.Count + " tabs.";
    });

    private void RenameSelected() => Execute(() =>
    {
        if (library.SelectedItem is not StudyCollection selected) { status.Text = "Select a saved collection to rename."; return; }
        var validName = StudySessionStore.ValidateName(name.Text);
        if (store.List().Any(item => item.Id != selected.Id && string.Equals(item.Name, validName, StringComparison.OrdinalIgnoreCase)) &&
            CorionMessageBox.Show(this, "Another collection already uses this name. Rename this collection to the same name?", "Rename collection",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        store.Rename(selected.Id, validName);
        RefreshLibrary(selected.Id);
        status.Text = "Collection renamed. Its saved tabs and ID were retained.";
    });

    private void DeleteSelected() => Execute(() =>
    {
        if (library.SelectedItem is not StudyCollection selected) { status.Text = "Select a saved collection to delete."; return; }
        var position = allCollections.ToList().FindIndex(item => item.Id == selected.Id);
        var generation = store.ClearGeneration;
        store.Delete(selected.Id);
        ForgetUndo();
        deletedCollection = selected; deletedPosition = position; deletionGeneration = generation;
        undo.Visibility = Visibility.Visible;
        undoTimer.Start();
        capturePreview = false; editingId = null;
        RefreshLibrary();
        if (library.SelectedItem is null) { SetName(string.Empty); SetPreview([], string.Empty, false); }
        status.Text = "Deleted “" + selected.Name + "”. Undo is available for ten seconds.";
    });

    private void UndoDelete() => Execute(() =>
    {
        if (deletedCollection is not { } deleted) return;
        store.RestoreDeleted(deleted, deletedPosition, deletionGeneration);
        ForgetUndo();
        RefreshLibrary(deleted.Id);
        status.Text = "Collection restored.";
    });

    private void ForgetUndo()
    {
        undoTimer.Stop(); deletedCollection = null;
        undo.Visibility = Visibility.Collapsed;
    }

    private async Task OpenAsync(bool newWindow, bool retryFailed = false)
    {
        if (opening) return;
        var selected = library.SelectedItem as StudyCollection;
        if (!retryFailed && selected is null) { status.Text = "Select a saved collection to open."; return; }
        if (retryFailed && lastOpen is null) return;
        opening = true;
        openCancellation = new CancellationTokenSource();
        var cancellation = openCancellation;
        SetOpeningState(true);
        try
        {
            var reporter = new Progress<StudyOpenProgress>(value =>
            {
                if (isClosed || !opening || !ReferenceEquals(openCancellation, cancellation)) return;
                progress.Value = value.Total == 0 ? 0 : 100d * value.Completed / value.Total;
                status.Text = value.Message;
            });
            status.Text = retryFailed ? "Retrying failed entries…" : "Creating saved tab headers…";
            lastOpen = retryFailed
                ? await browserOwner.RetryStudyCollectionAsync(lastOpen!, cancellation.Token, reporter)
                : await browserOwner.OpenStudyCollectionDetailedAsync(selected!, newWindow, cancellation.Token, reporter);
            if (!isClosed) ShowOpenResult(lastOpen);
        }
        catch (Exception error)
        {
            if (!isClosed) status.Text = "Opening failed. " + error.Message;
            CrashLog.Write("Study collection open failed", error);
        }
        finally
        {
            opening = false;
            if (!isClosed) SetOpeningState(false);
            openCancellation = null;
            cancellation.Dispose();
        }
    }

    private void ShowOpenResult(StudyCollectionOpenOperation operation)
    {
        var results = operation.Results;
        var opened = results.Count(item => item.State == StudyOpenEntryState.Opened);
        var failed = results.Count(item => item.State == StudyOpenEntryState.Failed);
        var skipped = results.Count(item => item.State == StudyOpenEntryState.Skipped);
        var cancelled = results.Count(item => item.State == StudyOpenEntryState.Cancelled);
        status.Text = $"Added {opened} tab headers; {skipped} skipped; {cancelled} cancelled; {failed} failed.";
        if (results.FirstOrDefault(item => item.State == StudyOpenEntryState.Failed) is { } firstFailure)
            status.Text += " " + operation.Collection.Tabs[firstFailure.Index].Title + ": " + firstFailure.Error;
        if (operation.Warning is not null) status.Text += " " + operation.Warning;
        retry.Visibility = failed > 0 ? Visibility.Visible : Visibility.Collapsed;
        retry.ToolTip = "Retry only failed entries from “" + operation.Collection.Name + "”.";
        viewResults.Visibility = Visibility.Visible;
    }

    internal void ShowOperation(StudyCollectionOpenOperation operation)
    {
        lastOpen = operation;
        ShowOpenResult(operation);
    }

    private void SetOpeningState(bool busy)
    {
        foreach (var button in mutatingButtons) button.IsEnabled = !busy;
        library.IsEnabled = !busy; name.IsEnabled = !busy; preview.IsEnabled = !busy;
        cancel.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        retry.IsEnabled = !busy;
        viewResults.IsEnabled = !busy;
        undo.IsEnabled = !busy;
        progress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        RefreshRecoveryAvailability();
        UpdatePreviewHeading();
    }

    private void RefreshRecoveryAvailability()
    {
        try
        {
            var available = ((App)Application.Current).Services.Recovery.ReadPending() is not null;
            recoverPrevious.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
            recoverPrevious.IsEnabled = available && !opening;
        }
        catch (Exception error)
        {
            recoverPrevious.IsEnabled = false;
            recoverPrevious.ToolTip = "Previous recovery data could not be read. " + error.Message;
            CrashLog.Write("Study library recovery availability could not be read", error);
        }
    }

    private void StoreChanged()
    {
        if (!isClosed && !Dispatcher.HasShutdownStarted)
            Dispatcher.BeginInvoke(DispatcherPriority.DataBind, new Action(() => { if (!isClosed) RefreshLibrary(); }));
    }

    private void RefreshLibrary(string? selectedId = null)
    {
        try
        {
            allCollections = store.List();
            ApplyFilter(selectedId);
            if (deletedCollection is not null && store.ClearGeneration != deletionGeneration) ForgetUndo();
        }
        catch (Exception error)
        {
            allCollections = [];
            refreshing = true;
            try { visibleCollections.Clear(); }
            finally { refreshing = false; }
            status.Text = error.Message;
        }
    }

    private void ApplyFilter(string? requestedId = null)
    {
        if (isClosed) return;
        var selectedId = requestedId ?? (library.SelectedItem as StudyCollection)?.Id;
        var query = filter.Text.Trim();
        var filtered = allCollections.Where(collection => query.Length == 0 ||
            collection.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            collection.Tabs.Any(tab => tab.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                tab.Address.Contains(query, StringComparison.OrdinalIgnoreCase))).ToArray();
        refreshing = true;
        try
        {
            visibleCollections.Clear();
            foreach (var collection in filtered) visibleCollections.Add(collection);
            library.SelectedItem = filtered.FirstOrDefault(item => item.Id == selectedId);
        }
        finally { refreshing = false; }
        // A background refresh must not discard an unsaved capture/editor preview.
        if (!capturePreview) ShowSelected();
    }

    private void ShowDetailedResults()
    {
        if (lastOpen is not { } operation) return;
        var dialog = new Window
        {
            Owner = this, Title = "Open results — " + operation.Collection.Name, Width = 650, MinWidth = 460,
            Height = 460, MinHeight = 300, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Icon = Icon, FontFamily = FontFamily, FontSize = FontSize
        };
        dialog.Resources.MergedDictionaries.Add(Resources);
        dialog.SetResourceReference(BackgroundProperty, "ChromePanel");
        dialog.SetResourceReference(ForegroundProperty, "ChromeText");
        var layout = new DockPanel { Margin = new Thickness(18) };
        var explanation = Label("Added means the tab header was created. Website loading and sign-in use the normal tab error and retry controls.", secondary: true);
        DockPanel.SetDock(explanation, Dock.Top); layout.Children.Add(explanation);
        var close = Button("Close", () => dialog.Close()); close.IsCancel = true;
        close.HorizontalAlignment = HorizontalAlignment.Right;
        DockPanel.SetDock(close, Dock.Bottom); layout.Children.Add(close);
        var rows = operation.Results.Select(result =>
        {
            var state = result.State == StudyOpenEntryState.Opened ? "Added" : result.State.ToString();
            return $"{result.Index + 1}. {state} • {operation.Collection.Tabs[result.Index].Title}" +
                (result.Error is null ? string.Empty : "\n" + result.Error);
        }).ToArray();
        var text = TextFactory(".", false);
        text.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
        var rowList = List(rows, new DataTemplate(typeof(string)) { VisualTree = text });
        AutomationProperties.SetName(rowList, "Per-entry open results");
        layout.Children.Add(rowList); dialog.Content = layout;
        dialog.ShowDialog();
    }

    private (int Choice, string? ExistingId) ChooseDuplicateName(string collectionName, IReadOnlyList<StudyCollection> matching)
    {
        var choice = 0;
        string? existingId = null;
        var dialog = new Window
        {
            Owner = this, Title = "Collection name already exists", Width = 480, SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false, Icon = Icon, FontFamily = FontFamily, FontSize = FontSize
        };
        dialog.Resources.MergedDictionaries.Add(Resources);
        dialog.SetResourceReference(BackgroundProperty, "ChromePanel");
        dialog.SetResourceReference(ForegroundProperty, "ChromeText");
        var content = new StackPanel { Margin = new Thickness(20) };
        content.Children.Add(Label("“" + collectionName + "” already exists.", heading: false));
        content.Children.Add(Label("Update existing replaces that collection’s links. Save another copy creates a separate collection with a new ID.", secondary: true));
        var targetChoice = new ComboBox { Margin = new Thickness(0, 0, 0, 12), MinHeight = 30 };
        targetChoice.SetResourceReference(Control.BackgroundProperty, "ChromeInput");
        targetChoice.SetResourceReference(Control.ForegroundProperty, "ChromeText");
        AutomationProperties.SetName(targetChoice, "Existing collection to update");
        foreach (var target in matching)
            targetChoice.Items.Add(new ComboBoxItem
            {
                Content = $"{target.Tabs.Count} tabs • {target.ModifiedAt.LocalDateTime:g} • {target.Tabs[0].Title}", Tag = target.Id,
                Foreground = (System.Windows.Media.Brush)FindResource("ChromeText"),
                Background = (System.Windows.Media.Brush)FindResource("ChromePanel")
            });
        targetChoice.SelectedIndex = 0;
        if (matching.Count > 1) { content.Children.Add(Label("Choose the existing collection to update:")); content.Children.Add(targetChoice); }
        var actions = new WrapPanel();
        actions.Children.Add(Button("Update existing", () =>
        { existingId = (targetChoice.SelectedItem as ComboBoxItem)?.Tag as string; choice = 1; dialog.Close(); }));
        actions.Children.Add(Button("Save another copy", () => { choice = 2; dialog.Close(); }));
        var dismiss = Button("Cancel", () => dialog.Close()); dismiss.IsCancel = true;
        actions.Children.Add(dismiss);
        content.Children.Add(actions); dialog.Content = content;
        dialog.ShowDialog();
        return (choice, existingId);
    }

    private void Execute(Action action)
    {
        if (opening || isClosed) return;
        try { action(); }
        // A name that does not pass the rules is a hint to fix it, not a failure: no "could not be saved" and no crash-log entry.
        catch (ArgumentException error) { status.Text = error.Message; }
        catch (Exception error)
        {
            status.Text = "The action could not be saved. Your preview is still available. " + error.Message;
            CrashLog.Write("Study collection action failed", error);
        }
    }

    private TextBlock Label(string text, bool secondary = false, bool heading = false)
    {
        var label = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 7),
            FontSize = heading ? 22 : 13, FontWeight = heading ? FontWeights.SemiBold : FontWeights.Normal };
        label.SetResourceReference(TextBlock.ForegroundProperty, secondary ? "ChromeMutedText" : "ChromeText");
        return label;
    }

    private TextBox Input(string accessibleName, int maximumLength)
    {
        var input = new TextBox { MaxLength = maximumLength, MinHeight = 30, Style = (Style)FindResource("BookmarkDialogInput") };
        AutomationProperties.SetName(input, accessibleName);
        return input;
    }

    /// <summary>A muted hint inside an empty box until something is typed, placed where typed text starts.</summary>
    private static Grid WithHint(TextBox box, string text)
    {
        var hint = new TextBlock { Text = text, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "ChromeMutedText");
        box.TextChanged += (_, _) => hint.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        box.Loaded += (_, _) => box.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>
        {
            var caret = box.GetRectFromCharacterIndex(0);
            hint.FontSize = box.FontSize;
            hint.Margin = new Thickness(caret.IsEmpty || double.IsNaN(caret.X) ? box.Padding.Left + 2 : caret.X, 0, box.Padding.Right, 0);
        });
        var grid = new Grid(); grid.Children.Add(box); grid.Children.Add(hint); return grid;
    }

    private Button Button(string text, Action action)
    {
        var button = new Button { Content = text, Padding = new Thickness(11, 6, 11, 6), Margin = new Thickness(0, 0, 6, 4),
            Style = (Style)FindResource("BookmarkDialogButton") };
        button.Click += (_, _) => action();
        return button;
    }

    private Button ActionButton(string text, Action action)
    {
        var button = Button(text, action);
        mutatingButtons.Add(button);
        return button;
    }

    private ListBox List(object source, DataTemplate template)
    {
        var list = new ListBox { ItemsSource = (System.Collections.IEnumerable)source, ItemTemplate = template,
            BorderThickness = new Thickness(1), Padding = new Thickness(2), HorizontalContentAlignment = HorizontalAlignment.Stretch };
        list.SetResourceReference(Control.BackgroundProperty, "ChromeInput");
        list.SetResourceReference(Control.ForegroundProperty, "ChromeText");
        list.SetResourceReference(Control.BorderBrushProperty, "ChromeDivider");
        VirtualizingPanel.SetIsVirtualizing(list, true);
        VirtualizingPanel.SetVirtualizationMode(list, VirtualizationMode.Recycling);
        ScrollViewer.SetCanContentScroll(list, true);
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        var itemStyle = new Style(typeof(ListBoxItem));
        itemStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(8, 7, 8, 7)));
        itemStyle.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
        itemStyle.Setters.Add(new Setter(Control.ForegroundProperty, FindResource("ChromeText")));
        list.ItemContainerStyle = itemStyle;
        return list;
    }

    private DataTemplate CollectionTemplate()
    {
        var stack = new FrameworkElementFactory(typeof(StackPanel));
        var title = TextFactory("Name", false); stack.AppendChild(title);
        var count = TextFactory("Tabs.Count", true);
        count.SetBinding(TextBlock.TextProperty, new Binding("Tabs.Count") { StringFormat = "{0} saved tabs" });
        stack.AppendChild(count);
        var modified = TextFactory("ModifiedAt", true);
        modified.SetBinding(TextBlock.TextProperty, new Binding("ModifiedAt") { StringFormat = "Updated {0:g}" });
        stack.AppendChild(modified);
        return new DataTemplate(typeof(StudyCollection)) { VisualTree = stack };
    }

    private DataTemplate TabTemplate()
    {
        var stack = new FrameworkElementFactory(typeof(StackPanel));
        stack.AppendChild(TextFactory("Title", false));
        stack.AppendChild(TextFactory("Address", true));
        var state = TextFactory("GroupName", true);
        state.SetBinding(TextBlock.TextProperty, new MultiBinding
        {
            Converter = new StudyTabLayoutConverter(),
            Bindings = { new Binding("IsPinned"), new Binding("KeepAwake"), new Binding("GroupName"),
                new Binding("GroupCollapsed"), new Binding("IsVertical") }
        });
        stack.AppendChild(state);
        return new DataTemplate(typeof(CapturedStudyTab)) { VisualTree = stack };
    }

    private FrameworkElementFactory TextFactory(string path, bool secondary)
    {
        var text = new FrameworkElementFactory(typeof(TextBlock));
        text.SetBinding(TextBlock.TextProperty, new Binding(path));
        text.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        text.SetValue(TextBlock.MarginProperty, new Thickness(0, secondary ? 3 : 0, 0, 0));
        text.SetResourceReference(TextBlock.ForegroundProperty, secondary ? "ChromeMutedText" : "ChromeText");
        if (!secondary) text.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
        return text;
    }

    private sealed class StudyTabLayoutConverter : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, System.Globalization.CultureInfo culture)
        {
            var labels = new List<string>();
            if (values[0] is true) labels.Add("Pinned");
            if (values[1] is true) labels.Add("Keep awake");
            if (values[4] is true) labels.Add("Vertical sidebar");
            if (values[2] is string group) labels.Add("Group: " + group + (values[3] is true ? " (collapsed)" : string.Empty));
            return string.Join(" • ", labels);
        }
        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, System.Globalization.CultureInfo culture) =>
            throw new NotSupportedException();
    }
}
