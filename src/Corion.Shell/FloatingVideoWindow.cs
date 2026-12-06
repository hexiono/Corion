using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Shell;
using System.Windows.Threading;

namespace Corion.Shell;

/// <summary>One presentation of the original media element. Owns no browser, download or audio stream.</summary>
internal sealed class FloatingVideoWindow : NativeBookmarkWindow
{
    private readonly Image picture = new() { Stretch = Stretch.UniformToFill, SnapsToDevicePixels = true };
    private readonly TextBlock status, heading;
    private readonly Button toggle, next, speaker, louder, quieter, expand, restore;
    private readonly Slider volume;
    private readonly FrameworkElement playbackControls;
    private readonly Border frame, volumePanel;
    private readonly DispatcherTimer exitHintTimer = new() { Interval = TimeSpan.FromSeconds(1.7) };
    private readonly Action<MusicPlaybackAction, double?> command;
    private readonly WindowChrome normalChrome = new() { CaptionHeight = 0, ResizeBorderThickness = new Thickness(6), GlassFrameThickness = new Thickness(0), CornerRadius = new CornerRadius(8), UseAeroCaptionButtons = false };
    private NativeWindowBounds.WindowPlacement savedPlacement;
    private bool updating;
    internal bool IsVideoOnly { get; private set; }
    protected override bool UsesInstallerFrame => false; // the video fills the window; it keeps its own overlay chrome

