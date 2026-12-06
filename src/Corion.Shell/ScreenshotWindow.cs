using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Microsoft.Win32;
using Path = System.Windows.Shapes.Path;

namespace Corion.Shell;

/// <summary>Annotates one captured page image. Everything stays in memory until the user copies or saves it.</summary>
internal sealed class ScreenshotWindow : EverydayToolWindow
{
    internal enum Tool { Pen, Highlighter, Box, Arrow, Blur, Crop }

    private readonly BitmapSource source;
    private readonly Grid surface = new();
    private readonly Canvas ink = new() { Background = Brushes.Transparent, ClipToBounds = true };
    private readonly Rectangle cropFrame = new() { Stroke = Brushes.White, StrokeThickness = 2, StrokeDashArray = [4, 3], Visibility = Visibility.Collapsed, IsHitTestVisible = false };
    private readonly ScaleTransform zoom = new(1, 1);
    private readonly TextBlock status;
    // Drawn marks (UIElement) and crop changes (CropStep), newest last, so Undo also takes back a crop.
    private readonly List<object> undo = [];
    private sealed record CropStep(Rect? Previous);
    private readonly Dictionary<Tool, ToggleButtonLike> toolButtons = [];
    private readonly List<(Color Value, ToggleButtonLike Button)> swatches = [];
    private Tool tool = Tool.Pen;
    private Color color = Color.FromRgb(229, 57, 53);
    private Point start;
    private UIElement? drawing;
    private Rect? crop;
    private readonly string suggestedName;

    // Minimal toggle look using the base Button style.
    private sealed class ToggleButtonLike(Button button)
    {
        internal Button Button { get; } = button;
        internal void Set(bool on) { Button.Opacity = on ? 1 : .55; Button.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal; }
    }

    internal ScreenshotWindow(Window owner, BitmapSource image, string pageTitle) : base(owner, "Screenshot", 1100, 820)
    {
        source = image;
        suggestedName = "Corion screenshot " + DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss");
        Title = "Screenshot — " + (string.IsNullOrWhiteSpace(pageTitle) ? "Corion" : pageTitle) + " — Corion";

        var top = new StackPanel();
        DockPanel.SetDock(top, Dock.Top);
        var tools = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        foreach (var (kind, text, tip) in new[] {
            (Tool.Pen, "Pen", "Draw freehand (P)"), (Tool.Highlighter, "Highlighter", "Highlight text (H)"),
            (Tool.Box, "Box", "Draw a box (B)"), (Tool.Arrow, "Arrow", "Draw an arrow (A)"),
            (Tool.Blur, "Blur", "Hide private details (U)"), (Tool.Crop, "Crop", "Choose the area to keep (C)") })
        {
            var button = ActionButton(text, () => SelectTool(kind)); button.ToolTip = tip;
            toolButtons[kind] = new(button); tools.Children.Add(button);
        }
        tools.Children.Add(new Border { Width = 14 });
        foreach (var (name, value) in new[] { ("Red", Color.FromRgb(229, 57, 53)), ("Yellow", Color.FromRgb(255, 214, 0)),
            ("White", Colors.White), ("Black", Colors.Black), ("Blue", Color.FromRgb(41, 121, 255)) })
        {
            var swatch = new Button { Width = 34, MinHeight = 34, Padding = new Thickness(0), ToolTip = name + " ink", Content = new Border { Width = 16, Height = 16, CornerRadius = new CornerRadius(8), Background = new SolidColorBrush(value), BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1) } };
            System.Windows.Automation.AutomationProperties.SetName(swatch, name + " ink");
            swatch.Click += (_, _) => { color = value; MarkInk(); status!.Text = name + " ink."; };
            swatches.Add((value, new(swatch))); tools.Children.Add(swatch);
        }
        MarkInk();
        top.Children.Add(tools);
        var actions = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        var undoButton = ActionButton("Undo", Undo); undoButton.ToolTip = "Undo (Ctrl+Z)"; actions.Children.Add(undoButton);
        actions.Children.Add(ActionButton("Clear", ClearAll));
        actions.Children.Add(ActionButton("Fit", () => FitToWindow()));
        actions.Children.Add(ActionButton("100%", () => SetZoom(1)));
        actions.Children.Add(new Border { Width = 14 });
        var copy = ActionButton("Copy", Copy); copy.ToolTip = "Copy to clipboard (Ctrl+C)"; actions.Children.Add(copy);
        var save = ActionButton("Save PNG…", Save); save.ToolTip = "Save as a PNG file (Ctrl+S)"; actions.Children.Add(save);
        top.Children.Add(actions);
        status = Label(image.PixelWidth + " × " + image.PixelHeight + " px. Nothing is saved until you copy or save it.");
        top.Children.Add(status);
        Body.Children.Add(top);

