using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Interop;

namespace Corion.Shell;

/// <summary>Controls the source tab; never creates a web view or opens another audio stream.</summary>
internal sealed class FloatingAudioWindow : NativeBookmarkWindow
{
    private readonly TextBlock track, artist, status;
    private readonly Dictionary<MusicPlaybackAction, Button> controls = [];
    private readonly StoneArtworkView vinyl = new() { Width = 414, Height = 190, Margin = new Thickness(0, 2, 0, 10) };
    private bool allowMotion = true;
    internal event Action? LayoutEdited;

    internal FloatingAudioWindow(MainWindow owner, Action<MusicPlaybackAction> playback, Action returnToTab, bool isPrivate, bool automatic) : base(owner, "Corion · Now playing")
    {
        Width = 450; Height = 445; MinWidth = 260; MinHeight = 260; ResizeMode = ResizeMode.CanResizeWithGrip;
        ShowActivated = !automatic;
        var body = new StackPanel { Margin = new Thickness(18, 12, 18, 14) };
        var badge = Label(isPrivate ? "PRIVATE SESSION · NOW PLAYING" : "NOW PLAYING", true); badge.FontSize = 10; badge.HorizontalAlignment = HorizontalAlignment.Center; body.Children.Add(badge);
        body.Children.Add(vinyl);
        track = Label("Your source tab"); track.FontSize = 18; track.FontWeight = FontWeights.SemiBold; track.TextAlignment = TextAlignment.Center;
        artist = Label(string.Empty, true); artist.TextAlignment = TextAlignment.Center;
        body.Children.Add(track); body.Children.Add(artist);
        // UI preview: round icon controls, a big white Play/Pause in the middle.
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 8) };
        foreach (var (action, label) in new[] { (MusicPlaybackAction.Repeat, "Repeat"), (MusicPlaybackAction.Previous, "Previous"), (MusicPlaybackAction.Toggle, "Play"),
            (MusicPlaybackAction.Next, "Next"), (MusicPlaybackAction.Stop, "Stop") })
        {
            var main = action == MusicPlaybackAction.Toggle;
            var button = ActionButton(label, (_, _) => playback(action));
            button.Width = button.Height = main ? 56 : 42; button.Padding = new Thickness(0); button.Margin = new Thickness(6, 0, 6, 0);
            button.MinWidth = 0; button.MinHeight = 0; button.Template = RoundTemplate(main);
            button.Content = PlaybackIcon(action, paused: true, repeating: false, main);
            AutomationProperties.SetName(button, label + " in the source tab"); actions.Children.Add(button); controls.Add(action, button);
        }
        body.Children.Add(actions);
        status = Label("Playback stays in its original tab.", true); status.FontSize = 11; status.TextAlignment = TextAlignment.Center; body.Children.Add(status);
        var source = ActionButton("Return to source tab", (_, _) => returnToTab()); source.HorizontalAlignment = HorizontalAlignment.Center; body.Children.Add(source);
        body.Width = 414;
        Content = new Viewbox { Child = body, Stretch = Stretch.Uniform };
        SourceInitialized += (_, _) => HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(ObserveMove);
        NativeToolAccessibility.Attach(this, body);
        Closed += (_, _) => { vinyl.Dispose(); track.Text = artist.Text = status.Text = string.Empty; };
    }

    private nint ObserveMove(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    { if (message == 0x0232) LayoutEdited?.Invoke(); return 0; } // WM_EXITSIZEMOVE: actual native user drag/resize.

    internal void ApplyLayout(Rect ownerClientPixels, MediaWidgetLayout? layout) =>
        MediaWindowGeometry.Apply(this, (layout ?? new()).Resolve(ownerClientPixels));

    internal void Update(MusicPlaybackState state)
    {
        track.Text = state.Title; artist.Text = state.Artist;
        controls[MusicPlaybackAction.Toggle].Content = PlaybackIcon(MusicPlaybackAction.Toggle, state.Paused, state.Repeating, main: true);
        AutomationProperties.SetName(controls[MusicPlaybackAction.Toggle], (state.Paused ? "Play" : "Pause") + " in the source tab");
        controls[MusicPlaybackAction.Repeat].Content = PlaybackIcon(MusicPlaybackAction.Repeat, state.Paused, state.Repeating, main: false);
        controls[MusicPlaybackAction.Repeat].Opacity = state.Repeating ? 1 : 0.7;
        SetAvailable(MusicPlaybackAction.Toggle, state.CanToggle); SetAvailable(MusicPlaybackAction.Stop, state.CanStop);
        SetAvailable(MusicPlaybackAction.Previous, state.CanPrevious); SetAvailable(MusicPlaybackAction.Next, state.CanNext); SetAvailable(MusicPlaybackAction.Repeat, state.CanRepeat);
        status.Text = (state.Paused ? "Paused" : "Playing") + " in the original tab" +
            (!state.CanPrevious || !state.CanNext ? " · Unavailable website controls are disabled." : ".");
        vinyl.SetSpinning(!state.Paused && allowMotion);
    }

    private void SetAvailable(MusicPlaybackAction action, bool available)
    {
        var button = controls[action]; button.IsEnabled = available;
        button.ToolTip = available ? "Control playback in the source tab" : "This website does not expose this playback control.";
    }
    internal void SetArtwork(ImageSource? image) => vinyl.SetArtwork(image);

    private static System.Windows.Shapes.Path PlaybackIcon(MusicPlaybackAction action, bool paused, bool repeating, bool main)
    {
        var data = action switch
        {
            MusicPlaybackAction.Toggle => paused ? "M8,5 L19,12 L8,19 Z" : "M8,5 L8,19 M16,5 L16,19",
            MusicPlaybackAction.Previous => "M18,6 L9,12 L18,18 Z M6,6 L6,18",
            MusicPlaybackAction.Next => "M6,6 L15,12 L6,18 Z M18,6 L18,18",
            MusicPlaybackAction.Stop => "M7,7 L17,7 L17,17 L7,17 Z",
            _ => repeating ? "M4,11 L4,9 A3,3 0 0 1 7,6 L19,6 M16,3 L19,6 L16,9 M20,13 L20,15 A3,3 0 0 1 17,18 L5,18 M8,21 L5,18 L8,15 M11,10 L12,9 L12,15"
                           : "M4,11 L4,9 A3,3 0 0 1 7,6 L19,6 M16,3 L19,6 L16,9 M20,13 L20,15 A3,3 0 0 1 17,18 L5,18 M8,21 L5,18 L8,15",
        };
        var filled = action == MusicPlaybackAction.Toggle && paused || action is MusicPlaybackAction.Previous or MusicPlaybackAction.Next;
        var ink = main ? new SolidColorBrush(Color.FromRgb(17, 17, 17)) : new SolidColorBrush(Color.FromRgb(245, 245, 245));
        return new System.Windows.Shapes.Path { Data = Geometry.Parse(data), Width = main ? 20 : 15, Height = main ? 20 : 15, Stretch = Stretch.Uniform,
            Stroke = ink, Fill = filled ? ink : null, StrokeThickness = main ? 2 : 1.7, StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
    }

    private static ControlTemplate RoundTemplate(bool main)
    {
        var body = new FrameworkElementFactory(typeof(Border), "Body");
        body.SetValue(Border.CornerRadiusProperty, new CornerRadius(main ? 28 : 21));
        body.SetValue(Border.BackgroundProperty, main ? new SolidColorBrush(Color.FromRgb(245, 245, 245)) : new SolidColorBrush(Color.FromArgb(20, 255, 255, 255)));
        body.SetValue(Border.BorderBrushProperty, main ? Brushes.Transparent : new SolidColorBrush(Color.FromArgb(56, 255, 255, 255)));
        body.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center); content.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        body.AppendChild(content);
        var template = new ControlTemplate(typeof(Button)) { VisualTree = body };
        var hover = new Trigger { Property = IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Border.BackgroundProperty, main ? new SolidColorBrush(Colors.White) : new SolidColorBrush(Color.FromArgb(46, 255, 255, 255)), "Body"));
        var off = new Trigger { Property = IsEnabledProperty, Value = false }; off.Setters.Add(new Setter(OpacityProperty, 0.35));
        template.Triggers.Add(hover); template.Triggers.Add(off);
        return template;
    }
    internal void SetMotion(bool allowed) { allowMotion = allowed; if (!allowed) vinyl.SetSpinning(false); }
    internal void ShowPlaybackError(string message) { status.Text = message; }
}