    internal FloatingVideoWindow(MainWindow owner, Action<MusicPlaybackAction, double?> command, Action returnToTab, bool isPrivate)
        : base(owner, isPrivate ? "Corion - Private video" : "Corion - Floating video")
    {
        this.command = command;
        Width = 560; Height = 340; MinWidth = 310; MinHeight = 190; Topmost = true;
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.CanResize;
        Background = Brushes.Black; WindowChrome.SetWindowChrome(this, normalChrome);
        var root = new Grid { Background = Brushes.Black, ClipToBounds = true };
        root.Children.Add(picture);
        var overlay = new Grid(); playbackControls = overlay; root.Children.Add(overlay);
        var top = new Grid { Margin = new Thickness(12, 10, 10, 0), VerticalAlignment = VerticalAlignment.Top };
        top.ColumnDefinitions.Add(new()); top.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        heading = new TextBlock { Text = isPrivate ? "Private video" : "Floating video", Foreground = Brushes.White,
            FontSize = 12.5, FontWeight = FontWeights.SemiBold, FontFamily = CorionStyledWindow.UiFont, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 10, 0) };
        top.Children.Add(heading);
        var topActions = new StackPanel { Orientation = Orientation.Horizontal };
        var source = IconButton("Source tab", "M4 4h16v16H4z M8 12h8 M12 8l4 4-4 4", (_, _) => { returnToTab(); Close(); });
        var close = IconButton("Close floating video", "M6 6l12 12 M18 6 6 18", (_, _) => Close());
        topActions.Children.Add(source); topActions.Children.Add(close); Grid.SetColumn(topActions, 1); top.Children.Add(topActions);
        var topBacking = new Border { Height = 65, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false,
            Background = new LinearGradientBrush(Color.FromArgb(200, 0, 0, 0), Colors.Transparent, 90) };
        overlay.Children.Add(topBacking); overlay.Children.Add(top);
        var footer = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(12, 0, 12, 10) };
        status = new TextBlock { Text = "Connecting to your video...", Foreground = Brushes.LightGray, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(4, 0, 4, 6) };
        footer.Children.Add(status);
        var actions = new Grid(); actions.ColumnDefinitions.Add(new()); actions.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        var left = new StackPanel { Orientation = Orientation.Horizontal };
        toggle = IconButton("Pause", "M8 5v14 M16 5v14", (_, _) => command(MusicPlaybackAction.Toggle, null));
        next = IconButton("Next video", "M6 5l10 7-10 7z M18 5v14", (_, _) => command(MusicPlaybackAction.Next, null));
        left.Children.Add(toggle); left.Children.Add(next); actions.Children.Add(left);
        var right = new StackPanel { Orientation = Orientation.Horizontal };
        var audio = new Grid { VerticalAlignment = VerticalAlignment.Bottom };
        speaker = IconButton("Mute or unmute original source", "M4 9h4l5-4v14l-5-4H4z M16 8q6 4 0 8", (_, _) => command(MusicPlaybackAction.ToggleMute, null));
        audio.Children.Add(speaker);
        var levels = new Grid { Width = 40, Height = 148, Margin = new Thickness(6) };
        levels.RowDefinitions.Add(new() { Height = GridLength.Auto }); levels.RowDefinitions.Add(new()); levels.RowDefinitions.Add(new() { Height = GridLength.Auto });
        louder = IconButton("Increase source volume", "M12 5v14 M5 12h14", (_, _) => volume!.Value = Math.Min(1, volume.Value + .05));
        quieter = IconButton("Decrease source volume", "M5 12h14", (_, _) => volume!.Value = Math.Max(0, volume.Value - .05));
        volume = new Slider { Minimum = 0, Maximum = 1, Value = 1, Orientation = Orientation.Vertical,
            SmallChange = .05, LargeChange = .1, IsMoveToPointEnabled = true, Margin = new Thickness(8, 6, 8, 6) };
        volume.SetResourceReference(Control.ForegroundProperty, "ChromeText"); AutomationProperties.SetName(volume, "Original source volume");
        volume.ValueChanged += (_, _) => { if (!updating) command(MusicPlaybackAction.Volume, volume.Value); };
        levels.Children.Add(louder); Grid.SetRow(volume, 1); levels.Children.Add(volume); Grid.SetRow(quieter, 2); levels.Children.Add(quieter);
        volumePanel = new Border { Background = new SolidColorBrush(Color.FromArgb(235, 18, 18, 18)), CornerRadius = new CornerRadius(14), BorderBrush = new SolidColorBrush(Color.FromArgb(46, 255, 255, 255)), BorderThickness = new Thickness(1),
            Child = levels, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 38), Visibility = Visibility.Collapsed };
        // A negative top margin allows the vertical rail to overlay the video without reserving picture space.
        volumePanel.Margin = new Thickness(0, -160, 0, 38); audio.Children.Add(volumePanel);
        audio.MouseEnter += (_, _) => volumePanel.Visibility = Visibility.Visible;
        audio.MouseLeave += (_, _) => { if (!volumePanel.IsKeyboardFocusWithin) volumePanel.Visibility = Visibility.Collapsed; };
        speaker.GotKeyboardFocus += (_, _) => volumePanel.Visibility = Visibility.Visible;
        audio.LostKeyboardFocus += (_, _) => { if (!audio.IsKeyboardFocusWithin) volumePanel.Visibility = Visibility.Collapsed; };
        right.Children.Add(audio);
        expand = IconButton("Full screen (F11)", "M4 9V4h5 M15 4h5v5 M20 15v5h-5 M9 20H4v-5", (_, _) => SetVideoOnly(!IsVideoOnly));
        right.Children.Add(expand); Grid.SetColumn(right, 1); actions.Children.Add(right); footer.Children.Add(actions);
        overlay.Children.Add(new Border { Height = 105, VerticalAlignment = VerticalAlignment.Bottom, IsHitTestVisible = false,
            Background = new LinearGradientBrush(Colors.Transparent, Color.FromArgb(225, 0, 0, 0), 90) });
        overlay.Children.Add(footer);
        restore = IconButton("Exit full screen (Esc)", "M4 9h5V4 M15 4v5h5 M20 15h-5v5 M9 20v-5H4", (_, _) => SetVideoOnly(false));
        restore.HorizontalAlignment = HorizontalAlignment.Right; restore.VerticalAlignment = VerticalAlignment.Top; restore.Margin = new Thickness(12);
        restore.Visibility = Visibility.Collapsed; root.Children.Add(restore);
        frame = new Border { Background = Brushes.Black, BorderBrush = new SolidColorBrush(Color.FromArgb(46, 255, 255, 255)), BorderThickness = new Thickness(1), Child = root };
        SourceInitialized += (_, _) => InstallerToolChrome.RoundedDarkFrame(this); // Windows 11 rounded corners
        Content = frame; NativeToolAccessibility.Attach(this, overlay, allowWindowResize: () => !IsVideoOnly);
        picture.MouseLeftButtonDown += MoveVideo; heading.MouseLeftButtonDown += MoveVideo;
        exitHintTimer.Tick += (_, _) => { exitHintTimer.Stop(); if (!restore.IsKeyboardFocusWithin) restore.Visibility = Visibility.Collapsed; };
        MouseMove += (_, _) => { if (IsVideoOnly) { restore.Visibility = Visibility.Visible; exitHintTimer.Stop(); exitHintTimer.Start(); } };
        MouseLeave += (_, _) => { exitHintTimer.Stop(); if (IsVideoOnly && !restore.IsKeyboardFocusWithin) restore.Visibility = Visibility.Collapsed; };
        Closed += (_, _) => { exitHintTimer.Stop(); picture.Source = null; status.Text = heading.Text = Title = string.Empty; };
    }

    private Button IconButton(string name, string geometry, RoutedEventHandler handler)
    {
        var b = ActionButton(name, handler); b.Width = b.Height = 34; b.Padding = new Thickness(8); b.Margin = new Thickness(3);
        b.Content = Glyph(geometry); b.ToolTip = name; AutomationProperties.SetName(b, name);
        b.Background = new SolidColorBrush(Color.FromArgb(150, 18, 18, 18)); b.Foreground = Brushes.White; b.BorderThickness = new Thickness(0);
        var border = new FrameworkElementFactory(typeof(Border)); border.SetValue(Border.CornerRadiusProperty, new CornerRadius(17));
        border.SetValue(Border.BorderBrushProperty, new SolidColorBrush(Color.FromArgb(40, 255, 255, 255))); border.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        border.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        var content = new FrameworkElementFactory(typeof(ContentPresenter)); content.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center); content.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center); border.AppendChild(content);
        var template = new ControlTemplate(typeof(Button)) { VisualTree = border };
        var hover = new Trigger { Property = IsMouseOverProperty, Value = true }; hover.Setters.Add(new Setter(BackgroundProperty, new SolidColorBrush(Color.FromArgb(70, 255, 255, 255)))); template.Triggers.Add(hover);
        var disabled = new Trigger { Property = IsEnabledProperty, Value = false }; disabled.Setters.Add(new Setter(OpacityProperty, .4)); template.Triggers.Add(disabled); b.Template = template;
        return b;
    }
    private static Path Glyph(string geometry) => new() { Data = Geometry.Parse(geometry), Stroke = Brushes.White, StrokeThickness = 1.7, Stretch = Stretch.Uniform, Width = 17, Height = 17, StrokeLineJoin = PenLineJoin.Round };
    private void MoveVideo(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        if (e.ClickCount == 2) SetVideoOnly(!IsVideoOnly);
        else if (!IsVideoOnly) { try { DragMove(); } catch (InvalidOperationException) { } }
        e.Handled = true;
    }
    private void RestoreControls()
    {
        IsVideoOnly = false; exitHintTimer.Stop(); restore.Visibility = Visibility.Collapsed;
        ResizeMode = ResizeMode.CanResize; WindowChrome.SetWindowChrome(this, normalChrome);
        frame.BorderThickness = new Thickness(1); playbackControls.Visibility = Visibility.Visible;
    }
    private void SetVideoOnly(bool enabled)
    {
        if (IsVideoOnly == enabled) return;
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == 0) return;
        var placementCaptured = false;
        try
        {
            if (enabled)
            {
                savedPlacement = NativeWindowBounds.CapturePlacement(handle); placementCaptured = true;
                var bounds = NativeWindowBounds.GetMonitorBounds(handle);
                IsVideoOnly = true; WindowState = WindowState.Normal; WindowChrome.SetWindowChrome(this, null); ResizeMode = ResizeMode.NoResize;
                playbackControls.Visibility = Visibility.Collapsed; volumePanel.Visibility = Visibility.Collapsed; frame.BorderThickness = new Thickness(0);
                NativeWindowBounds.FillMonitor(handle, bounds); restore.Visibility = Visibility.Visible; exitHintTimer.Start();
            }
            else
            {
                RestoreControls(); NativeWindowBounds.RestorePlacement(handle, savedPlacement);
            }
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            RestoreControls();
            if (enabled && placementCaptured)
                try { NativeWindowBounds.RestorePlacement(handle, savedPlacement); }
                catch (System.ComponentModel.Win32Exception restoreError) { CrashLog.Write("Floating video placement restore", details: restoreError.GetType().Name); }
            status.Text = "Full screen is unavailable. Your video is still open.";
            CrashLog.Write("Floating video full screen", details: error.GetType().Name);
        }
    }
    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.F11 || e.Key == Key.Escape && (IsVideoOnly || e.IsRepeat))
        {
            if (!e.IsRepeat) SetVideoOnly(e.Key == Key.F11 && !IsVideoOnly);
            e.Handled = true; return;
        }
        base.OnPreviewKeyDown(e);
    }
    internal void Update(MusicPlaybackState state)
    {
        Title = state.Title.Length == 0 ? "Corion - Floating video" : state.Title + " - Corion"; heading.Text = state.Title.Length == 0 ? "Floating video" : state.Title;
        toggle.Content = Glyph(state.Paused ? "M8 4l12 8-12 8z" : "M8 5v14 M16 5v14");
        AutomationProperties.SetName(toggle, state.Paused ? "Play" : "Pause"); toggle.ToolTip = state.Paused ? "Play" : "Pause"; toggle.IsEnabled = state.CanToggle; next.IsEnabled = state.CanNext;
        next.ToolTip = state.CanNext ? "Next video" : "This source does not expose a next video control.";
        updating = true; volume.Value = state.Volume;
        speaker.Content = Glyph(state.Muted || state.Volume == 0 ? "M4 9h4l5-4v14l-5-4H4z M17 9l5 6 M22 9l-5 6" : "M4 9h4l5-4v14l-5-4H4z M16 8q6 4 0 8");
        volume.IsEnabled = speaker.IsEnabled = louder.IsEnabled = quieter.IsEnabled = state.CanVolume; updating = false;
    }
    internal void SetFrame(ImageSource source) { picture.Source = source; status.Text = string.Empty; }
    internal void ShowPlaybackError(string message) => status.Text = message;
    internal void ShowCaptureError(string message) { picture.Source = null; status.Text = message; }
    internal bool HasFrame => picture.Source is not null;
}
