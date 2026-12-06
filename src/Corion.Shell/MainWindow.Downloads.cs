using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Corion.Shell;

public partial class MainWindow
{
    private readonly string downloadWindowScope = Guid.NewGuid().ToString("N");
    private readonly Dictionary<DownloadIdentity, DownloadPanelRow> downloadRows = [];
    private Popup? downloadsPopup;
    private StackPanel? downloadRowsHost;
    private TextBlock? downloadsEmpty;
    private Button? clearFinishedDownloadsButton;
    private int downloadsRefreshPending;
    private DownloadRingVisual? downloadsRing;
    private TextBlock? downloadsStateBadge;
    private readonly HashSet<DownloadIdentity> downloadRingBatch = [];
    private readonly HashSet<DownloadIdentity> observedDownloadRecords = [];
    private bool downloadRingHadActive;
    private bool downloadRingInitialized;
    private DispatcherTimer? downloadCompletionTimer;

    private void InitializeDownloadsPanel()
    {
        var downloadIcon = new Grid { Width = 26, Height = 26, IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        downloadsRing = new DownloadRingVisual { Width = 26, Height = 26, Visibility = Visibility.Hidden };
        downloadIcon.Children.Add(downloadsRing);
        downloadIcon.Children.Add(DownloadRingVisual.CreateCenteredGlyph(
            (Geometry)FindResource("DownloadGlyph"), (Style)FindResource("Glyph")));
        downloadsStateBadge = new TextBlock { FontSize = 9, FontWeight = FontWeights.Bold,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, -3, -2), Visibility = Visibility.Collapsed };
        downloadsStateBadge.SetResourceReference(TextBlock.ForegroundProperty, "ChromeText");
        downloadIcon.Children.Add(downloadsStateBadge);
        DownloadsButton.Content = downloadIcon;
        var content = new Grid();
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var heading = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        heading.ColumnDefinitions.Add(new ColumnDefinition());
        heading.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var title = new TextBlock { Text = IsPrivateWindow ? "Private downloads" : "Downloads", FontSize = 18,
            FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, FontFamily = CorionStyledWindow.Display };
        title.SetResourceReference(TextBlock.ForegroundProperty, "ChromeText");
        if (UiOptions.CorionLetterHeaders)
        {
            var named = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            named.Children.Add(CorionLetters.Create(20, CorionLettersPicture()));
            title.Margin = new Thickness(10, 0, 0, 0);
            named.Children.Add(title);
            heading.Children.Add(named);
        }
        else heading.Children.Add(title);
        clearFinishedDownloadsButton = CreateDownloadButton("Clear finished", "Clear finished downloads");
        clearFinishedDownloadsButton.Click += (_, _) => services.Downloads.ClearFinished(downloadWindowScope, IsPrivateWindow);
        Grid.SetColumn(clearFinishedDownloadsButton, 1);
        heading.Children.Add(clearFinishedDownloadsButton);
        content.Children.Add(heading);
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var hunt = CreateDownloadHunt(); Grid.SetRow(hunt, 1); content.Children.Add(hunt);

        downloadRowsHost = new StackPanel();
        downloadsEmpty = new TextBlock { Text = "Files you download will be laid out here.", Margin = new Thickness(0, 10, 0, 14), TextAlignment = TextAlignment.Center, LineHeight = 20 };
        downloadsEmpty.SetResourceReference(TextBlock.ForegroundProperty, "ChromeSecondaryText");
        var body = new Grid();
        body.Children.Add(downloadRowsHost);
        body.Children.Add(downloadsEmpty);
        var scroll = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, MaxHeight = 420 };
        Grid.SetRow(scroll, 2);
        content.Children.Add(scroll);
        var surface = new Border { Child = content, Width = 440,
            Style = (Style)FindResource("FlyoutSurfaceStyle"), Resources = Resources };
        surface.SetResourceReference(Border.BackgroundProperty, "ChromePanel");
        surface.SetResourceReference(Border.BorderBrushProperty, "ChromeDivider");
        KeyboardNavigation.SetTabNavigation(surface, KeyboardNavigationMode.Cycle);
        downloadsPopup = new Popup { Child = surface, Placement = PlacementMode.Bottom, VerticalOffset = 2,
            StaysOpen = false, AllowsTransparency = true, Resources = Resources };
        downloadsPopup.Opened += ToolbarPopupOpened;
        downloadsPopup.Closed += ToolbarPopupClosed;
        downloadsPopup.PreviewKeyDown += ToolbarPopupKeyDown;
        services.Downloads.Changed += DownloadsChanged;
        settings.Changed += DownloadAppearanceChanged;
        SystemParameters.StaticPropertyChanged += DownloadMotionChanged;
        UpdateDownloadsButton();
    }

    private void DownloadAppearanceChanged() => DownloadsChanged();

    private void DownloadMotionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SystemParameters.ClientAreaAnimation) or nameof(SystemParameters.HighContrast))
            DownloadsChanged();
    }

    private Button CreateDownloadButton(string label, string accessibleName)
    {
        var button = new Button { Content = label, Style = (Style)FindResource("PanelPillButton"), Margin = new Thickness(0, 0, 0, 4),
            Width = double.NaN, MinWidth = 52, Height = 28, Padding = new Thickness(10, 2, 10, 2), FontSize = 12,
            FocusVisualStyle = (Style)FindResource("KeyboardFocusCue") };
        AutomationProperties.SetName(button, accessibleName);
        return button;
    }

    /// <summary>Opens (never toggles closed) the Downloads panel for a download-summary notification.</summary>
    internal void OpenNotificationDownloads()
    {
        if (closed) return;
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        if (downloadsPopup is { IsOpen: false }) ShowDownloads(DownloadsButton.IsVisible ? DownloadsButton : MenuButton, new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
    }

    private void ShowDownloads(object sender, RoutedEventArgs e)
    {
        if (closed || downloadsPopup is not { } popup) return;
        if (isFullscreen) ChangeFullscreen(false);
        var anchor = sender is FrameworkElement { IsVisible: true } element ? element :
            DownloadsButton.IsVisible ? DownloadsButton : MenuButton;
        popup.PlacementTarget = anchor;
        popup.HorizontalOffset = anchor.ActualWidth - 420;
        ToggleToolbarPopup(popup, anchor, RefreshDownloadsPanel);
        if (popup.IsOpen) QueueUi(() =>
        {
            if (popup.IsOpen) clearFinishedDownloadsButton?.Focus();
        });
        // Keyboard, menu and palette callers pass args with no routed event;
        // WPF throws if Handled is set on those.
        if (e.RoutedEvent is not null) e.Handled = true;
    }

    private void CloseDownloadsPopup()
    {
        if (downloadsPopup is not null) downloadsPopup.IsOpen = false;
    }

    private void DownloadsChanged()
    {
        if (closed || Interlocked.Exchange(ref downloadsRefreshPending, 1) != 0) return;
        QueueUi(() =>
        {
            Interlocked.Exchange(ref downloadsRefreshPending, 0);
            UpdateDownloadsButton();
            if (downloadsPopup?.IsOpen == true) RefreshDownloadsPanel();
        });
    }

    private void UpdateDownloadsButton()
    {
        var snapshot = services.Downloads.GetSnapshot(downloadWindowScope, IsPrivateWindow);
        var active = snapshot.Where(item => item.IsActive).ToArray();
        var newRecords = snapshot.Where(item => !observedDownloadRecords.Contains(item.Identity)).ToArray();
        var hadActive = downloadRingHadActive;
        if (!downloadRingHadActive && (active.Length > 0 || newRecords.Length > 0)) downloadRingBatch.Clear();
        downloadRingHadActive = active.Length > 0;
        foreach (var item in active) downloadRingBatch.Add(item.Identity);
        // A small transfer can finish before the coalesced UI update sees its
        // active state. Keep newly observed terminal records in that batch too.
        foreach (var item in newRecords) downloadRingBatch.Add(item.Identity);
        observedDownloadRecords.Clear();
        observedDownloadRecords.UnionWith(snapshot.Select(item => item.Identity));
        if (snapshot.Count == 0) downloadRingBatch.Clear();
        // Keep missing identities until the next batch. Clearing or trimming a
        // failed record must not turn the surviving complete record into a
        // falsely successful batch.
        var batch = snapshot.Where(item => downloadRingBatch.Contains(item.Identity)).ToArray();
        var allRecordsPresent = batch.Length == downloadRingBatch.Count;
        var interrupted = batch.Any(item => item.State == DownloadState.Interrupted);
        var cancelled = batch.Any(item => item.State == DownloadState.Cancelled);
        var known = allRecordsPresent && batch.All(item => item.TotalBytes > 0 || item.State == DownloadState.Complete);
        double fraction = 0;
        var animateProgress = false;
        string badge = string.Empty;
        var paused = active.Length > 0 && active.All(item => item.State == DownloadState.Paused);
        string description;
        if (active.Length > 0)
        {
            // Include completed members of this batch so one finishing transfer
            // does not make the remaining transfers appear to jump backwards.
            if (known)
            {
                var total = batch.Sum(item => (double)(item.TotalBytes > 0 ? item.TotalBytes : item.ReceivedBytes));
                fraction = total > 0 ? Math.Clamp(batch.Sum(item => item.State == DownloadState.Complete ?
                    (double)(item.TotalBytes > 0 ? item.TotalBytes : item.ReceivedBytes) : Math.Min(item.ReceivedBytes, item.TotalBytes)) / total, 0, .99) : 0;
                animateProgress = !paused;
            }
            // Unknown totals carry no percentage or animated guessed progress.
            badge = interrupted ? "!" : cancelled ? "×" : paused ? "Ⅱ" : known ? string.Empty : "?";
            description = $"{active.Length} download{(active.Length == 1 ? string.Empty : "s")} " +
                (paused ? "paused" : "in progress") + (known ? $" · {fraction:P0}" :
                    allRecordsPresent ? " · size unknown" : " · batch records cleared");
            if (!paused && active.Any(item => item.State == DownloadState.Paused)) description += " · includes paused downloads";
            if (interrupted) description += " · includes interrupted downloads";
            if (cancelled) description += " · includes cancelled downloads";
        }
        else if (batch.Length > 0)
        {
            if (allRecordsPresent && batch.All(item => item.State == DownloadState.Complete))
            {
                // Completion is shown briefly, then the idle toolbar returns to its plain glyph.
                fraction = 1;
                description = batch.Length == 1 ? "Download complete" : "Downloads complete";
            }
            else if (interrupted || cancelled)
            {
                if (known)
                {
                    var total = batch.Sum(item => (double)(item.TotalBytes > 0 ? item.TotalBytes : item.ReceivedBytes));
                    fraction = total > 0 ? Math.Clamp(batch.Sum(item => item.State == DownloadState.Complete ?
                        (double)(item.TotalBytes > 0 ? item.TotalBytes : item.ReceivedBytes) : Math.Min(item.ReceivedBytes, item.TotalBytes)) / total, 0, .99) : 0;
                }
                badge = interrupted ? "!" : "×";
                description = interrupted && cancelled ? "Downloads interrupted and cancelled" :
                    interrupted ? "Download interrupted" : "Download cancelled";
            }
            else description = "Downloads";
        }
        else description = "Downloads";

        var complete = batch.Length > 0 && allRecordsPresent && batch.All(item => item.State == DownloadState.Complete);
        var completedNow = complete && (hadActive || downloadRingInitialized &&
            newRecords.Any(item => item.State == DownloadState.Complete));
        downloadRingInitialized = true;
        if (active.Length > 0)
        {
            downloadCompletionTimer?.Stop();
            if (!hadActive) downloadsRing?.SetProgress(0,
                DownloadRingVisual.ColorBrush(settings.Current.DownloadRingColor), animate: false);
        }
        else if (completedNow)
        {
            ShowNotice(batch.Length == 1 ? "Downloaded " + batch[0].FileName : batch.Length + " downloads finished", NoticeDownloadGlyph);
            downloadCompletionTimer ??= CreateDownloadCompletionTimer();
            downloadCompletionTimer.Stop();
            downloadCompletionTimer.Start();
            animateProgress = hadActive;
        }
        else if (!complete) downloadCompletionTimer?.Stop();

        var showRing = active.Length > 0 || downloadCompletionTimer?.IsEnabled == true;
        if (downloadsRing is not null)
        {
            downloadsRing.SetProgress(showRing ? fraction : 0,
                DownloadRingVisual.ColorBrush(settings.Current.DownloadRingColor),
                showRing && MotionEnabled && animateProgress);
            downloadsRing.Visibility = showRing ? Visibility.Visible : Visibility.Hidden;
            downloadsRing.Opacity = paused ? .55 : 1;
        }
        if (downloadsStateBadge is not null)
        {
            downloadsStateBadge.Text = badge;
            downloadsStateBadge.Visibility = showRing && badge.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        DownloadsButton.ToolTip = UiText.T(description) + " (Ctrl+J)"; // QA COR-029
        AutomationProperties.SetName(DownloadsButton, UiText.T(description));
    }

    private DispatcherTimer CreateDownloadCompletionTimer()
    {
        // A stopped one-shot timer has no idle animation/render loop. Old completed
        // records and settings changes must not restart this completion signal.
        var timer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(900)
        };
        timer.Tick += HideCompletedDownloadRing;
        return timer;
    }

    private void HideCompletedDownloadRing(object? sender, EventArgs e)
    {
        downloadCompletionTimer?.Stop();
        if (downloadsRing is not null)
        {
            downloadsRing.BeginAnimation(DownloadRingVisual.ProgressProperty, null);
            downloadsRing.Visibility = Visibility.Hidden;
        }
        if (downloadsStateBadge is not null) downloadsStateBadge.Visibility = Visibility.Collapsed;
    }

    private void RefreshDownloadsPanel()
    {
        if (downloadRowsHost is null || downloadsEmpty is null || clearFinishedDownloadsButton is null) return;
        var snapshot = services.Downloads.GetSnapshot(downloadWindowScope, IsPrivateWindow);
        var retained = snapshot.Select(item => item.Identity).ToHashSet();
        foreach (var key in downloadRows.Keys.Where(key => !retained.Contains(key)).ToArray())
        {
            downloadRowsHost.Children.Remove(downloadRows[key].Surface);
            downloadRows.Remove(key);
        }
        for (var index = 0; index < snapshot.Count; index++)
        {
            var item = snapshot[index];
            if (!downloadRows.TryGetValue(item.Identity, out var row))
            {
                row = new DownloadPanelRow(this, item);
                downloadRows.Add(item.Identity, row);
                downloadRowsHost.Children.Insert(index, row.Surface);
            }
            row.Update(item);
        }
        downloadsEmpty.Visibility = snapshot.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateDownloadHunt(snapshot);
        clearFinishedDownloadsButton.IsEnabled = snapshot.Any(item => !item.IsActive);
    }

    private void OpenDownload(DownloadSnapshot item, bool folder)
    {
        CloseAllPopups();
        try
        {
            if (!Path.IsPathFullyQualified(item.FullPath)) throw new FileNotFoundException();
            if (folder)
            {
                var directory = Path.GetDirectoryName(item.FullPath);
                if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory)) throw new DirectoryNotFoundException();
                if (File.Exists(item.FullPath))
                {
                    var start = new ProcessStartInfo("explorer.exe") { UseShellExecute = true };
                    start.ArgumentList.Add("/select,");
                    start.ArgumentList.Add(item.FullPath);
                    Process.Start(start);
                }
                else Process.Start(new ProcessStartInfo(directory) { UseShellExecute = true });
            }
            else
            {
                if (item.State != DownloadState.Complete || !File.Exists(item.FullPath)) throw new FileNotFoundException();
                Process.Start(new ProcessStartInfo(item.FullPath) { UseShellExecute = true });
            }
        }
        catch (Exception error) when (error is Win32Exception or IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            CorionMessageBox.Show(this, folder ? "The download folder could not be opened." :
                "The downloaded file could not be opened. It may have been moved or deleted.", "Corion downloads",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void DisposeDownloadsPanel()
    {
        services.Downloads.Changed -= DownloadsChanged;
        settings.Changed -= DownloadAppearanceChanged;
        SystemParameters.StaticPropertyChanged -= DownloadMotionChanged;
        if (downloadCompletionTimer is not null)
        {
            downloadCompletionTimer.Stop();
            downloadCompletionTimer.Tick -= HideCompletedDownloadRing;
            downloadCompletionTimer = null;
        }
        downloadsRing?.BeginAnimation(DownloadRingVisual.ProgressProperty, null);
        CloseDownloadsPopup();
        if (downloadsPopup is { } popup)
        {
            popup.Opened -= ToolbarPopupOpened;
            popup.Closed -= ToolbarPopupClosed;
            popup.PreviewKeyDown -= ToolbarPopupKeyDown;
            popup.Child = null;
        }
        downloadRows.Clear();
        downloadRingBatch.Clear();
        observedDownloadRecords.Clear();
        downloadRowsHost?.Children.Clear();
        downloadRowsHost = null;
        downloadsPopup = null;
        services.Downloads.ForgetPrivateScope(downloadWindowScope);
    }

    private static string DownloadSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return (bytes / 1024d).ToString("0.#", CultureInfo.CurrentCulture) + " KB";
        if (bytes < 1024L * 1024 * 1024) return (bytes / (1024d * 1024)).ToString("0.#", CultureInfo.CurrentCulture) + " MB";
        return (bytes / (1024d * 1024 * 1024)).ToString("0.#", CultureInfo.CurrentCulture) + " GB";
    }

    private static string DownloadRemaining(TimeSpan remaining)
    {
        if (remaining.TotalDays >= 1) return $"{Math.Ceiling(remaining.TotalDays):0} days remaining";
        if (remaining.TotalHours >= 1) return $"{(int)remaining.TotalHours}h {remaining.Minutes}m remaining";
        if (remaining.TotalMinutes >= 1) return $"{(int)remaining.TotalMinutes}m {remaining.Seconds}s remaining";
        return $"{Math.Max(1, (int)Math.Ceiling(remaining.TotalSeconds))}s remaining";
    }

}

