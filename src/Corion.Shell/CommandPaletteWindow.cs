using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;

namespace Corion.Shell;

/// <summary>Native keyboard-first surface; no browser or remote search is involved.</summary>
internal class CommandPaletteWindow : EverydayToolWindow
{
    protected override bool RestoreOwnerFocusOnClose => false;
    private readonly TextBox query;
    private readonly ListBox results = new();
    private readonly TextBlock status;
    private readonly DispatcherTimer debounce = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly Func<bool> authorized;
    private readonly Func<LocalSearchItem, Task> execute;
    private IReadOnlyList<LocalSearchItem> entries = [];
    private string? source;
    private volatile bool retired;
    private bool running;
    private int refreshVersion;
    private string? displayedQuery, displayedSource;
    internal bool Retired => retired;
    internal bool SuppressReturnFocus { get; private set; }
    internal void CloseForOwnerChange() { SuppressReturnFocus = true; if (!retired) Close(); }
    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        // WM_ACTIVATE can raise Deactivated during native Close, before Closed.
        // Retire first so that callback and late search completions cannot close again.
        retired = true;
        base.OnClosing(e);
        if (e.Cancel) retired = false;
    }
    internal CommandPaletteWindow(MainWindow owner, string title, string hint, Func<bool> authorized,
        Func<LocalSearchItem, Task> execute, bool library = false) : base(owner, title, library ? 820 : 860, library ? 660 : 570)
    {
        this.authorized = authorized; this.execute = execute;
        SetResourceReference(BackgroundProperty, "ChromePanel"); SetResourceReference(ForegroundProperty, "ChromeText");
        if (library && UiOptions.CorionLetterHeaders)
        {
            var letters = CorionLetters.Create(30, owner.CorionLettersPicture());
            letters.Margin = new Thickness(0, 2, 0, 8);
            Body.Children.Add(DockTop(letters));
        }
        Body.Children.Add(DockTop(ChromeLabel(title, true)));
        Body.Children.Add(DockTop(ChromeLabel(hint)));
        query = Named(Input("Search " + title.ToLowerInvariant(), 512), library ? "UnifiedLibraryQuery" : "CommandPaletteQuery");
        query.SetResourceReference(TextBox.CaretBrushProperty, "ChromeText");
        query.Margin = new Thickness(0, 4, 0, 12); query.SetResourceReference(Control.BackgroundProperty, "ChromeInput"); query.SetResourceReference(Control.ForegroundProperty, "ChromeText");
        if (library)
        {
            // The library's box was empty with only a screen-reader name. Say what it searches until something is typed, like the address bar.
            var box = new Grid { Margin = query.Margin }; query.Margin = new Thickness(0);
            var prompt = new TextBlock { Text = "Search bookmarks, history, notes and reading", IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center,
                FontSize = query.FontSize, TextTrimming = TextTrimming.CharacterEllipsis };
            prompt.SetResourceReference(TextBlock.ForegroundProperty, "ChromeMutedText");
            // Line it up with typed text: ask the box where its first character goes once it has been laid out.
            query.Loaded += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
            {
                var caret = query.GetRectFromCharacterIndex(0);
                var left = caret.IsEmpty || double.IsNaN(caret.X) ? query.Padding.Left + query.BorderThickness.Left + 2 : caret.X;
                prompt.Margin = new Thickness(left, 0, query.Padding.Right, 0);
            });
            query.TextChanged += (_, _) => prompt.Visibility = query.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            box.Children.Add(query); box.Children.Add(prompt); Body.Children.Add(DockTop(box));
        }
        else Body.Children.Add(DockTop(query));
        if (library)
        {
            var filters = new ComboBox { ItemsSource = new[] { "All sources", "Bookmark", "History", "Page note", "Research", "Study session", "Reading" }, SelectedIndex = 0, Margin = new Thickness(0,0,0,10), MinHeight = 30 };
            filters.Style = BrowserToolsTheme.ComboStyle;
            AutomationProperties.SetName(filters, "Library source");
            filters.SelectionChanged += (_, _) => { source = filters.SelectedIndex == 0 ? null : filters.SelectedItem as string; Refresh(); };
            Body.Children.Add(DockTop(filters));
        }
        status = ChromeLabel("Loading…"); DockPanel.SetDock(status, Dock.Bottom); Body.Children.Add(status);
        var footer = ChromeLabel("↑ ↓  Choose     Enter  Open     Esc  Close"); footer.Margin = new Thickness(0, 10, 0, 4); DockPanel.SetDock(footer, Dock.Bottom); Body.Children.Add(footer);
        results = Named(results, library ? "UnifiedLibraryResults" : "CommandPaletteResults");
        results.SetResourceReference(Control.BackgroundProperty, "ChromeBackground"); results.SetResourceReference(Control.ForegroundProperty, "ChromeText");
        results.Resources.Add(typeof(ListBoxItem), (Style)XamlReader.Parse("""
            <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" TargetType="ListBoxItem">
              <Setter Property="HorizontalContentAlignment" Value="Stretch"/><Setter Property="Padding" Value="12,10"/><Setter Property="Margin" Value="3,2"/>
              <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="ListBoxItem"><Border Name="Row" Background="Transparent" CornerRadius="10" Padding="{TemplateBinding Padding}"><ContentPresenter/></Border><ControlTemplate.Triggers>
                <Trigger Property="IsSelected" Value="True"><Setter TargetName="Row" Property="Background" Value="{DynamicResource ChromeSelectedTab}"/></Trigger>
                <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Row" Property="BorderBrush" Value="{DynamicResource ChromeFocus}"/><Setter TargetName="Row" Property="BorderThickness" Value="1"/></Trigger>
              </ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter>
            </Style>
            """));
        results.ItemTemplate = (DataTemplate)XamlReader.Parse("""
            <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <Grid Margin="2,1"><Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
                <Grid Name="Mark" Width="30" Height="30" Margin="0,0,12,0"><Border CornerRadius="10" Background="{DynamicResource ChromeHover}"/><Image Source="{Binding Icon}" Width="17" Height="17"/><Path Data="{Binding Glyph}" Stroke="{DynamicResource ChromeText}" StrokeThickness="1.4" StrokeStartLineCap="Round" StrokeEndLineCap="Round" StrokeLineJoin="Round" Width="15" Height="15" Stretch="Uniform"/></Grid>
                <StackPanel Grid.Column="1" VerticalAlignment="Center">
                <DockPanel><TextBlock DockPanel.Dock="Right" Text="{Binding Source}" Foreground="{DynamicResource ChromeSecondaryText}" FontSize="11" Margin="14,0,0,0" VerticalAlignment="Center"/><TextBlock Text="{Binding DisplayTitle}" FontWeight="SemiBold" TextTrimming="CharacterEllipsis"/></DockPanel>
                <TextBlock Text="{Binding DisplayDetail}" Foreground="{DynamicResource ChromeSecondaryText}" FontSize="11" Margin="0,3,0,0" TextTrimming="CharacterEllipsis"/>
                </StackPanel>
              </Grid>
              <DataTemplate.Triggers><MultiDataTrigger><MultiDataTrigger.Conditions><Condition Binding="{Binding Icon}" Value="{x:Null}"/><Condition Binding="{Binding Glyph}" Value="{x:Null}"/></MultiDataTrigger.Conditions><Setter TargetName="Mark" Property="Visibility" Value="Collapsed"/></MultiDataTrigger></DataTemplate.Triggers>
            </DataTemplate>
            """);
        results.MouseDoubleClick += async (_, _) => await RunSelectedAsync();
        if (!library)
        {
            preview = new Border { Width = 250, Margin = new Thickness(12, 0, 0, 0), Padding = new Thickness(16), CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1) };
            preview.SetResourceReference(Border.BorderBrushProperty, "ChromeDivider");
            DockPanel.SetDock(preview, Dock.Right); Body.Children.Add(preview);
            results.SelectionChanged += (_, _) => ShowPreview(results.SelectedItem as LocalSearchItem);
        }
        Body.Children.Add(results);
        query.TextChanged += (_, _) => { debounce.Stop(); debounce.Start(); };
        debounce.Tick += (_, _) => { debounce.Stop(); Refresh(); };
        PreviewKeyDown += async (_, e) =>
        {
            if (e.Key is Key.Down or Key.Up && (query.IsKeyboardFocusWithin || results.IsKeyboardFocusWithin))
            {
                results.SelectedIndex = Math.Clamp(results.SelectedIndex + (e.Key == Key.Down ? 1 : -1), 0, Math.Max(0, results.Items.Count - 1));
                if (results.SelectedItem is { } selected) results.ScrollIntoView(selected);
                e.Handled = true;
            }
            else if (e.Key == Key.Enter && (query.IsKeyboardFocusWithin || results.IsKeyboardFocusWithin)) { e.Handled = true; await RunSelectedAsync(); }
        };
        Loaded += (_, _) => { if (!authorized()) { Close(); return; } query.Focus(); };
        // Closing on focus loss prevents a normal library remaining visible while its owner switches to a private tab.
        Deactivated += (_, _) => { if (!running) CloseForOwnerChange(); };
        Closed += (_, _) => { retired = true; debounce.Stop(); entries = []; results.ItemsSource = null; };
    }
    private static TextBlock ChromeLabel(string text, bool heading = false)
    {
        var label = Label(text, heading); label.SetResourceReference(TextBlock.ForegroundProperty, heading ? "ChromeText" : "ChromeSecondaryText"); return label;
    }
    private static T DockTop<T>(T control) where T : UIElement { DockPanel.SetDock(control, Dock.Top); return control; }
    internal void SetEntries(IReadOnlyList<LocalSearchItem> values, string? notice = null)
    {
        if (retired) return;
        if (!authorized()) { Close(); return; }
        entries = values; Notice = notice; Refresh();
    }
