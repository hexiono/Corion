using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;

namespace Corion.Shell;

internal sealed class PerformancePanelWindow : NativeBookmarkWindow
{
    private readonly PerformanceSampler sampler = new();
    private readonly ObservableCollection<PerformanceProcessRow> processes = [];
    private readonly Func<IReadOnlyList<PerformanceTabRow>> readTabs;
    private readonly DataGrid table;
    private readonly ListBox tabList;
    private readonly TextBlock summary, status, tabSummary;
    private CancellationTokenSource? pollingLifetime;
    private bool retired;

    internal PerformancePanelWindow(Window owner, Func<IReadOnlyList<PerformanceTabRow>> readTabs, Action? openPerformanceSettings = null)
        : base(owner, "Corion · Browser health")
    {
        this.readTabs = readTabs;
        Width = 800; Height = 620; MinWidth = 600; MinHeight = 360;
        ResizeMode = ResizeMode.CanResize; // every edge resizes; no dotted grip in the round corner
        var layout = new Grid { Margin = new Thickness(18) };
        layout.RowDefinitions.Add(new() { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new() { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new() { Height = GridLength.Auto });
        var heading = new StackPanel();
        var title = Label("Browser health"); title.FontSize = 21; title.FontWeight = FontWeights.SemiBold;
        heading.Children.Add(title);
        heading.Children.Add(Label("This browser process and its Chromium subprocesses. Windows hosted by this process share these resources.", true));
        summary = Label("CPU: Sampling   ·   Total private allocation: Sampling"); heading.Children.Add(summary);
        tabSummary = Label(BrowserHealthSummary.From(readTabs()).Description); heading.Children.Add(tabSummary);
        heading.Children.Add(Label("Tab states are shown separately: shared Chromium processes prevent reliable per-tab CPU or memory totals.", true));
        layout.Children.Add(heading);
        table = new DataGrid
        {
            ItemsSource = processes, AutoGenerateColumns = false, IsReadOnly = true,
            CanUserAddRows = false, CanUserDeleteRows = false, CanUserReorderColumns = false,
            HeadersVisibility = DataGridHeadersVisibility.Column, GridLinesVisibility = DataGridGridLinesVisibility.None, MinRowHeight = 30,
            BorderThickness = new Thickness(0), RowHeaderWidth = 0, MinHeight = 120,
            SelectionMode = DataGridSelectionMode.Single, SelectionUnit = DataGridSelectionUnit.FullRow,
            EnableRowVirtualization = true, EnableColumnVirtualization = true
        };
        table.Background = Brushes.Transparent;
        table.SetResourceReference(Control.ForegroundProperty, "ChromeText");
        table.SetResourceReference(Control.BorderBrushProperty, "ChromeDivider");
        table.Resources[typeof(DataGridColumnHeader)] = HeaderStyle();
        table.RowStyle = RowStyle();
        table.CellStyle = CellStyle();
        table.Columns.Add(Column("Process", nameof(PerformanceProcessRow.ProcessLabel), nameof(PerformanceProcessRow.ProcessLabel), 2.5));
        table.Columns.Add(Column("PID", nameof(PerformanceProcessRow.ProcessId), nameof(PerformanceProcessRow.ProcessId), 0.7));
        table.Columns.Add(Column("CPU (%)", nameof(PerformanceProcessRow.CpuText), nameof(PerformanceProcessRow.CpuPercent), 1));
        table.Columns.Add(Column("Memory (working set)", nameof(PerformanceProcessRow.WorkingSetText), nameof(PerformanceProcessRow.WorkingSetBytes), 1.7));
        table.Columns.Add(Column("Private allocation", nameof(PerformanceProcessRow.PrivateBytesText), nameof(PerformanceProcessRow.PrivateBytes), 1.5));
        AutomationProperties.SetName(table, "Measured process CPU and memory. Click a column header to sort.");
        var tableCard = new Border { Child = table, CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(1), Padding = new Thickness(8), Margin = new Thickness(0, 8, 0, 8) };
        tableCard.SetResourceReference(Border.BackgroundProperty, "ChromeInput"); tableCard.SetResourceReference(Border.BorderBrushProperty, "ChromeDivider");
        Grid.SetRow(tableCard, 1); layout.Children.Add(tableCard);
        tabList = ThemedList("Tabs in this window and their lifecycle states");
        tabList.DisplayMemberPath = nameof(PerformanceTabRow.Description); tabList.MaxHeight = 130;
        var tabs = new Expander { Header = "Tabs in this window · lifecycle only", Content = tabList, Margin = new Thickness(0, 2, 0, 8) };
        tabs.SetResourceReference(Control.ForegroundProperty, "ChromeText");
        Grid.SetRow(tabs, 2); layout.Children.Add(tabs);
        var footer = new StackPanel();
        footer.Children.Add(Label("Working sets can share pages; their sum is not unique physical RAM. CPU is a share of this machine.", true));
        footer.Children.Add(Label("Sleeping releases eligible inactive tabs. Pinned, playing and otherwise protected tabs keep their safety rules.", true));
        if (openPerformanceSettings is not null)
        {
            var settings = new Button { Content = "Performance settings", Margin = new Thickness(0, 3, 0, 8), Padding = new Thickness(10, 6, 10, 6), HorizontalAlignment = HorizontalAlignment.Left };
            settings.SetResourceReference(Control.StyleProperty, "BookmarkDialogButton");
            AutomationProperties.SetName(settings, "Open performance and sleeping tab settings");
            settings.Click += (_, _) => { Close(); openPerformanceSettings(); };
            footer.Children.Add(settings);
        }
        status = Label("Sampling once per second…", true); status.FontSize = 11; footer.Children.Add(status);
        AutomationProperties.SetName(status, "Browser health sampling status");
        AutomationProperties.SetName(tabSummary, "Current window tab health summary");
        Grid.SetRow(footer, 3); layout.Children.Add(footer);
        Content = layout;
        NativeToolAccessibility.Attach(this, layout);
        Loaded += (_, _) => UpdatePolling();
        IsVisibleChanged += (_, _) => UpdatePolling();
        StateChanged += (_, _) => UpdatePolling();
        owner.StateChanged += OwnerStateChanged;
        owner.IsVisibleChanged += OwnerVisibilityChanged;
        Closed += (_, _) =>
        {
            retired = true; pollingLifetime?.Cancel();
            owner.StateChanged -= OwnerStateChanged; owner.IsVisibleChanged -= OwnerVisibilityChanged;
            processes.Clear(); tabList.ItemsSource = null; summary.Text = status.Text = tabSummary.Text = string.Empty;
        };
    }

    private void OwnerStateChanged(object? sender, EventArgs e) => UpdatePolling();
    private void OwnerVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e) => UpdatePolling();
    private bool CanPoll => !retired && IsVisible && WindowState != WindowState.Minimized &&
        Owner is { IsVisible: true, WindowState: not WindowState.Minimized };

    private void UpdatePolling()
    {
        if (!CanPoll)
        {
            pollingLifetime?.Cancel();
            if (!retired) status.Text = "Sampling paused while this panel is hidden or minimized.";
            return;
        }
        if (pollingLifetime is not null) return;
        sampler.BeginSession();
        summary.Text = "CPU: Sampling   ·   Total private allocation: Sampling";
        status.Text = "Sampling once per second…";
        pollingLifetime = new CancellationTokenSource();
        _ = PollAsync(pollingLifetime);
    }

    private async Task PollAsync(CancellationTokenSource lifetime)
    {
        try
        {
            while (!lifetime.IsCancellationRequested && CanPoll)
            {
                try
                {
                    var snapshot = await sampler.SampleAsync(lifetime.Token);
                    if (!lifetime.IsCancellationRequested && CanPoll && snapshot is not null) Apply(snapshot);
                }
                catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { break; }
                catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    if (CanPoll) { processes.Clear(); summary.Text = "Process measurements unavailable"; status.Text = "A process exited or could not be read. Sampling will retry."; }
                }
                await Task.Delay(TimeSpan.FromSeconds(1), lifetime.Token);
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(pollingLifetime, lifetime)) pollingLifetime = null;
            lifetime.Dispose();
            // A hide/show may happen before a canceled background read finishes.
            if (CanPoll) UpdatePolling();
        }
    }