/// <summary>A finite, byte-driven arc; an unknown total never produces a guessed fraction.</summary>
internal sealed class DownloadRingVisual : FrameworkElement
{
    internal static readonly DependencyProperty ProgressProperty = DependencyProperty.Register(
        nameof(Progress), typeof(double), typeof(DownloadRingVisual),
        new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));

    private Brush progressBrush = ColorBrush("#E53935");
    private static readonly Brush TrackBrush = ColorBrush("#646464");
    internal double Progress => (double)GetValue(ProgressProperty);

    internal static System.Windows.Shapes.Path CreateCenteredGlyph(Geometry geometry, Style style)
    {
        // Uniform stretch normalizes the path bounds against the top-left of its
        // box. Retain the native coordinates and center those bounds explicitly
        // so the glyph and the 26-DIP ring share the same center.
        var bounds = geometry.Bounds;
        return new System.Windows.Shapes.Path
        {
            Data = geometry, Style = style, Width = 16, Height = 16, Stretch = Stretch.None,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            RenderTransform = new TranslateTransform(8 - bounds.X - bounds.Width / 2,
                8 - bounds.Y - bounds.Height / 2)
        };
    }

    internal static Brush ColorBrush(string color)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        brush.Freeze();
        return brush;
    }

    internal void SetProgress(double value, Brush brush, bool animate)
    {
        value = Math.Clamp(value, 0, 1);
        var previous = Progress;
        progressBrush = brush;
        BeginAnimation(ProgressProperty, null);
        SetValue(ProgressProperty, value);
        InvalidateVisual();
        if (animate && Math.Abs(previous - value) > .001)
            BeginAnimation(ProgressProperty, new DoubleAnimation(previous, value, TimeSpan.FromMilliseconds(140))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop
            });
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        var radius = Math.Max(0, Math.Min(ActualWidth, ActualHeight) / 2 - 1.25);
        drawingContext.DrawEllipse(null, new Pen(TrackBrush, 2), center, radius, radius);
        var fraction = Math.Clamp(Progress, 0, 1);
        if (fraction <= 0 || radius <= 0) return;
        var pen = new Pen(progressBrush, 2);
        if (fraction >= 1)
        {
            drawingContext.DrawEllipse(null, pen, center, radius, radius);
            return;
        }
        var angle = fraction * Math.PI * 2;
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            context.BeginFigure(new Point(center.X, center.Y - radius), false, false);
            context.ArcTo(new Point(center.X + Math.Sin(angle) * radius, center.Y - Math.Cos(angle) * radius),
                new Size(radius, radius), 0, fraction > .5, SweepDirection.Clockwise, true, false);
        }
        geometry.Freeze();
        drawingContext.DrawGeometry(null, pen, geometry);
    }
}
