using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Path = System.Windows.Shapes.Path;

namespace Corion.Shell;

/// <summary>
/// "Corion closed unexpectedly" / "Recover previous session" in the installer's frame (CorionStyledWindow):
/// cave painting behind the veil, a big heading, a glass card with what was saved, a thin progress line,
/// and white primary / outline buttons. Same behaviour and contract as the old plain window.
/// </summary>
internal sealed class RecoveryWindow : CorionStyledWindow
{
    private readonly RecoveryCoordinator coordinator;
    private readonly MainWindow browserWindow;
    private readonly bool startup;
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, FontSize = 13.5, Foreground = Ink, Margin = new Thickness(0, 0, 0, 10) };
    private readonly Border progressTrack = new() { Height = 3, CornerRadius = new CornerRadius(1.5), Background = Frozen("#1FFFFFFF"), Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 14) };
    private readonly Border progressFill = new() { Height = 3, CornerRadius = new CornerRadius(1.5), Background = Frozen("#F5F5F5"), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
    private readonly TextBlock details = new() { TextWrapping = TextWrapping.Wrap, FontSize = 13, Foreground = Muted, LineHeight = 20 };
    private readonly Button restore, fresh, cancel, discard;
    private CancellationTokenSource? cancellation;
    private bool busy, decisionTaken, retry, confirmDiscard;
    private bool canRetry = true;
    private double progressValue;

    internal RecoveryWindow(RecoveryCoordinator coordinator, MainWindow browserWindow, bool startup)
        : base(browserWindow, "Recover previous session", 640, 500)
    {
        this.coordinator = coordinator; this.browserWindow = browserWindow; this.startup = startup;
        ShowInTaskbar = startup;
        SetVeil(1);
        restore = Primary("Restore tabs", () => _ = RestoreAsync());
        fresh = Secondary("Start fresh", StartFresh);
        cancel = Secondary("Stop", () => { cancellation?.Cancel(); status.Text = "Stopping the pending queue…"; });
        discard = Link("Discard backup", Discard);

        var layout = new Grid { Margin = new Thickness(44, 8, 40, 30) };
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var previous = coordinator.ReadPending();
        var head = new StackPanel { Margin = new Thickness(0, 0, 0, 22) };
        head.Children.Add(Mark());
        head.Children.Add(Heading(startup ? "Corion closed unexpectedly" : "Recover previous session", 30));
        var sub = Body(startup ? "Your tabs were saved. Pick up where you left off, or start clean." : "Bring back the tabs from your last session.", Muted, 14.5);
        sub.Margin = new Thickness(0, 6, 0, 0);
        head.Children.Add(sub);
        layout.Children.Add(head);

        var body = new StackPanel();
        body.Children.Add(SavedCard(previous));
        body.Children.Add(status);
        progressTrack.Child = progressFill;
        progressTrack.SizeChanged += (_, _) => PaintProgress(false);
        body.Children.Add(progressTrack);
        details.Text = "Restore reopens links and layout with your current sign-ins. Tabs you don't look at stay asleep until you pick them.\n" +
            "Start fresh keeps this backup under Study sessions → Recover previous session until a clean session replaces it." +
            (previous?.Warnings is { Count: > 0 } warnings ? "\n\n" + string.Join("\n", warnings) : "");
        body.Children.Add(new ScrollViewer { Content = details, MaxHeight = 120, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Padding = new Thickness(0, 0, 10, 0) });
        Grid.SetRow(body, 1);
        layout.Children.Add(body);

        var actions = new DockPanel { Margin = new Thickness(0, 20, 0, 0), LastChildFill = false };
        discard.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(discard, Dock.Left);
        actions.Children.Add(discard);
        var right = new StackPanel { Orientation = Orientation.Horizontal };
        DockPanel.SetDock(right, Dock.Right);
        cancel.Margin = new Thickness(0, 0, 12, 0);
        fresh.Margin = new Thickness(0, 0, 12, 0);
        right.Children.Add(cancel); right.Children.Add(fresh); right.Children.Add(restore);
        actions.Children.Add(right);
        Grid.SetRow(actions, 2);
        layout.Children.Add(actions);

        Show(layout);
        Stagger(head, 80, 70);
        Stagger(body, 220, 60);
        NativeToolAccessibility.Attach(this, layout);
        status.Text = coordinator.LastError ?? "Choose how to continue.";
        cancel.Visibility = Visibility.Collapsed;
        restore.IsDefault = true;
        coordinator.ProgressChanged += OnProgress;
        Closed += (_, _) => { coordinator.ProgressChanged -= OnProgress; cancellation?.Cancel(); cancellation?.Dispose(); };
        Loaded += (_, _) => restore.Focus();
#if DEBUG
        // Off-screen test runs (CORION_RENDER_TO) can't press a button, and this startup choice blocks closing Corion.
        // They take Start fresh, which keeps the backup (3 Dec 2026). Never in release builds.
        if (startup && Environment.GetEnvironmentVariable("CORION_RENDER_TO") is { Length: > 0 })
            Loaded += (_, _) => Dispatcher.BeginInvoke(StartFresh);
#endif
    }

    protected override bool CanEscape => !busy && !(startup && !decisionTaken);

    /// <summary>A small round badge with a curved "restore" arrow above the heading.</summary>
    private static FrameworkElement Mark()
    {
        var badge = new Grid { Width = 44, Height = 44, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 16) };
        badge.Children.Add(new System.Windows.Shapes.Ellipse { Fill = Frozen("#14FFFFFF"), Stroke = Frozen("#2EFFFFFF"), StrokeThickness = 1 });
        badge.Children.Add(new Path
        {
            Data = Geometry.Parse("M5,7 A9,9 0 1 1 3,16 M3,3 L3,9 L9,9 M12,7 L12,12 L16,15"),
            Stroke = Ink, StrokeThickness = 1.7, Width = 20, Height = 20, Stretch = Stretch.Uniform,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
        });
        return badge;
    }

    /// <summary>Glass card: profile, tab/window count and when it was saved.</summary>
    private static Border SavedCard(RecoveryGeneration? previous)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.2, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.2, GridUnitType.Star) });
        void Cell(int column, string label, string value)
        {
            var cell = new StackPanel { Margin = new Thickness(column == 0 ? 0 : 18, 0, 0, 0) };
            cell.Children.Add(new TextBlock { Text = label, FontSize = 11.5, Foreground = Faint, Margin = new Thickness(0, 0, 0, 4) });
            cell.Children.Add(new TextBlock { Text = value, FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Ink, TextTrimming = TextTrimming.CharacterEllipsis });
            Grid.SetColumn(cell, column);
            grid.Children.Add(cell);
        }
        if (previous is null)
        {
            var none = Body("No previous session is available.", Muted, 13.5);
            Grid.SetColumnSpan(none, 3);
            grid.Children.Add(none);
        }
        else
        {
            Cell(0, "Profile", ProfilePaths.CurrentDisplayName);
            Cell(1, previous.TabCount == 1 ? "Tab" : "Tabs", previous.TabCount + (previous.Windows.Count == 1 ? " in 1 window" : $" in {previous.Windows.Count} windows"));
            Cell(2, "Saved", previous.Timestamp.ToLocalTime().ToString("g"));
        }
        return new Border
        {
            Child = grid, Padding = new Thickness(20, 16, 20, 16), Margin = new Thickness(0, 0, 0, 18),
            CornerRadius = new CornerRadius(14), Background = Card, BorderBrush = Hairline, BorderThickness = new Thickness(1),
        };
    }

    private void PaintProgress(bool animate)
    {
        var target = Math.Max(0, progressTrack.ActualWidth) * Math.Clamp(progressValue, 0, 100) / 100.0;
        if (animate && Motion)
            progressFill.BeginAnimation(WidthProperty, new DoubleAnimation(target, TimeSpan.FromMilliseconds(240)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        else { progressFill.BeginAnimation(WidthProperty, null); progressFill.Width = target; }
    }

    private void SetProgress(double value, bool animate = true) { progressValue = value; PaintProgress(animate); }

    private async Task RestoreAsync()
    {
        if (busy) return;
        busy = true; cancellation = new CancellationTokenSource();
        restore.IsEnabled = fresh.IsEnabled = discard.IsEnabled = false;
        cancel.Visibility = Visibility.Visible; progressTrack.Visibility = Visibility.Visible; SetProgress(0, false);
        status.Text = retry ? "Retrying unsuccessful entries…" : "Preparing saved tabs…";
        try
        {
            var result = await coordinator.RestoreAsync(cancellation.Token);
            decisionTaken = true;
            browserWindow.EnsureRecoveryStartTab();
            if (result.IsComplete && coordinator.ReadPending() is null)
            { busy = false; Close(); return; }
            retry = true;
            canRetry = result.FailedEntryIds.Count > 0 || result.CancelledEntryIds.Count > 0 || result.SaveError is not null;
            restore.Content = "Retry failed tabs";
            status.Text = $"Opened {result.RestoredCount} tabs. {result.FailedEntryIds.Count} failed, " +
                $"{result.SkippedEntryIds.Count} incompatible and {result.CancelledEntryIds.Count} cancelled.";
            details.Text = string.Join("\n\n", result.Issues.Select(issue => issue.Message).Distinct().Take(20));
            if (result.SaveError is not null) details.Text += "\n\n" + result.SaveError;
            details.Text += "\n\nThe protected backup remains available. Retry keeps tabs already opened by this operation.";
        }
        catch (Exception error) when (SessionSnapshotStore.IsStorageError(error) || error is InvalidOperationException)
        { status.Text = "Recovery could not finish. The backup is retained."; details.Text = error.Message; retry = true; canRetry = true; restore.Content = "Retry"; }
        finally
        {
            busy = false; restore.IsEnabled = canRetry; fresh.IsEnabled = discard.IsEnabled = true;
            cancel.Visibility = Visibility.Collapsed;
            cancellation?.Dispose(); cancellation = null;
        }
    }

    private void StartFresh()
    {
        try
        {
            coordinator.StartFresh(); browserWindow.EnsureRecoveryStartTab();
            ((App)Application.Current).SaveBrowserSession(browserWindow, requireSuccess: true);
            decisionTaken = true; Close();
        }
        catch (Exception error) when (SessionSnapshotStore.IsStorageError(error) || error is InvalidOperationException)
        { status.Text = "Start fresh could not be saved. The backup is retained."; details.Text = error.Message; }
    }

    /// <summary>First click asks (inside the window, no system message box); the second click discards.</summary>
    private void Discard()
    {
        if (busy) return;
        if (!confirmDiscard)
        {
            confirmDiscard = true;
            status.Text = $"Discard the saved tabs for {ProfilePaths.CurrentDisplayName}? Their links and layout will be removed; current tabs and sign-ins stay.";
            if (discard.Content is TextBlock label) label.Text = "Yes, discard backup";
            AutomationProperties.SetName(discard, "Yes, discard backup");
            return;
        }
        try
        {
            coordinator.DiscardPreviousSession(); browserWindow.EnsureRecoveryStartTab();
            ((App)Application.Current).SaveBrowserSession(browserWindow, requireSuccess: true);
            decisionTaken = true; Close();
        }
        catch (Exception error) when (SessionSnapshotStore.IsStorageError(error) || error is InvalidOperationException)
        { status.Text = "The backup could not be discarded completely."; details.Text = error.Message; }
    }

    private void OnProgress(RecoveryProgress value)
    {
        if (!busy) return;
        SetProgress(value.Total == 0 ? 100 : 100.0 * value.Completed / value.Total);
        status.Text = value.Message;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (busy) { cancellation?.Cancel(); e.Cancel = true; status.Text = "Stopping the pending queue…"; }
        else if (startup && !decisionTaken) { e.Cancel = true; status.Text = "Choose Restore tabs or Start fresh to continue."; }
        base.OnClosing(e);
    }
}
