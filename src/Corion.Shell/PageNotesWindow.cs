using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Corion.Shell;

/// <summary>Native text-only library and editor. Refresh never replaces an unsaved draft.</summary>
internal sealed class PageNotesWindow : Window
{
    private readonly MainWindow owner;
    private readonly IPageNotesController controller;
    private readonly PageAnnotationStore store;
    private readonly ObservableCollection<PageAnnotation> rows = [];
    private readonly ListBox list = new();
    private readonly TextBox filter = new();
    private readonly TextBox editor = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxLength = PageAnnotationStore.MaximumNote, MinHeight = 140 };
    private readonly TextBlock title = new(), source = new(), quote = new(), status = new();
    private readonly Button save, delete, undo;
    // Ten-second Undo for an ordinary deletion of a saved note. Temporary (private) notes are not kept.
    private readonly System.Windows.Threading.DispatcherTimer undoTimer = new() { Interval = TimeSpan.FromSeconds(10) };
    private readonly System.Windows.Threading.DispatcherTimer filterTimer = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private PageAnnotation? deletedNote;
    private int deletedGeneration;
    private readonly List<Button> actions = [];
    private readonly CancellationTokenSource lifetime = new();
    private PageAnnotation? draft;
    private PageIdentity? capturedPage;
    private IReadOnlyList<PageAnnotation> allRows = [];
    private int draftGeneration;
    private long refreshVersion;
    private bool dirty, updating, busy, closed, ownerClosing;
    internal bool Temporary { get; }

    internal PageNotesWindow(MainWindow owner, PageAnnotationStore store, bool temporary)
    {
        this.owner = owner; controller = owner; this.store = store; Temporary = temporary;
        Owner = owner; Icon = owner.Icon; FontFamily = owner.FontFamily; FontSize = 13;
        Resources.MergedDictionaries.Add(owner.Resources); // before the glass, so a light theme can't override it
        InstallerToolChrome.Adopt(this, minimize: true); // UI preview: installer style
        Title = temporary ? "Temporary page notes — Private" : "Page notes — " + ProfilePaths.CurrentDisplayName;
        Width = 860; Height = 650; MinWidth = 650; MinHeight = 480; ShowInTaskbar = false; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(BackgroundProperty, "ChromePanel"); SetResourceReference(ForegroundProperty, "ChromeText");
        var root = new DockPanel { Margin = new Thickness(20) };
        var heading = Label(temporary ? "Page notes · Temporary" : "Page notes", 20);
        DockPanel.SetDock(heading, Dock.Top); root.Children.Add(heading);
        var hint = Label(temporary ? "Private quotes and notes stay in this window's memory and are erased when the browser window closes." :
            "Select article text and choose Add study note. Plain study notes remain in the existing notes tray.");
        DockPanel.SetDock(hint, Dock.Top); root.Children.Add(hint);
        status.TextWrapping = TextWrapping.Wrap; status.MinHeight = 42;
        status.SetResourceReference(ForegroundProperty, "ChromeSecondaryText"); AutomationProperties.SetName(status, "Page notes status");
        var footer = new StackPanel(); footer.Children.Add(status);
        var close = Button("Close", Close); close.HorizontalAlignment = HorizontalAlignment.Right; footer.Children.Add(close); DockPanel.SetDock(footer, Dock.Bottom); root.Children.Add(footer);
        var columns = new Grid(); columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.4, GridUnitType.Star) });
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) }); columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.6, GridUnitType.Star) });
        var library = new DockPanel(); filter.MaxLength = 160; filter.Margin = new Thickness(0, 0, 0, 8); Input(filter, "Filter page notes by title, source or note");
        // Debounce typing (150 ms); clearing the field restores the full list immediately.
        filter.TextChanged += (_, _) => { filterTimer.Stop(); if (filter.Text.Length == 0) ApplyFilter(); else filterTimer.Start(); };
        filterTimer.Tick += (_, _) => { filterTimer.Stop(); if (!closed) ApplyFilter(); };
        var filterBox = WithHint(filter, "Filter by title, source or note"); filterBox.Margin = filter.Margin; filter.Margin = new Thickness(0);
        DockPanel.SetDock(filterBox, Dock.Top); library.Children.Add(filterBox);
        var refresh = Button("Refresh library", async () => await RefreshAsync()); DockPanel.SetDock(refresh, Dock.Bottom); library.Children.Add(refresh);
        refresh.Margin = new Thickness(0, 8, 0, 0); // it sat right against the bottom of the list
        list.ItemsSource = rows; list.DisplayMemberPath = "Source.Title";
        list.SetResourceReference(BackgroundProperty, "ChromeBackground"); list.SetResourceReference(ForegroundProperty, "ChromeText");
        VirtualizingStackPanel.SetIsVirtualizing(list, true); VirtualizingStackPanel.SetVirtualizationMode(list, VirtualizationMode.Recycling);
        AutomationProperties.SetName(list, "Page notes library");
        list.SelectionChanged += (_, _) =>
        {
            if (updating || list.SelectedItem is not PageAnnotation item) return;
            if (!DiscardDraft()) { updating = true; list.SelectedItem = draft; updating = false; return; }
            SetDraft(item, null, store.ClearGeneration);
        };
        library.Children.Add(list); columns.Children.Add(library);
        var detail = new StackPanel(); Grid.SetColumn(detail, 2);
        foreach (var block in new[] { title, source, quote }) { block.TextWrapping = TextWrapping.Wrap; block.Margin = new Thickness(0, 0, 0, 10); block.SetResourceReference(ForegroundProperty, "ChromeText"); }
        title.FontWeight = FontWeights.SemiBold; source.SetResourceReference(ForegroundProperty, "ChromeSecondaryText");
        detail.Children.Add(title); detail.Children.Add(source);
        detail.Children.Add(new ScrollViewer { Content = quote, MaxHeight = 170, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Input(editor, "Page note (maximum 8,000 characters)"); editor.TextChanged += (_, _) => { if (!updating) dirty = true; };
        var noteLabel = Label("Note"); noteLabel.Margin = new Thickness(0, 0, 0, 6); // the box had only a tooltip, like the filter above
        detail.Children.Add(noteLabel); detail.Children.Add(editor);
        var controls = new WrapPanel { Margin = new Thickness(0, 10, 0, 8) };
        save = Button("Save", SaveAsync); delete = Button("Delete", DeleteAsync); undo = Button("Undo delete", UndoDeleteAsync);
        undo.Visibility = Visibility.Collapsed; undoTimer.Tick += (_, _) => ForgetUndo();
        controls.Children.Add(save); controls.Children.Add(delete); controls.Children.Add(undo);
        // These need an open note; with none they did nothing at all, so grey them out like Save and Delete (SetBusy).
        needsNote.Add(Button("Reveal current", async () => await RevealAsync(false)));
        needsNote.Add(Button("Return to passage", async () => await RevealAsync(true)));
        needsNote.Add(Button("Open source", () => { if (draft is not null) owner.OpenPageNoteSource(draft, Temporary); }));
        needsNote.Add(Button("Copy quote", () => { if (draft is not null) owner.CopyPageNoteText(draft.Anchor.Exact); }));
        foreach (var button in needsNote) controls.Children.Add(button);
        controls.Children.Add(Button("Copy draft", () => owner.CopyPageNoteText(editor.Text)));
        if (!temporary) controls.Children.Add(Button("Export saved notes…", () => owner.OpenResearchExport()));
        detail.Children.Add(controls); columns.Children.Add(new ScrollViewer { Content = detail, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Grid.SetColumn(columns.Children[columns.Children.Count - 1], 2);
        root.Children.Add(columns); Content = root;
        NativeToolAccessibility.Attach(this, root);
        Closing += OnClosing; Closed += (_, _) => { closed = true; ForgetUndo(); filterTimer.Stop(); lifetime.Cancel(); lifetime.Dispose(); store.Changed -= StoreChanged; };
        if (!temporary) store.Changed += StoreChanged;
        Loaded += async (_, _) => await RefreshAsync();
        SetBusy(false);
    }
    internal void BeginDraft(PageAnnotation annotation, PageIdentity page, int generation)
    {
        if (busy || !DiscardDraft()) return;
        updating = true; list.SelectedItem = null; updating = false;
        SetDraft(annotation, page, generation); dirty = true;
        status.Text = Temporary ? "Temporary draft — saved only in memory." : "Draft — Save writes this quote and note to this profile."; editor.Focus();
    }
    private void SetDraft(PageAnnotation annotation, PageIdentity? page, int generation)
    {
        draft = annotation; capturedPage = page; draftGeneration = generation;
        title.Text = annotation.Source.Title; source.Text = annotation.Source.Address; quote.Text = annotation.Anchor.Exact;
        updating = true; editor.Text = annotation.Note; updating = false; dirty = false; SetBusy(false);
    }
    private bool DiscardDraft() => !dirty || CorionMessageBox.Show(this, "Discard this unsaved draft? Copy draft keeps the text available before closing.",
        "Page notes", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
    private async void SaveAsync()
    {
        if (busy || draft is null) return;
        var annotation = draft with { Note = editor.Text }; SetBusy(true); status.Text = "Saving…";
        try
        {
            var saved = await controller.SaveAsync(annotation, capturedPage, Temporary, draftGeneration, lifetime.Token);
            if (closed) return;
            draft = saved; capturedPage = null; dirty = false; status.Text = Temporary ? "Saved in memory for this browser window." : "Saved.";
            await RefreshAsync();
        }
        catch (Exception error) { if (!closed) { dirty = true; status.Text = "Save failed — draft kept. " + error.Message; } }
        finally { if (!closed) SetBusy(false); }
    }
    private async void DeleteAsync()
    {
        if (busy || draft is null || capturedPage is not null) return;
        if (CorionMessageBox.Show(this, "Delete this page note?", "Page notes", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        var id = draft.Id; var removed = draft; var generation = draftGeneration; SetBusy(true);
        try
        {
            await owner.DeletePageNoteAsync(id, Temporary, generation);
            if (closed) return;
            if (generation != store.ClearGeneration) { status.Text = "The notes library changed."; return; }
            draft = null; dirty = false; capturedPage = null; updating = true; editor.Clear(); updating = false;
            title.Text = source.Text = quote.Text = "";
            ForgetUndo();
            if (Temporary) status.Text = "Deleted.";
            else
            {
                deletedNote = removed; deletedGeneration = generation;
                undo.Visibility = Visibility.Visible; undoTimer.Start();
                status.Text = "Deleted. Undo is available for ten seconds.";
            }
            await RefreshAsync();
        }
        catch (Exception error) { if (!closed) status.Text = "Delete failed — note kept. " + error.Message; }
        finally { if (!closed) SetBusy(false); }
    }
    private async void UndoDeleteAsync()
    {
        if (busy || deletedNote is not { } note) return;
        var generation = deletedGeneration; ForgetUndo(); SetBusy(true);
        try
        {
            await owner.RestorePageNoteAsync(note, generation);
            if (closed) return;
            await RefreshAsync();
            if (!dirty && draft is null) { SetDraft(note, null, generation); updating = true; list.SelectedItem = rows.FirstOrDefault(item => item.Id == note.Id); updating = false; }
            status.Text = "Note restored.";
        }
        catch (Exception error) { if (!closed) status.Text = "Undo failed. " + error.Message; }
        finally { if (!closed) SetBusy(false); }
    }
    private void ForgetUndo()
    {
        undoTimer.Stop(); deletedNote = null;
        undo.Visibility = Visibility.Collapsed;
    }
    private async Task RevealAsync(bool openSource)
    {
        if (busy || draft is null) return;
        SetBusy(true); status.Text = openSource ? "Opening source and finding passage…" : "Finding passage…";
        try
        {
            var found = await controller.RevealAsync(draft, openSource, lifetime.Token);
            if (!closed) status.Text = found ? "Passage revealed." : "Passage changed or unavailable. Use Copy quote or Open source.";
        }
        catch (Exception error) { if (!closed) status.Text = "Passage changed or unavailable. " + error.Message + " Use Copy quote or Open source."; }
        finally { if (!closed) SetBusy(false); }
    }
    private async Task RefreshAsync()
    {
        if (closed) return;
        var version = ++refreshVersion; var generation = store.ClearGeneration;
        try
        {
            var snapshot = await owner.ReadPageNotesAsync(Temporary, generation);
            if (closed || owner.IsShellClosed || version != refreshVersion || generation != store.ClearGeneration) return;
            allRows = snapshot; ApplyFilter();
        }
        catch (Exception error) { if (!closed && version == refreshVersion) status.Text = "Library unavailable. " + error.Message; }
    }
    private void StoreChanged() => Dispatcher.BeginInvoke(new Action(async () =>
    {
        if (closed) return;
        if (deletedNote is not null && deletedGeneration != store.ClearGeneration) ForgetUndo();
        if (draft is not null && draftGeneration != store.ClearGeneration) status.Text = "Page notes were cleared. This editor draft is kept; copy it before closing.";
        await RefreshAsync();
    }));
    private void ApplyFilter()
    {
        updating = true;
        try
        {
            rows.Clear();
            foreach (var item in allRows.Where(item => (item.Source.Title + " " + item.Source.Address + " " + item.Note).Contains(filter.Text, StringComparison.OrdinalIgnoreCase))) rows.Add(item);
            if (draft is not null) list.SelectedItem = rows.FirstOrDefault(item => item.Id == draft.Id);
        }
        finally { updating = false; }
    }
    private void SetBusy(bool value)
    { busy = value; editor.IsReadOnly = value; list.IsEnabled = !value; foreach (var button in actions) button.IsEnabled = !value; foreach (var button in needsNote) button.IsEnabled = !value && draft is not null; save.IsEnabled = !value && draft is not null; delete.IsEnabled = !value && draft is not null && capturedPage is null; }
    private Button Button(string text, Action action)
    { var button = new Button { Content = text, Margin = new Thickness(0, 0, 6, 6), Padding = new Thickness(10, 6, 10, 6) }; button.SetResourceReference(StyleProperty, "ChromeActionButtonStyle"); button.Click += (_, _) => action(); actions.Add(button); return button; }
    private static TextBlock Label(string text, int size = 13) => new() { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) };
    private readonly List<Button> needsNote = [];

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

    private static void Input(TextBox box, string name)
    { box.Padding = new Thickness(8); box.SetResourceReference(BackgroundProperty, "ChromeBackground"); box.SetResourceReference(ForegroundProperty, "ChromeText"); box.SetResourceReference(BorderBrushProperty, "ChromeDivider"); AutomationProperties.SetName(box, name); box.ToolTip = name; }
    private void OnClosing(object? sender, CancelEventArgs e)
    { if (!ownerClosing && (busy || !DiscardDraft())) e.Cancel = true; }
    internal void CloseForOwner() { ownerClosing = true; lifetime.Cancel(); Close(); }
}