#if DEBUG
    internal void ShowForPicture(string text, IReadOnlyList<LocalSearchItem> rows, int chosen) { query.Text = text; debounce.Stop(); results.ItemsSource = rows; results.SelectedIndex = chosen; status.Text = rows.Count + " results."; ShowPreview(rows[chosen]); }
#endif
    private Border? preview;
    /// <summary>Rows made from what is typed (ask AI, search the web, go to an address). They come first when typed text looks like one.</summary>
    internal Func<string, IReadOnlyList<LocalSearchItem>>? Suggest { get; set; }
    private static readonly string[] order = ["Open tab", "Command", "Settings", "Bookmark", "History"];

    private IReadOnlyList<LocalSearchItem> WithSuggestions(IReadOnlyList<LocalSearchItem> found, string text)
    {
        if (Suggest is null || string.IsNullOrWhiteSpace(text)) return found;
        var made = Suggest(text.Trim());
        return made.Where(item => item.UpdatedAt == DateTimeOffset.MaxValue).Concat(found).Concat(made.Where(item => item.UpdatedAt != DateTimeOffset.MaxValue)).ToArray();
    }

    private void ShowPreview(LocalSearchItem? item)
    {
        if (preview is null) return;
        if (item is null) { preview.Child = null; return; }
        var panel = new StackPanel();
        if (item.Picture?.Invoke() is ImageSource page)
            panel.Children.Add(new Border { Height = 126, CornerRadius = new CornerRadius(10), Background = new ImageBrush(page) { Stretch = Stretch.UniformToFill, AlignmentY = AlignmentY.Top }, Margin = new Thickness(0, 0, 0, 14) });
        else
        {
            var tile = new Border { Width = 64, Height = 64, CornerRadius = new CornerRadius(14), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 14) };
            tile.SetResourceReference(Border.BackgroundProperty, "ChromeHover");
            if (item.Icon is ImageSource icon) tile.Child = new Image { Source = icon, Width = 34, Height = 34 };
            else if (item.Glyph is Geometry glyph)
            {
                var path = new System.Windows.Shapes.Path { Data = glyph, Width = 28, Height = 28, Stretch = Stretch.Uniform, StrokeThickness = 1.6, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round };
                path.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "ChromeText"); tile.Child = path;
            }
            panel.Children.Add(tile);
        }
        var kind = ChromeLabel(item.Source); kind.FontSize = 11; kind.Margin = new Thickness(0, 0, 0, 4); panel.Children.Add(kind);
        var name = ChromeLabel(item.DisplayTitle, true); name.FontSize = 16; name.TextWrapping = TextWrapping.Wrap; name.MaxHeight = 88; name.TextTrimming = TextTrimming.CharacterEllipsis; name.Margin = new Thickness(0, 0, 0, 8); panel.Children.Add(name);
        var about = ChromeLabel(item.DisplayDetail); about.TextWrapping = TextWrapping.Wrap; about.MaxHeight = 130; about.TextTrimming = TextTrimming.CharacterEllipsis; panel.Children.Add(about);
        if (item.Keys.Length > 0)
        {
            var keys = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
            foreach (var key in item.Keys.Split('+'))
            {
                var cap = new Border { Padding = new Thickness(8, 3, 8, 4), CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1, 1, 1, 2), Margin = new Thickness(0, 0, 5, 0), Child = ChromeLabel(key, true) };
                ((TextBlock)cap.Child).FontSize = 12; ((TextBlock)cap.Child).Margin = new Thickness(0); cap.SetResourceReference(Border.BorderBrushProperty, "ChromeDivider"); keys.Children.Add(cap);
            }
            panel.Children.Add(keys);
        }
        preview.Child = panel;
    }

    private string? Notice { get; set; }
    internal void SetError(string message) { if (!retired) { status.Text = message; query.IsEnabled = false; } }
    private async void Refresh()
    {
        if (retired) return;
        if (!authorized()) { Close(); return; }
        var revision = ++refreshVersion;
        var snapshot = entries; var text = query.Text; var filter = source;
        var found = await Task.Run(() => LocalLibrarySearch.Find(snapshot, text, filter));
        if (preview is not null && text.Trim().Length == 0) found = found.OrderBy(item => Array.IndexOf(order, item.Source)).ToArray();
        found = WithSuggestions(found, text);
        if (retired || revision != refreshVersion) return;
        if (!authorized()) { Close(); return; }
        displayedQuery = text; displayedSource = filter;
        results.ItemsSource = found; results.SelectedIndex = found.Count > 0 ? 0 : -1;
        status.Text = (found.Count == 0 ? "No matches. Try another word or source." : $"{found.Count} result{(found.Count == 1 ? "" : "s")}" + (found.Count == LocalLibrarySearch.MaximumResults ? " · Refine your search for more." : ".")) +
            (Notice is null ? "" : "  " + Notice);
    }
    private async Task RunSelectedAsync()
    {
        if (running || retired) return;
        if (!authorized()) { Close(); return; }
        running = true;
        var text = query.Text; var filter = source;
        LocalSearchItem? item = results.SelectedItem as LocalSearchItem;
        if (displayedQuery != text || displayedSource != filter)
        {
            var snapshot = entries;
            var current = await Task.Run(() => LocalLibrarySearch.Find(snapshot, text, filter));
            item = WithSuggestions(current, text).FirstOrDefault();
        }
        if (retired || !authorized() || query.Text != text || source != filter || item is null)
        {
            running = false;
            if (!retired && !authorized()) Close();
            return;
        }
        Close();
        try { await execute(item); }
        catch (Exception error) { if (Owner is { IsVisible: true } owner) CorionMessageBox.Show(owner, error.Message, "Corion", MessageBoxButton.OK, MessageBoxImage.Information); }
    }
}


