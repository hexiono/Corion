using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using Path = System.Windows.Shapes.Path;

namespace Corion.Shell;

/// <summary>
/// The look of Corion Setup 5 (the installer) for in-browser windows: no system frame, Windows 11
/// rounded corners and shadow, a cave painting behind a dark veil, a quiet title bar, a white primary
/// button and outline secondary buttons, and screens that slide and fade into each other.
/// Used by the first-run setup and the "update is here" window.
/// </summary>
internal abstract class CorionStyledWindow : Window
{
    internal static readonly Brush Ink = Frozen("#F5F5F5"), Muted = Frozen("#A1A1A1"), Faint = Frozen("#6E6E6E"), Hairline = Frozen("#1FFFFFFF"),
        Line = Frozen("#38FFFFFF"), Hover = Frozen("#14FFFFFF"), Card = Frozen("#B8161616"), CardHover = Frozen("#D11D1D1D"), Shell = Frozen("#101010");
    internal static readonly FontFamily Display = new("Segoe UI Variable Display, Segoe UI"), UiFont = new("Segoe UI Variable Text, Segoe UI");

    protected readonly Grid Stage = new();
    protected readonly TextBlock TitleText = new() { FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0), Foreground = Muted };
    private readonly System.Windows.Shapes.Rectangle veil = new() { IsHitTestVisible = false };
    private FrameworkElement? currentScreen;
    private static Style? scrollBarStyle;
    protected bool Motion { get; } = SystemParameters.ClientAreaAnimation;

    protected CorionStyledWindow(Window? owner, string title, double width, double height, string painting = "bhimbetka-hunt.jpg")
    {
        if (owner is not null) { Owner = owner; Icon = owner.Icon; }
        Title = title; ShowInTaskbar = owner is null; // without an owner: the PIN and the cave picker before the first window
        WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
#if DEBUG
        // Test runs: the windows before the first one open on the second monitor without taking the keyboard.
        if (owner is null && Environment.GetEnvironmentVariable("CORION_WINDOW_AT")?.Split(',') is [var atX, var atY] && double.TryParse(atX, out var testX) && double.TryParse(atY, out var testY))
        { WindowStartupLocation = WindowStartupLocation.Manual; Left = testX + 100; Top = testY + 60; ShowActivated = Environment.GetEnvironmentVariable("CORION_NO_ACTIVATE") != "1"; }
#endif
        Width = width; Height = height; ResizeMode = ResizeMode.NoResize;
        WindowStyle = WindowStyle.None; Background = Shell; Foreground = Ink; FontFamily = UiFont; FontSize = 13;
        UseLayoutRounding = true; SnapsToDevicePixels = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
        Resources[typeof(ScrollBar)] = scrollBarStyle ??= (Style)InstallerToolChrome.GlassResources()[typeof(ScrollBar)]; // thin dark bar, same as the tool windows
        WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 0, ResizeBorderThickness = new Thickness(0), GlassFrameThickness = new Thickness(0), CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false });
        SourceInitialized += (_, _) => RoundedDarkFrame();
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && CanEscape) { Close(); e.Handled = true; } };
        TitleText.Text = title;

        var root = new Grid { ClipToBounds = true };
        // Painting, drifting very slowly.
        if (Painting(painting) is { } image)
        {
            // A brush, not an Image: an Image asks for its own height and made size-to-content windows (message boxes) far too tall.
            var art = new System.Windows.Shapes.Rectangle { Fill = new ImageBrush(image) { Stretch = Stretch.UniformToFill }, RenderTransformOrigin = new Point(0.5, 0.5), IsHitTestVisible = false };
            var scale = new ScaleTransform(1.05, 1.05);
            art.RenderTransform = scale;
            root.Children.Add(art);
            if (Motion)
            {
                var drift = new DoubleAnimation(1.05, 1.11, TimeSpan.FromSeconds(36)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } };
                // 6 % over 36 s needs no 60 fps: in software drawing that cost about 75 % of a core for as long as the window
                // was open (2 Dec 2026, the startup "Corion closed unexpectedly" window). Six frames a second looks the same.
                Timeline.SetDesiredFrameRate(drift, 6);
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, drift);
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, drift);
            }
        }
        veil.Fill = new LinearGradientBrush(new GradientStopCollection { new(Color.FromArgb(0xF0, 16, 16, 16), 0), new(Color.FromArgb(0xD4, 16, 16, 16), 0.45), new(Color.FromArgb(0xF7, 16, 16, 16), 1) }, 90);
        root.Children.Add(veil);
        root.Children.Add(new System.Windows.Shapes.Rectangle { IsHitTestVisible = false, Fill = new RadialGradientBrush(Color.FromArgb(0, 16, 16, 16), Color.FromArgb(0xCC, 16, 16, 16)) { RadiusX = 0.8, RadiusY = 0.85 } });
        root.Children.Add(new Border { BorderBrush = Frozen("#26FFFFFF"), BorderThickness = new Thickness(1), IsHitTestVisible = false });

        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(46) });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.Children.Add(TitleBar());
        Grid.SetRow(Stage, 1);
        layout.Children.Add(Stage);
        root.Children.Add(layout);
        Content = root;
    }

    protected virtual bool CanEscape => true;

    /// <summary>How dark the painting is behind the current screen (0 = all veil, 1 = default).</summary>
    protected void SetVeil(double opacity)
    {
        if (Motion) veil.BeginAnimation(OpacityProperty, new DoubleAnimation(opacity, TimeSpan.FromMilliseconds(600)));
        else veil.Opacity = opacity;
    }

    private Grid TitleBar()
    {
        var bar = new Grid { Background = Brushes.Transparent };
        bar.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); };
        var left = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(18, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(new Image { Source = Logo(), Width = 16, Height = 16 });
        left.Children.Add(TitleText);
        bar.Children.Add(left);
        var close = new Button { Width = 40, Height = 32, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 8, 0), Template = CaptionTemplate(), ToolTip = "Close" };
        close.Content = new Path { Data = Geometry.Parse("M0,0 L10,10 M10,0 L0,10"), Stroke = Muted, StrokeThickness = 1.2, Width = 10, Height = 10 };
        AutomationProperties.SetName(close, "Close");
        close.Click += (_, _) => Close();
        bar.Children.Add(close);
        return bar;
    }

    // ---------- screens ----------

    /// <summary>Slides the new screen in (from the right going forward, from the left going back) as the old one fades.</summary>
    protected void Show(FrameworkElement next, bool forward = true)
    {
        var previous = currentScreen;
        currentScreen = next;
        Stage.Children.Add(next);
        if (previous is null || !Motion)
        {
            if (previous is not null) Stage.Children.Remove(previous);
            return;
        }
        var shift = forward ? 26.0 : -26.0;
        var outMove = new TranslateTransform();
        previous.RenderTransform = outMove;
        var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(170)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } };
        fade.Completed += (_, _) => Stage.Children.Remove(previous);
        previous.IsHitTestVisible = false;
        previous.BeginAnimation(OpacityProperty, fade);
        outMove.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, -shift / 2, TimeSpan.FromMilliseconds(170)));
        var inMove = new TranslateTransform(shift, 0);
        next.RenderTransform = inMove;
        next.Opacity = 0;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        next.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(320)) { BeginTime = TimeSpan.FromMilliseconds(110), EasingFunction = ease });
        inMove.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(shift, 0, TimeSpan.FromMilliseconds(360)) { BeginTime = TimeSpan.FromMilliseconds(110), EasingFunction = ease });
    }

    /// <summary>Children of a panel rise and fade in one after another.</summary>
    protected void Stagger(Panel panel, int startMs = 120, int stepMs = 55)
    {
        if (!Motion) return;
        var delay = startMs;
        foreach (UIElement child in panel.Children)
        {
            var move = new TranslateTransform(0, 10);
            child.RenderTransform = move;
            child.Opacity = 0;
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            child.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(380)) { BeginTime = TimeSpan.FromMilliseconds(delay), EasingFunction = ease });
            move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(440)) { BeginTime = TimeSpan.FromMilliseconds(delay), EasingFunction = ease });
            delay += stepMs;
        }
    }

    // ---------- building blocks ----------

    internal static TextBlock Heading(string text, double size = 28) =>
        new() { Text = text, FontFamily = Display, FontSize = size, FontWeight = FontWeights.SemiBold, Foreground = Ink, TextWrapping = TextWrapping.Wrap };

    internal static TextBlock Body(string text, Brush? brush = null, double size = 14) =>
        new() { Text = text, FontSize = size, Foreground = brush ?? Muted, TextWrapping = TextWrapping.Wrap, LineHeight = size * 1.5 };

    /// <summary>A text field with round corners, as everywhere else.</summary>
    internal static Border Round(Control field)
    {
        var edge = new Border { Child = field, CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), BorderBrush = Line, Background = Shell };
        field.GotKeyboardFocus += (_, _) => edge.BorderBrush = Ink; field.LostKeyboardFocus += (_, _) => edge.BorderBrush = Line;
        return edge;
    }

    internal static Button Primary(string text, Action action) => MakeButton(text, action, primary: true);
    internal static Button Secondary(string text, Action action) => MakeButton(text, action, primary: false);

    private static Button MakeButton(string text, Action action, bool primary)
    {
        var button = new Button { Content = text, Height = 40, MinWidth = 120, Padding = new Thickness(20, 0, 20, 0), Cursor = Cursors.Hand, FontSize = 14,
            FontWeight = primary ? FontWeights.SemiBold : FontWeights.Normal, Foreground = primary ? Shell : Ink, Template = ButtonTemplate(primary), FocusVisualStyle = null };
        AutomationProperties.SetName(button, text);
        button.Click += (_, _) => action();
        return button;
    }

    internal static Button Link(string text, Action action)
    {
        var label = new TextBlock { Text = text, FontSize = 13, Foreground = Muted };
        var button = new Button { Content = label, Cursor = Cursors.Hand, Template = PlainTemplate(), Padding = new Thickness(4, 3, 4, 3), FocusVisualStyle = null };
        button.MouseEnter += (_, _) => { label.Foreground = Ink; label.TextDecorations = TextDecorations.Underline; };
        button.MouseLeave += (_, _) => { label.Foreground = Muted; label.TextDecorations = null; };
        AutomationProperties.SetName(button, text);
        button.Click += (_, _) => action();
        return button;
    }

    /// <summary>A selectable card: dark glass, white ring and a tick in the corner when picked.</summary>
    internal static ToggleButton Choice(FrameworkElement content, string name, double width, double height)
    {
        var card = new ToggleButton { Width = width, Height = height, Margin = new Thickness(0, 0, 12, 12), Cursor = Cursors.Hand, Content = content, Template = ChoiceTemplate(), FocusVisualStyle = null };
        AutomationProperties.SetName(card, name);
        return card;
    }

    internal static Brush Frozen(string hex) { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); b.Freeze(); return b; }

    internal static BitmapSource? Logo()
    {
        try { return new BitmapImage(new Uri("pack://application:,,,/assets/brand/corion-logo.png")); } catch { return null; }
    }

    private static BitmapSource? Painting(string file)
    {
        try
        {
            var path = System.IO.Path.Combine(AppContext.BaseDirectory, "assets", "backgrounds", file);
            if (!File.Exists(path)) return null;
            var image = new BitmapImage();
            image.BeginInit(); image.UriSource = new Uri(path); image.CacheOption = BitmapCacheOption.OnLoad; image.DecodePixelWidth = 1400; image.EndInit(); image.Freeze();
            return image;
        }
        catch { return null; }
    }

    // ---------- templates (built once) ----------

    private static ControlTemplate? primaryTemplate, secondaryTemplate, plainTemplate, captionTemplate, choiceTemplate;

    private static ControlTemplate ButtonTemplate(bool primary)
    {
        if (primary && primaryTemplate is not null) return primaryTemplate;
        if (!primary && secondaryTemplate is not null) return secondaryTemplate;
        var body = new FrameworkElementFactory(typeof(Border), "Body");
        body.SetValue(Border.CornerRadiusProperty, new CornerRadius(10));
        body.SetValue(Border.BackgroundProperty, primary ? Frozen("#F5F5F5") : Brushes.Transparent);
        body.SetValue(Border.BorderBrushProperty, primary ? Brushes.Transparent : Line);
        body.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        var text = new FrameworkElementFactory(typeof(ContentPresenter));
        text.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        text.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        text.SetValue(MarginProperty, new TemplateBindingExtension(PaddingProperty));
        body.AppendChild(text);
        var template = new ControlTemplate(typeof(Button)) { VisualTree = body };
        var over = new Trigger { Property = IsMouseOverProperty, Value = true };
        over.Setters.Add(new Setter(Border.BackgroundProperty, primary ? Brushes.White : Hover, "Body"));
        if (!primary) over.Setters.Add(new Setter(Border.BorderBrushProperty, Frozen("#5CFFFFFF"), "Body"));
        var down = new Trigger { Property = ButtonBase.IsPressedProperty, Value = true };
        down.Setters.Add(new Setter(Border.BackgroundProperty, primary ? Frozen("#D9D9D9") : Frozen("#22FFFFFF"), "Body"));
        var focus = new Trigger { Property = IsKeyboardFocusedProperty, Value = true };
        focus.Setters.Add(new Setter(Border.BorderBrushProperty, Frozen("#B3FFFFFF"), "Body"));
        var off = new Trigger { Property = IsEnabledProperty, Value = false };
        off.Setters.Add(new Setter(OpacityProperty, 0.45));
        template.Triggers.Add(over); template.Triggers.Add(down); template.Triggers.Add(focus); template.Triggers.Add(off);
        template.Seal();
        return primary ? primaryTemplate = template : secondaryTemplate = template;
    }

    private static ControlTemplate PlainTemplate()
    {
        if (plainTemplate is not null) return plainTemplate;
        var body = new FrameworkElementFactory(typeof(Border));
        body.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        body.SetValue(Border.PaddingProperty, new TemplateBindingExtension(PaddingProperty));
        body.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
        plainTemplate = new ControlTemplate(typeof(Button)) { VisualTree = body };
        plainTemplate.Seal();
        return plainTemplate;
    }

    private static ControlTemplate CaptionTemplate()
    {
        if (captionTemplate is not null) return captionTemplate;
        var body = new FrameworkElementFactory(typeof(Border), "Body");
        body.SetValue(Border.CornerRadiusProperty, new CornerRadius(10));
        body.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        content.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        body.AppendChild(content);
        captionTemplate = new ControlTemplate(typeof(Button)) { VisualTree = body };
        var over = new Trigger { Property = IsMouseOverProperty, Value = true };
        over.Setters.Add(new Setter(Border.BackgroundProperty, Hover, "Body"));
        captionTemplate.Triggers.Add(over);
        captionTemplate.Seal();
        return captionTemplate;
    }

    private static ControlTemplate ChoiceTemplate()
    {
        if (choiceTemplate is not null) return choiceTemplate;
        var grid = new FrameworkElementFactory(typeof(Grid));
        var body = new FrameworkElementFactory(typeof(Border), "Body");
        body.SetValue(Border.CornerRadiusProperty, new CornerRadius(14));
        body.SetValue(Border.BackgroundProperty, Card);
        body.SetValue(Border.BorderBrushProperty, Hairline);
        body.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        grid.AppendChild(body);
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(MarginProperty, new Thickness(16, 14, 16, 14));
        grid.AppendChild(content);
        var badge = new FrameworkElementFactory(typeof(Grid), "Badge");
        badge.SetValue(WidthProperty, 20.0); badge.SetValue(HeightProperty, 20.0);
        badge.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Right); badge.SetValue(VerticalAlignmentProperty, VerticalAlignment.Top);
        badge.SetValue(MarginProperty, new Thickness(0, 10, 10, 0));
        badge.SetValue(OpacityProperty, 0.0);
        var dot = new FrameworkElementFactory(typeof(System.Windows.Shapes.Ellipse));
        dot.SetValue(System.Windows.Shapes.Shape.FillProperty, Frozen("#F5F5F5"));
        badge.AppendChild(dot);
        var tick = new FrameworkElementFactory(typeof(Path));
        tick.SetValue(Path.DataProperty, Geometry.Parse("M2,6 L5,9 L11,2.5"));
        tick.SetValue(System.Windows.Shapes.Shape.StrokeProperty, Shell);
        tick.SetValue(System.Windows.Shapes.Shape.StrokeThicknessProperty, 2.0);
        tick.SetValue(System.Windows.Shapes.Shape.StrokeStartLineCapProperty, PenLineCap.Round);
        tick.SetValue(System.Windows.Shapes.Shape.StrokeEndLineCapProperty, PenLineCap.Round);
        tick.SetValue(WidthProperty, 13.0); tick.SetValue(HeightProperty, 12.0);
        tick.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center); tick.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        badge.AppendChild(tick);
        grid.AppendChild(badge);
        var template = new ControlTemplate(typeof(ToggleButton)) { VisualTree = grid };
        var over = new Trigger { Property = IsMouseOverProperty, Value = true };
        over.Setters.Add(new Setter(Border.BackgroundProperty, CardHover, "Body"));
        over.Setters.Add(new Setter(Border.BorderBrushProperty, Frozen("#4DFFFFFF"), "Body"));
        var on = new Trigger { Property = ToggleButton.IsCheckedProperty, Value = true };
        on.Setters.Add(new Setter(Border.BorderBrushProperty, Frozen("#F5F5F5"), "Body"));
        on.Setters.Add(new Setter(Border.BorderThicknessProperty, new Thickness(1.5), "Body"));
        on.Setters.Add(new Setter(OpacityProperty, 1.0, "Badge"));
        var focus = new Trigger { Property = IsKeyboardFocusedProperty, Value = true };
        focus.Setters.Add(new Setter(Border.BorderBrushProperty, Frozen("#B3FFFFFF"), "Body"));
        template.Triggers.Add(over); template.Triggers.Add(on); template.Triggers.Add(focus);
        template.Seal();
        return choiceTemplate = template;
    }

    // ---------- Windows 11 frame ----------

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private void RoundedDarkFrame()
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            int on = 1, round = 2, border = 0x00262626;
            DwmSetWindowAttribute(hwnd, 20, ref on, sizeof(int));     // dark mode
            DwmSetWindowAttribute(hwnd, 33, ref round, sizeof(int));  // rounded corners
            DwmSetWindowAttribute(hwnd, 34, ref border, sizeof(int)); // border colour
        }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
    }
}