    private void Apply(PerformanceSnapshot snapshot)
    {
        var selected = (table.SelectedItem as PerformanceProcessRow)?.Identity;
        // Keep the same view so the user's numeric sort survives every sample.
        // DataGrid inspects currency during collection changes, so a deferred
        // refresh cannot surround Clear/Add notifications here.
        processes.Clear(); foreach (var row in snapshot.Processes) processes.Add(row);
        if (selected is { } identity) table.SelectedItem = processes.FirstOrDefault(row => row.Identity == identity);
        var cpu = snapshot.TotalCpuPercent is { } total ? total.ToString("F1") + " %" : snapshot.Partial || snapshot.Processes.Any(row => !row.Available) ? "Unavailable" : "Sampling";
        summary.Text = "CPU: " + cpu + "   ·   Total private allocation: " + PerformanceProcessRow.FormatBytes(snapshot.TotalPrivateBytes);
        status.Text = snapshot.Partial ? "Some processes exited or were inaccessible. Available rows are measured once per second." : "Updated once per second · measurements stay in memory.";
        var tabs = readTabs();
        tabList.ItemsSource = tabs;
        tabSummary.Text = BrowserHealthSummary.From(tabs).Description;
    }

    private static DataGridTextColumn Column(string title, string display, string sort, double width) => new()
    {
        Header = title, Binding = new Binding(display), SortMemberPath = sort,
        Width = new DataGridLength(width, DataGridLengthUnitType.Star), CanUserSort = true, ElementStyle = CellTextStyle()
    };
    private static Style CellTextStyle()
    {
        var style = new Style(typeof(TextBlock));
        style.Setters.Add(new Setter(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center));
        style.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(8, 0, 8, 0)));
        return style;
    }
    private static Style HeaderStyle()
    {
        var style = new Style(typeof(DataGridColumnHeader));
        style.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
        style.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension("ChromeText")));
        style.Setters.Add(new Setter(Control.BorderBrushProperty, new DynamicResourceExtension("ChromeDivider")));
        style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0, 0, 0, 1)));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(8, 9, 8, 9)));
        style.Setters.Add(new Setter(Control.FontWeightProperty, FontWeights.SemiBold));
        return style;
    }
    private static Style RowStyle()
    {
        var style = new Style(typeof(DataGridRow));
        style.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
        style.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension("ChromeText")));
        var selected = new Trigger { Property = DataGridRow.IsSelectedProperty, Value = true };
        selected.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension(SystemColors.HighlightBrushKey)));
        selected.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension(SystemColors.HighlightTextBrushKey)));
        style.Triggers.Add(selected);
        return style;
    }
    private static Style CellStyle()
    {
        var style = new Style(typeof(DataGridCell));
        style.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
        style.Setters.Add(new Setter(Control.ForegroundProperty, new Binding(nameof(Control.Foreground)) { RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(DataGridRow), 1) }));
        style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(8, 7, 8, 7)));
        var focused = new Trigger { Property = UIElement.IsKeyboardFocusWithinProperty, Value = true };
        focused.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(2)));
        focused.Setters.Add(new Setter(Control.BorderBrushProperty, new DynamicResourceExtension(SystemColors.HighlightTextBrushKey)));
        style.Triggers.Add(focused);
        return style;
    }
}
