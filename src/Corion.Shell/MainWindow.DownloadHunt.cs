using CefSharp;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Path = System.Windows.Shapes.Path;

namespace Corion.Shell;

/// <summary>Downloads as a hunt: the file is the catch, and he carries it home as it loads.</summary>
public partial class MainWindow
{
    private CaveStage? downloadHunt;
    private TextBlock? downloadHuntLine;
    private IReadOnlyList<DownloadSnapshot> downloadHuntItems = [];
    private long downloadCheerUntil;

    private FrameworkElement CreateDownloadHunt()
    {
        downloadHunt = new CaveStage(404, 112, 98, DrawDownloadHunt) { ManScale = .5 };
        downloadHuntLine = new TextBlock { FontSize = 12, Foreground = CaveStage.Cream, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 9, 13, 0), FontWeight = FontWeights.SemiBold };
        var wall = new Border { CornerRadius = new CornerRadius(12), Background = downloadHunt.Background, Height = 112, Margin = new Thickness(0, 0, 0, 10) };
        CaveStage.RoundCorners(wall);
        downloadHunt.Background = null;
        var layers = new Grid(); layers.Children.Add(downloadHunt); layers.Children.Add(downloadHuntLine); wall.Child = layers;
        return wall;
    }

    private void UpdateDownloadHunt(IReadOnlyList<DownloadSnapshot> items)
    {
        if (downloadHunt is null || downloadHuntLine is null) return;
        var was = downloadHuntItems.Where(item => item.IsActive).Select(item => item.Identity).ToHashSet();
        if (items.Any(item => item.State == DownloadState.Complete && was.Contains(item.Identity))) downloadCheerUntil = Environment.TickCount64 + 4000;
        downloadHuntItems = items;
        var active = items.Where(item => item.IsActive).ToArray(); var latest = items.FirstOrDefault();
        downloadHuntLine.Text = active.Length > 1 ? $"Dragging {active.Length} catches home"
            : active.Length == 1 ? active[0].State switch { DownloadState.Paused => "Resting", DownloadState.ChoosingLocation => "Where should it go?", _ => "Dragging it home" }
            : latest is null ? "Nothing hunted yet"
            : latest.State == DownloadState.Complete ? "Home with the catch"
            : latest.State == DownloadState.Cancelled ? "Let it go" : "Dropped it";
        downloadHunt.Moving = active.Any(item => item.State == DownloadState.Downloading) || Environment.TickCount64 < downloadCheerUntil || latest is { State: DownloadState.Complete };
        downloadHunt.Redraw();
    }

    private void DrawDownloadHunt(CaveStage stage)
    {
        var width = stage.Width; var home = width - 54;
        // The floor and, at the far end, the fire he is walking to.
        stage.Children.Add(new Path { Data = Geometry.Parse($"M0,{stage.Ground} C80,{stage.Ground - 3} 200,{stage.Ground + 3} {width},{stage.Ground} L{width},{stage.Height} L0,{stage.Height} Z"), Fill = CaveStage.Dark });
        var active = downloadHuntItems.Where(item => item.IsActive).ToArray();
        var item = active.FirstOrDefault(entry => entry.State == DownloadState.Downloading) ?? active.FirstOrDefault() ?? downloadHuntItems.FirstOrDefault();
        var caught = downloadHuntItems.Count(entry => entry.State == DownloadState.Complete);
        stage.Fire(home, .5, active.Length > 0 || caught > 0 ? .75 : .25);
        for (var k = 0; k < Math.Min(caught, 4); k++) Catch(stage, downloadHuntItems.Where(entry => entry.State == DownloadState.Complete).ElementAt(k).FileName, home - 46 - k * 22, 18);
        if (item is null) { stage.Man(CavePoses.Look(stage.Two % 16 < 8), 70); return; }
        var fraction = item.TotalBytes > 0 ? Math.Clamp((double)item.ReceivedBytes / item.TotalBytes, 0, 1) : .5;
        var start = 60.0; var end = home - 60 - Math.Min(caught, 4) * 22;
        var x = start + (end - start) * fraction;
        switch (item.State)
        {
            case DownloadState.Downloading:
                var step = CavePoses.Carry();
                for (var k = 1; k <= 5; k++) stage.Children.Add(new Path { Data = Geometry.Parse($"M{x - 26 - k * 15},{stage.Ground + 5} l7,0"), Stroke = CaveStage.Ochre, StrokeThickness = 1.6, Opacity = .75 - k * .13 });
                stage.Man(step[stage.Two % step.Length], x);
                Catch(stage, item.FileName, x - 12, 24, 60 + (stage.Two % 2) * 2);
                break;
            case DownloadState.Paused: Catch(stage, item.FileName, x + 18, 24); stage.Man(CavePoses.Slump(), x - 18); break;
            case DownloadState.ChoosingLocation: Catch(stage, item.FileName, start + 34, 24); stage.Man(CavePoses.Look(true), start); break;
            case DownloadState.Complete:
                stage.Man(Environment.TickCount64 < downloadCheerUntil ? stage.Two % 4 < 2 ? CavePoses.CheerCrouch() : CavePoses.Cheer() : CavePoses.Stand(CaveTool.None), end - 6); break;
            default: Catch(stage, item.FileName, x - 34, 24, 0, 24); stage.Man(CavePoses.Sad(), x + 16); break;
        }
    }

    private static void Catch(CaveStage stage, string file, double x, double size, double lift = 0, double tilt = 0)
    {
        var icon = new Image { Source = FileIcons.For(file), Width = size, Height = size, RenderTransformOrigin = new Point(.5, .5), RenderTransform = new RotateTransform(tilt) };
        RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
        stage.Add(icon, x - size / 2, stage.Ground - size - lift + 2);
    }

    /// <summary>Starts a failed download again from its address, which is only ever kept in memory.</summary>
    private bool RetryDownload(DownloadSnapshot item)
    {
        if (closed || activeTab is not { } tab || tab.IsPrivate != item.IsPrivate || tab.IsDormant || !tab.Browser.IsBrowserInitialized ||
            !services.Downloads.TryGetAddress(item.Identity, out var address)) return false;
        try { tab.Browser.StartDownload(address); }
        catch (Exception error) when (error is ObjectDisposedException or InvalidOperationException or NullReferenceException) { return false; }
        services.Downloads.RemoveFinished(item.Identity);
        return true;
    }

    private Button CreateDownloadIcon(string geometry, string name)
    {
        var glyph = new Path { Data = Geometry.Parse(geometry), Width = 13, Height = 13, Stretch = Stretch.Uniform, StrokeThickness = 1.5, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round };
        glyph.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "ChromeText");
        var button = new Button { Content = glyph, Style = (Style)FindResource("ToolbarButton"), Width = 30, Height = 30, ToolTip = name, FocusVisualStyle = (Style)FindResource("KeyboardFocusCue") };
        AutomationProperties.SetName(button, name);
        return button;
    }

    private sealed class DownloadPanelRow
    {
        private const string PauseGlyph = "M4,2 L4,14 M10,2 L10,14", PlayGlyph = "M3,2 L13,8 L3,14 Z", CancelGlyph = "M2,2 L14,14 M14,2 L2,14", FolderGlyph = "M1,4 L1,14 L15,14 L15,5 L8,5 L6,3 L1,3 Z", RetryGlyph = "M14,8 A6,6 0 1 1 11.5,3 M11.5,0 L12,3.4 L8.6,4", OpenGlyph = "M6,2 L2,2 L2,14 L14,14 L14,10 M9,2 L14,2 L14,7 M14,2 L7,9";
        private DownloadSnapshot item;
        private readonly TextBlock name, status, source, feedback;
        private readonly DabBar progress;
        private readonly Button open, folder, pauseResume, cancel, remove, retry;
        private readonly Image icon;
        private readonly MainWindow owner;
        public Border Surface { get; }

        public DownloadPanelRow(MainWindow owner, DownloadSnapshot initial)
        {
            this.owner = owner; item = initial;
            var layout = new Grid();
            layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });
            layout.ColumnDefinitions.Add(new ColumnDefinition());
            layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            icon = new Image { Width = 32, Height = 32, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) };
            layout.Children.Add(icon);
            TextBlock Line(string colour, double size, double above)
            {
                var line = new TextBlock { FontSize = size, Margin = new Thickness(0, above, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
                line.SetResourceReference(TextBlock.ForegroundProperty, colour); return line;
            }
            var details = new StackPanel { Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            name = Line("ChromeText", 13, 0); name.FontWeight = FontWeights.SemiBold;
            source = Line("ChromeMutedText", 11, 2);
            status = Line("ChromeSecondaryText", 11.5, 3); status.TextWrapping = TextWrapping.Wrap;
            progress = new DabBar { Minimum = 0, Maximum = 100, Margin = new Thickness(0, 7, 0, 1) };
            progress.SetResourceReference(Control.BackgroundProperty, "ChromeDivider");
            feedback = Line("ChromeSecondaryText", 11, 3); feedback.TextWrapping = TextWrapping.Wrap;
            foreach (var part in new FrameworkElement[] { name, source, status, progress, feedback }) details.Children.Add(part);
            Grid.SetColumn(details, 1); layout.Children.Add(details);
            var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            Button Act(string glyph, string label, Action action)
            { var button = owner.CreateDownloadIcon(glyph, label); button.Click += (_, _) => action(); actions.Children.Add(button); return button; }
            pauseResume = Act(PauseGlyph, "Pause", () => RequestControl(item.State == DownloadState.Paused ? DownloadControl.Resume : DownloadControl.Pause));
            cancel = Act(CancelGlyph, "Cancel", () => RequestControl(DownloadControl.Cancel));
            retry = Act(RetryGlyph, "Pick it up again", () => { if (!owner.RetryDownload(item)) Say("It can't be picked up from here. Download it from its page again."); });
            open = Act(OpenGlyph, "Open file", () => owner.OpenDownload(item, folder: false));
            folder = Act(FolderGlyph, "Show in folder", () => owner.OpenDownload(item, folder: true));
            remove = Act(CancelGlyph, "Remove from list (the file is kept)", () => owner.services.Downloads.RemoveFinished(item.Identity));
            Grid.SetColumn(actions, 2); layout.Children.Add(actions);
            Surface = new Border { Child = layout, Padding = new Thickness(12, 10, 6, 10), Margin = new Thickness(0, 0, 0, 8), CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), Background = Brushes.Transparent };
            Surface.SetResourceReference(Border.BorderBrushProperty, "ChromeDivider");
            Surface.MouseLeftButtonDown += (_, e) => { if (e.ClickCount == 2 && item.State == DownloadState.Complete) owner.OpenDownload(item, folder: false); };
        }

        private void Say(string message) { feedback.Text = message; feedback.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible; }

        private void RequestControl(DownloadControl control)
        {
            owner.services.Downloads.TryControl(item.Identity, control, out var message);
            Say(message);
        }

        public void Update(DownloadSnapshot snapshot)
        {
            item = snapshot;
            icon.Source = FileIcons.For(item.FileName);
            var failed = item.State is DownloadState.Cancelled or DownloadState.Interrupted;
            icon.Opacity = failed ? .4 : item.IsActive ? .75 : 1;
            name.Text = item.FileName;
            name.ToolTip = string.IsNullOrEmpty(item.FullPath) ? item.FileName : item.FullPath;
            source.Text = item.Domain + (item.IsPrivate ? (item.Domain.Length == 0 ? "Private" : " · Private") : string.Empty);
            source.Visibility = source.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            var size = DownloadSize(item.ReceivedBytes) + (item.TotalBytes > 0 ? " of " + DownloadSize(item.TotalBytes) : string.Empty);
            status.Text = item.State switch
            {
                DownloadState.ChoosingLocation => "Choose where to save it",
                DownloadState.Downloading => size + (item.TotalBytes <= 0 ? " · size unknown" : string.Empty) +
                    (item.BytesPerSecond > 0 ? " · " + DownloadSize(item.BytesPerSecond) + "/s" : " · waiting for data") +
                    (item.Remaining is { } remaining ? " · " + DownloadRemaining(remaining) : string.Empty),
                DownloadState.Paused => "Paused · " + size,
                DownloadState.Complete => DownloadSize(item.ReceivedBytes) + " · " + item.StartedUtc.ToLocalTime().ToString("t"),
                DownloadState.Cancelled => "Cancelled · " + size,
                _ => "Dropped halfway · " + size
            };
            progress.Visibility = item.IsActive ? Visibility.Visible : Visibility.Collapsed;
            progress.IsIndeterminate = item.IsActive && item.TotalBytes <= 0 && item.State != DownloadState.Paused;
            progress.Value = item.TotalBytes > 0 ? Math.Clamp((double)item.ReceivedBytes / item.TotalBytes * 100, 0, 100) : 0;
            progress.Foreground = DownloadRingVisual.ColorBrush(owner.settings.Current.DownloadRingColor);
            progress.InvalidateVisual();
            AutomationProperties.SetName(progress, "Download progress for " + item.FileName);
            static void Show(Button button, bool on) => button.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            var paused = item.State == DownloadState.Paused;
            ((Path)pauseResume.Content).Data = Geometry.Parse(paused ? PlayGlyph : PauseGlyph);
            pauseResume.ToolTip = paused ? "Resume" : "Pause";
            AutomationProperties.SetName(pauseResume, (paused ? "Resume " : "Pause ") + item.FileName);
            Show(pauseResume, item.IsActive); Show(cancel, item.IsActive);
            pauseResume.IsEnabled = item.CanControl && item.State is DownloadState.Downloading or DownloadState.Paused;
            cancel.IsEnabled = item.CanControl;
            Show(retry, failed && owner.services.Downloads.TryGetAddress(item.Identity, out _));
            Show(open, item.State == DownloadState.Complete && !string.IsNullOrEmpty(item.FullPath));
            Show(folder, !item.IsActive && !failed && !string.IsNullOrEmpty(item.FullPath));
            Show(remove, !item.IsActive);
            AutomationProperties.SetName(remove, "Remove " + item.FileName + " from the list");
            Say(failed || item.ControlFeedback.EndsWith(" requested", StringComparison.Ordinal) ? "" : item.ControlFeedback);
        }
    }
}
