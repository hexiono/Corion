using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Corion.Shell;

internal sealed class ReadingLibraryWindow : EverydayToolWindow
{
    private readonly ReadingLibraryStore store;
    private readonly Action<string> openOriginal;
    private readonly TextBox filter;
    private readonly ListBox articles = new();
    private readonly TextBox content;
    private readonly TextBlock status;
    private readonly TextBlock source;
    private readonly Button delete;
    private readonly Button original;
    private string? selectedId;
    private bool isClosed;
    private bool searchLoading;
    private bool deleting;
    private long searchRevision;
    private readonly DispatcherTimer searchDebounce;
    private CancellationTokenSource? searchCancellation;

    internal ReadingLibraryWindow(Window owner, ReadingLibraryStore store, Action<string> openOriginal, string? selectedId = null)
        : base(owner, "Offline reading", 1000, 740)
    {
        this.store = store; this.openOriginal = openOriginal; this.selectedId = selectedId;
        searchDebounce = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(180) };
        searchDebounce.Tick += async (_, _) => { searchDebounce.Stop(); await RefreshAsync(); };
        var header = new StackPanel(); header.Children.Add(Label("Offline reading", true));
        header.Children.Add(Label("Saved text stays in this profile. Original sites are contacted only when you choose Open original. Up to 100 articles / 24 MiB."));
        header.Children.Add(Label("Search saved articles"));
        filter = Named(Input("Search saved articles", 200), "ReadingLibrarySearch");
        filter.Margin = new Thickness(0, 0, 0, 12); header.Children.Add(filter);
        DockPanel.SetDock(header, Dock.Top); Body.Children.Add(header);
        status = Named(Label(""), "ReadingLibraryStatus"); status.Margin = new Thickness(0, 10, 0, 0); DockPanel.SetDock(status, Dock.Bottom); Body.Children.Add(status);
        var layout = new Grid(); layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(300) });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        articles.Margin = new Thickness(0, 0, 14, 0); AutomationProperties.SetName(articles, "Saved articles"); layout.Children.Add(articles);
        var reading = new DockPanel(); Grid.SetColumn(reading, 1); layout.Children.Add(reading);
        var commands = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) }; original = ActionButton("Open original", OpenOriginal); delete = ActionButton("Delete saved article", Delete);
        original.IsEnabled = delete.IsEnabled = false;
        commands.Children.Add(original); commands.Children.Add(delete); DockPanel.SetDock(commands, Dock.Bottom); reading.Children.Add(commands);
        source = Label("Choose an article to read its saved text."); source.MaxHeight = 100;
        DockPanel.SetDock(source, Dock.Top); reading.Children.Add(source);
        content = Named(Input("Saved article text", ReadingLibraryStore.MaximumArticleCharacters + 2048), "ReadingLibraryText");
        content.IsReadOnly = true; content.TextWrapping = TextWrapping.Wrap; content.AcceptsReturn = true;
        content.VerticalContentAlignment = VerticalAlignment.Top; content.FontSize = 15; content.Padding = new Thickness(16);
        content.VerticalScrollBarVisibility = ScrollBarVisibility.Auto; content.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        reading.Children.Add(content); Body.Children.Add(layout);
        filter.TextChanged += (_, _) => QueueRefresh();
        articles.SelectionChanged += (_, _) => Select();
        store.Changed += StoreChanged;
        Closed += (_, _) =>
        {
            isClosed = true; store.Changed -= StoreChanged; ++searchRevision;
            searchDebounce.Stop(); searchCancellation?.Cancel();
        };
        Loaded += (_, _) => filter.Focus(); QueueRefresh();
    }
    private void StoreChanged()
    {
        if (isClosed || Dispatcher.HasShutdownStarted) return;
        if (Dispatcher.CheckAccess()) QueueRefresh();
        else Dispatcher.BeginInvoke(new Action(() => { if (!isClosed) QueueRefresh(); }));
    }
    private SavedReadingArticle? Selected => (articles.SelectedItem as ListBoxItem)?.Tag as SavedReadingArticle;
    private void QueueRefresh()
    {
        if (isClosed) return;
        ++searchRevision; searchCancellation?.Cancel(); searchDebounce.Stop();
        searchLoading = true; original.IsEnabled = delete.IsEnabled = false;
        status.Text = deleting ? "Deleting saved article…" : "Searching saved articles…";
        searchDebounce.Start();
    }
    private async Task RefreshAsync()
    {
        if (isClosed) return;
        var selection = Selected?.Id ?? selectedId; var query = filter.Text; var revision = searchRevision;
        using var cancellation = new CancellationTokenSource(); searchCancellation = cancellation;
        try
        {
            // Load and search one bounded snapshot on a worker. Neither disk reads nor
            // scanning all saved article bodies runs inside TextChanged/on the dispatcher.
            var result = await Task.Run(() => store.SearchSnapshot(query, cancellation.Token), cancellation.Token);
            if (isClosed || cancellation.IsCancellationRequested || revision != searchRevision) return;
            var matches = result.Matches; searchLoading = false;
            articles.Items.Clear();
            foreach (var item in matches)
            {
                var panel = new StackPanel(); panel.Children.Add(new TextBlock { Text = item.Title, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold });
                var detail = Label(item.SavedUtc.ToLocalTime().ToString("dd MMM yyyy") + " · " + new Uri(item.SourceUrl).Host);
                detail.Margin = new Thickness(0, 5, 0, 0); panel.Children.Add(detail);
                var row = new ListBoxItem { Content = panel, Tag = item }; articles.Items.Add(row);
                if (item.Id == selection) articles.SelectedItem = row;
            }
            if (articles.SelectedItem is null && articles.Items.Count > 0) articles.SelectedIndex = 0;
            status.Text = matches.Count == 0 ? (result.Total == 0 ? "No saved articles yet. On an article page, choose Save article offline." : "No articles match your search.") : $"{matches.Count} shown · {result.Total}/{ReadingLibraryStore.MaximumItems} saved";
            Select();
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            if (isClosed || cancellation.IsCancellationRequested || revision != searchRevision) return;
            searchLoading = false; articles.Items.Clear(); Select(); status.Text = error.Message;
        }
        finally { if (ReferenceEquals(searchCancellation, cancellation)) searchCancellation = null; }
    }
    private void Select()
    {
        var item = Selected; selectedId = item?.Id;
        original.IsEnabled = delete.IsEnabled = item is not null && !searchLoading && !deleting;
        source.Text = item is null ? "Choose an article to read its saved text." : item.SourceUrl + "\nSaved " + item.SavedUtc.ToLocalTime().ToString("f");
        // WPF text only: saved markup never becomes a document, DOM, image, link or script.
        content.Text = item is null ? "" : item.Title + "\n" + item.Byline + "\n\n" + string.Join("\n\n", item.Blocks.Select(block => block.Text));
        content.ScrollToHome();
    }
    private void OpenOriginal()
    {
        if (searchLoading || deleting || Selected is not { } item) return;
        if (CorionMessageBox.Show(this, "Open the original website? This contacts the site online:\n\n" + item.SourceUrl,
            "Open original article", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        openOriginal(item.SourceUrl); Close();
    }
    private async void Delete()
    {
        if (searchLoading || deleting || Selected is not { } item || CorionMessageBox.Show(this, "Delete this saved article?\n\n" + item.Title,
            "Delete saved article", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        deleting = true; original.IsEnabled = delete.IsEnabled = false; status.Text = "Deleting saved article…";
        try { await Task.Run(() => store.Delete(item.Id)); if (!isClosed) { selectedId = null; QueueRefresh(); } }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        { if (!isClosed) status.Text = error.Message; }
        finally { deleting = false; if (!isClosed) Select(); }
    }
}

internal sealed class TranslationConsentWindow : EverydayToolWindow
{
    internal string? TargetLanguage { get; private set; }
    internal TranslationConsentWindow(Window owner, string source, bool selection, bool isPrivate) : base(owner, "Online translation", 600, 570)
    {
        var panel = new StackPanel(); panel.Children.Add(Label(selection ? "Translate selected text" : "Translate this page", true));
        panel.Children.Add(Label(selection
            ? "Continuing opens Google Translate online and sends the exact selected text below to Google. The source tab stays open."
            : "Continuing opens Google Translate online and sends the full page URL below to Google. Google may retrieve the page; signed access in its URL may be shared. The source tab stays open."));
        if (isPrivate) panel.Children.Add(Label("This also shares data with Google from a private tab. The new translation tab remains private."));
        var preview = Input(selection ? "Text to send to Google" : "Page URL to send to Google", Math.Max(source.Length, 1));
        preview.IsReadOnly = true; preview.Text = source; preview.TextWrapping = TextWrapping.Wrap;
        preview.VerticalContentAlignment = VerticalAlignment.Top;
        preview.Height = 160; preview.VerticalScrollBarVisibility = ScrollBarVisibility.Auto; panel.Children.Add(preview);
        panel.Children.Add(Label("Translate to"));
        var language = new ComboBox { ItemsSource = TranslationRequest.Languages.Select(item => item.Name).ToArray(), SelectedIndex = 0,
            Margin = new Thickness(0, 0, 0, 12), MinHeight = 32 };
        language.Style = BrowserToolsTheme.ComboStyle;
        AutomationProperties.SetName(language, "Translation target language"); panel.Children.Add(language);
        var buttons = new WrapPanel(); buttons.Children.Add(ActionButton("Open Google Translate", () =>
        { if (language.SelectedIndex < 0) return; TargetLanguage = TranslationRequest.Languages[language.SelectedIndex].Code; DialogResult = true; }));
        buttons.Children.Add(ActionButton("Cancel", Close)); panel.Children.Add(buttons);
        Body.Children.Add(new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
    }
}