        var picture = new Image { Source = source, Stretch = Stretch.Fill };
        RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.HighQuality);
        surface.Width = source.PixelWidth; surface.Height = source.PixelHeight;
        surface.Children.Add(picture); surface.Children.Add(ink); surface.Children.Add(cropFrame);
        surface.LayoutTransform = zoom;
        var scroll = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = surface, Background = new SolidColorBrush(Color.FromRgb(10, 10, 10)), Focusable = false };
        Body.Children.Add(scroll);

        ink.MouseLeftButtonDown += BeginStroke;
        ink.MouseMove += ContinueStroke;
        ink.MouseLeftButtonUp += EndStroke;
        ink.Cursor = Cursors.Cross;
        PreviewKeyDown += ShortcutKeys;
        Loaded += (_, _) => { SelectTool(Tool.Pen); FitToWindow(scroll); };
    }

    // The chosen ink looks on, like the chosen tool; the others are dimmed.
    private void MarkInk() { foreach (var (value, button) in swatches) button.Set(value == color); }

    private ScrollViewer? Scroller => (Body.Children.Count > 1 ? Body.Children[1] : null) as ScrollViewer;

    private void FitToWindow(ScrollViewer? scroll = null)
    {
        scroll ??= Scroller;
        var width = Math.Max(200, (scroll?.ActualWidth ?? Width - 60) - 20);
        SetZoom(Math.Min(1, width / Math.Max(1, source.PixelWidth)));
    }

    private void SetZoom(double value) { zoom.ScaleX = zoom.ScaleY = Math.Clamp(value, 0.1, 4); }

    private void SelectTool(Tool kind)
    {
        tool = kind;
        foreach (var (key, button) in toolButtons) button.Set(key == kind);
        status.Text = kind switch
        {
            Tool.Pen => "Pen: drag to draw.",
            Tool.Highlighter => "Highlighter: drag over text.",
            Tool.Box => "Box: drag to draw a frame.",
            Tool.Arrow => "Arrow: drag from the tail to the point.",
            Tool.Blur => "Blur: drag over anything private, such as names or emails.",
            _ => "Crop: drag the area to keep. Copy and Save use only that area."
        };
    }

    private void ShortcutKeys(object sender, KeyEventArgs e)
    {
        var control = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        if (control && e.Key == Key.Z) { Undo(); e.Handled = true; }
        else if (control && e.Key == Key.C) { Copy(); e.Handled = true; }
        else if (control && e.Key == Key.S) { Save(); e.Handled = true; }
        else if (!control && Keyboard.Modifiers == ModifierKeys.None)
        {
            Tool? pick = e.Key switch { Key.P => Tool.Pen, Key.H => Tool.Highlighter, Key.B => Tool.Box, Key.A => Tool.Arrow, Key.U => Tool.Blur, Key.C => Tool.Crop, _ => null };
            if (pick is { } next) { SelectTool(next); e.Handled = true; }
        }
    }

    private void BeginStroke(object sender, MouseButtonEventArgs e)
    {
        start = Clamp(e.GetPosition(ink));
        ink.CaptureMouse();
        var brush = new SolidColorBrush(color); brush.Freeze();
        switch (tool)
        {
            case Tool.Pen:
            case Tool.Highlighter:
                var line = new Polyline { Stroke = tool == Tool.Highlighter ? new SolidColorBrush(Color.FromArgb(110, color.R, color.G, color.B)) : brush,
                    StrokeThickness = tool == Tool.Highlighter ? 18 : 4, StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
                line.Points.Add(start); drawing = line; ink.Children.Add(line); break;
            case Tool.Box:
                drawing = Place(new Rectangle { Stroke = brush, StrokeThickness = 4, RadiusX = 3, RadiusY = 3 }, new Rect(start, start)); break;
            case Tool.Arrow:
                var arrow = new Path { Stroke = brush, StrokeThickness = 4, Fill = brush, StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round };
                drawing = arrow; ink.Children.Add(arrow); break;
            case Tool.Blur:
                drawing = Place(new Rectangle { Stroke = Brushes.White, StrokeThickness = 1, StrokeDashArray = [3, 3] }, new Rect(start, start)); break;
            default:
                cropFrame.Visibility = Visibility.Visible; Position(cropFrame, new Rect(start, start)); break;
        }
    }

    private void ContinueStroke(object sender, MouseEventArgs e)
    {
        if (!ink.IsMouseCaptured) return;
        var point = Clamp(e.GetPosition(ink));
        switch (drawing)
        {
            case Polyline line: line.Points.Add(point); break;
            case Path arrow: arrow.Data = Arrow(start, point); break;
            case Rectangle rectangle: Position(rectangle, new Rect(start, point)); break;
            default: if (tool == Tool.Crop) Position(cropFrame, new Rect(start, point)); break;
        }
    }

    private void EndStroke(object sender, MouseButtonEventArgs e)
    {
        if (!ink.IsMouseCaptured) return;
        ink.ReleaseMouseCapture();
        var area = new Rect(start, Clamp(e.GetPosition(ink)));
        if (tool == Tool.Crop)
        {
            undo.Add(new CropStep(crop));
            if (area.Width < 8 || area.Height < 8) { crop = null; cropFrame.Visibility = Visibility.Collapsed; status.Text = "Crop cleared. Copy and Save use the whole picture."; }
            else { crop = area; status.Text = "Crop: " + (int)area.Width + " × " + (int)area.Height + " px kept."; }
            return;
        }
        if (drawing is null) return;
        if (tool == Tool.Blur)
        {
            ink.Children.Remove(drawing); drawing = null;
            if (area.Width < 4 || area.Height < 4) return;
            var blur = Pixelate(area);
            if (blur is null) return;
            drawing = blur; ink.Children.Add(blur);
        }
        else if (drawing is Rectangle or Path && area.Width < 3 && area.Height < 3) { ink.Children.Remove(drawing); drawing = null; return; }
        undo.Add(drawing); drawing = null;
    }

    private Point Clamp(Point point) => new(Math.Clamp(point.X, 0, source.PixelWidth), Math.Clamp(point.Y, 0, source.PixelHeight));

    private Rectangle Place(Rectangle rectangle, Rect area) { ink.Children.Add(rectangle); Position(rectangle, area); return rectangle; }

    private static void Position(FrameworkElement element, Rect area)
    {
        Canvas.SetLeft(element, area.X); Canvas.SetTop(element, area.Y);
        element.Width = area.Width; element.Height = area.Height;
    }

    private static Geometry Arrow(Point from, Point to)
    {
        var vector = to - from;
        var length = vector.Length;
        var group = new GeometryGroup();
        group.Children.Add(new LineGeometry(from, to));
        if (length < 1) return group;
        vector /= length;
        var size = Math.Min(22, Math.Max(10, length / 4));
        var normal = new Vector(-vector.Y, vector.X);
        var head = new StreamGeometry();
        using (var context = head.Open())
        {
            context.BeginFigure(to, true, true);
            context.LineTo(to - vector * size + normal * size * .55, true, true);
            context.LineTo(to - vector * size - normal * size * .55, true, true);
        }
        group.Children.Add(head);
        return group;
    }

    private Image? Pixelate(Rect area)
    {
        var pixels = new Int32Rect((int)area.X, (int)area.Y, Math.Max(1, (int)area.Width), Math.Max(1, (int)area.Height));
        if (pixels.X + pixels.Width > source.PixelWidth) pixels.Width = source.PixelWidth - pixels.X;
        if (pixels.Y + pixels.Height > source.PixelHeight) pixels.Height = source.PixelHeight - pixels.Y;
        if (pixels.Width < 1 || pixels.Height < 1) return null;
        // Shrink the area to blocks of about 12 px and draw it back with nearest-neighbour scaling.
        var crop = new CroppedBitmap(source, pixels);
        var factor = Math.Max(1d / Math.Min(pixels.Width, pixels.Height), 1d / 12);
        var small = new TransformedBitmap(crop, new ScaleTransform(factor, factor));
        var frozen = new WriteableBitmap(small); frozen.Freeze();
        var image = new Image { Source = frozen, Stretch = Stretch.Fill, Width = pixels.Width, Height = pixels.Height };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.NearestNeighbor);
        Canvas.SetLeft(image, pixels.X); Canvas.SetTop(image, pixels.Y);
        return image;
    }

    private void Undo()
    {
        if (undo.Count == 0) { status.Text = "Nothing to undo."; return; }
        var last = undo[^1]; undo.RemoveAt(undo.Count - 1);
        if (last is CropStep step)
        {
            crop = step.Previous;
            if (crop is { } area) { cropFrame.Visibility = Visibility.Visible; Position(cropFrame, area); status.Text = "Crop: " + (int)area.Width + " × " + (int)area.Height + " px kept."; }
            else { cropFrame.Visibility = Visibility.Collapsed; status.Text = "Crop undone. Copy and Save use the whole picture."; }
        }
        else if (last is UIElement mark) ink.Children.Remove(mark);
    }

    private void ClearAll()
    {
        foreach (var item in undo.OfType<UIElement>()) ink.Children.Remove(item);
        undo.Clear(); crop = null; cropFrame.Visibility = Visibility.Collapsed;
        status.Text = "Cleared. The original screenshot is back.";
    }

    internal BitmapSource Render()
    {
        var size = new Rect(0, 0, source.PixelWidth, source.PixelHeight);
        var target = new RenderTargetBitmap(source.PixelWidth, source.PixelHeight, 96, 96, PixelFormats.Pbgra32);
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.DrawImage(source, size);
            // Absolute viewbox: the zoom shown on screen never changes the saved pixels.
            context.DrawRectangle(new VisualBrush(ink) { Stretch = Stretch.Fill, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = size }, null, size);
        }
        target.Render(visual);
        BitmapSource result = target;
        if (crop is { } area)
        {
            var x = (int)area.X; var y = (int)area.Y;
            var pixels = new Int32Rect(x, y, Math.Min((int)area.Width, source.PixelWidth - x), Math.Min((int)area.Height, source.PixelHeight - y));
            if (pixels.Width > 0 && pixels.Height > 0) result = new CroppedBitmap(target, pixels);
        }
        result.Freeze();
        return result;
    }

    private void Copy()
    {
        try { Clipboard.SetImage(Render()); status.Text = "Copied. Paste it anywhere with Ctrl+V."; }
        catch (ExternalException) { status.Text = "The clipboard is busy. Try Copy again."; }
    }

    private void Save()
    {
        var picker = new SaveFileDialog
        {
            Title = "Save screenshot", Filter = "PNG image (*.png)|*.png", DefaultExt = ".png", AddExtension = true,
            FileName = suggestedName + ".png", OverwritePrompt = true,
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)
        };
        if (picker.ShowDialog(this) != true) return;
        try
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(Render()));
            using var stream = new FileStream(picker.FileName, FileMode.Create, FileAccess.Write, FileShare.None);
            encoder.Save(stream);
            status.Text = "Saved to " + picker.FileName;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
        { status.Text = "Could not save: " + error.Message; }
    }
}
