using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Path = System.Windows.Shapes.Path;

namespace Corion.Shell;

/// <summary>
/// A small cave wall the caveman acts on (1 Dec 2026): downloads, Shield, profiles, music, the sleeping tab.
/// Drawn on twos, 12 drawings a second, and only while it is on screen and motion is on; otherwise one still drawing.
/// </summary>
public sealed class CaveStage : Canvas
{
    internal static readonly Brush Ochre = Solid("#D98D5C"), OchreDark = Solid("#A7562F"), Cream = Solid("#EFE5C8"), Ember = Solid("#EC8A42"), FlameCore = Solid("#F7C55A"), StoneGrey = Solid("#8E867B"), Dark = Solid("#CC14100D"), Shadow = Solid("#70000000");
    private readonly DispatcherTimer timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(1000.0 / 12) };
    private readonly Action<CaveStage> draw;
    private bool moving = true;

    internal CaveStage(double width, double height, double ground, Action<CaveStage> draw, string? painting = "bhimbetka-hunt.jpg")
    {
        Width = width; Height = height; Ground = ground; this.draw = draw; ClipToBounds = true; IsHitTestVisible = false;
        if (painting is not null) Background = Wall(painting);
        timer.Tick += (_, _) => { Tick++; Redraw(); };
        IsVisibleChanged += (_, _) => Update();
        Unloaded += (_, _) => timer.Stop();
        Loaded += (_, _) => Update();
    }

    internal double Ground { get; }
    internal int Tick { get; set; }
    /// <summary>The drawing is held for two ticks.</summary>
    internal int Two => Tick / 2;
    internal double ManScale { get; init; } = .7;
    internal bool Moving { get => moving; set { moving = value; Update(); } }

    private void Update()
    {
        if (moving && IsVisible && ShellMotion.Enabled && !ShellMotion.GetReduceMotion(this)) { if (!timer.IsEnabled) timer.Start(); }
        else timer.Stop();
        if (IsVisible) Redraw();
    }

    internal void Redraw() { Children.Clear(); draw(this); }

    internal void Add(UIElement element, double x, double y) { SetLeft(element, x); SetTop(element, y); Children.Add(element); }

    internal void Man(CavePose pose, double feetX, double lift = 0, bool left = false, double? scale = null)
    {
        var size = scale ?? ManScale;
        Add(new Ellipse { Width = 78 * size, Height = 10 * size, Fill = Shadow }, feetX - 39 * size, Ground - 5 * size);
        var art = new Image { Source = Dressed(pose, left), Width = CaveMan.Frame.Width * size, Height = CaveMan.Frame.Height * size, Stretch = Stretch.Fill };
        RenderOptions.SetBitmapScalingMode(art, BitmapScalingMode.HighQuality);
        Add(art, feetX + CaveMan.Frame.Left * size, Ground + CaveMan.Frame.Top * size - lift);
    }

    /// <summary>His furs and hair on this stage; null keeps the usual ones. Every profile's caveman wears its own.</summary>
    internal (Brush Fur, Brush Mark, Brush Hair)? Furs { get; init; }
    internal ImageSource Picture(CavePose pose, bool left = false) => Dressed(pose, left);

    private ImageSource Dressed(CavePose pose, bool left)
    {
        if (Furs is not { } worn) return CaveMan.Draw(pose, left);
        var usual = (CaveMan.Fur, CaveMan.FurMark, CaveMan.Hair);
        (CaveMan.Fur, CaveMan.FurMark, CaveMan.Hair) = worn;
        try { return CaveMan.Draw(pose, left); }
        finally { (CaveMan.Fur, CaveMan.FurMark, CaveMan.Hair) = usual; }
    }

    internal static readonly (Brush Fur, Brush Mark, Brush Hair)[] Wardrobe =
    [
        (CaveMan.Fur, CaveMan.FurMark, CaveMan.Hair),
        (Solid("#7C7F86"), Solid("#3E4046"), Solid("#2E2622")),
        (Solid("#C9A368"), Solid("#8A6228"), Solid("#A8642E")),
        (Solid("#5B4236"), Solid("#2C1D16"), Solid("#8D8579")),
        (Solid("#D8CDB8"), Solid("#9B8C70"), Solid("#4B3222")),
        (Solid("#8C3F2C"), Solid("#4A1C12"), Solid("#1F1A17")),
    ];

    internal void Fire(double x, double size, double flame = 1)
    {
        var random = new Random(Two * 13 + 3 + (int)x);
        double J(double range) => (random.NextDouble() - .5) * range;
        Add(new Path { Data = Geometry.Parse("M0,10 L60,0 M0,0 L60,10 M8,13 L52,12"), Stroke = CaveMan.Wood, StrokeThickness = 5, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, RenderTransform = new ScaleTransform(size, size) }, x - 30 * size, Ground - 10 * size);
        if (flame <= 0) return;
        foreach (var (dx, part, brush) in new[] { (-13.0, .68, Ember), (13.0, .74, Ember), (0.0, 1.0, Ember), (0.0, .55, FlameCore) })
        {
            var high = (20 + 60 * flame) * part * size; var at = x + dx * size; var wide = 17 * size * (part < .6 ? .6 : 1);
            var tip = new Point(at + J(9 * size), Ground - 4 - high + J(8 * size));
            var shape = new PathFigure { StartPoint = new Point(at - wide, Ground - 3), IsClosed = true };
            shape.Segments.Add(new BezierSegment(new Point(at - wide - 3, Ground - high * .45), new Point(tip.X - 5, tip.Y + high * .3), tip, true));
            shape.Segments.Add(new BezierSegment(new Point(tip.X + 5, tip.Y + high * .3), new Point(at + wide + 3, Ground - high * .45), new Point(at + wide, Ground - 3), true));
            Children.Add(new Path { Data = new PathGeometry([shape]), Fill = brush });
        }
    }

    /// <summary>One rough stone, the same shape every time for the same seed.</summary>
    internal static Polygon Rock(int seed, double size, Brush fill)
    {
        var random = new Random(seed * 31 + 7);
        var points = new PointCollection();
        for (var i = 0; i < 7; i++)
        {
            var angle = i * Math.PI * 2 / 7; var far = size / 2 * (.72 + random.NextDouble() * .34);
            points.Add(new Point(size / 2 + Math.Cos(angle) * far, size / 2 + Math.Sin(angle) * far * .82));
        }
        return new Polygon { Points = points, Fill = fill, Stroke = Solid("#66000000"), StrokeThickness = 1, StrokeLineJoin = PenLineJoin.Round };
    }

    /// <summary>A rounded Border does not clip its children, so the floor drawn inside would keep square corners.</summary>
    internal static void RoundCorners(System.Windows.Controls.Border wall)
    {
        void Cut() => wall.Clip = wall.ActualWidth > 0
            ? new RectangleGeometry(new Rect(0, 0, wall.ActualWidth, wall.ActualHeight), wall.CornerRadius.TopLeft, wall.CornerRadius.TopLeft) : null;
        wall.SizeChanged += (_, _) => Cut();
        Cut(); // The Shield dropdown is already laid out when its wall is first made.
    }

    internal static double Ease(double k) { k = Math.Clamp(k, 0, 1); return 1 - Math.Pow(1 - k, 3); }
    private static Brush Solid(string hex) { var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); brush.Freeze(); return brush; }

    private static readonly Dictionary<string, Brush> walls = [];
    internal static Brush Wall(string file)
    {
        if (walls.TryGetValue(file, out var known)) return known;
        try
        {
            var image = new BitmapImage();
            image.BeginInit(); image.UriSource = new Uri(System.IO.Path.Combine(AppContext.BaseDirectory, "assets", "backgrounds", file)); image.CacheOption = BitmapCacheOption.OnLoad; image.DecodePixelWidth = 480; image.EndInit(); image.Freeze();
            var dim = new DrawingGroup();
            dim.Children.Add(new ImageDrawing(image, new Rect(0, 0, 480, 480.0 * image.PixelHeight / image.PixelWidth)));
            dim.Children.Add(new GeometryDrawing(Solid("#6E0C0907"), null, new RectangleGeometry(new Rect(0, 0, 480, 480.0 * image.PixelHeight / image.PixelWidth))));
            dim.Freeze();
            var brush = new DrawingBrush(dim) { Stretch = Stretch.UniformToFill };
            brush.Freeze();
            return walls[file] = brush;
        }
        catch (Exception error) when (error is System.IO.IOException or NotSupportedException) { return Dark; }
    }

    /// <summary>The same scene small, for the tab itself.</summary>
    private static ImageSource? sleepingMark;
    public static ImageSource SleepingMark
    {
        get
        {
            if (sleepingMark is not null) return sleepingMark;
            var group = new DrawingGroup();
            group.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, 150, 96))));
            group.Children.Add(new ImageDrawing(CaveMan.Draw(CavePoses.Slump()), new Rect(-14, 96 + CaveMan.Frame.Top, CaveMan.Frame.Width, CaveMan.Frame.Height)));
            var wood = new Pen(CaveMan.Wood, 9) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            group.Children.Add(new GeometryDrawing(null, wood, Geometry.Parse("M100,92 L146,82 M100,82 L146,92")));
            group.Children.Add(new GeometryDrawing(Ember, null, Geometry.Parse("M110,84 C106,70 120,66 122,52 C132,64 140,70 134,84 Z")));
            group.Children.Add(new GeometryDrawing(FlameCore, null, new EllipseGeometry(new Point(122, 79), 6, 7)));
            group.Freeze();
            var image = new DrawingImage(group); image.Freeze();
            return sleepingMark = image;
        }
    }

    /// <summary>For the sleeping tab's card: he is slumped by a fire that has burnt down.</summary>
    private static ImageSource? sleeping;
    public static ImageSource Sleeping
    {
        get
        {
            if (sleeping is not null) return sleeping;
            var group = new DrawingGroup();
            group.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, 300, 120))));
            var man = CaveMan.Draw(CavePoses.Slump());
            group.Children.Add(new ImageDrawing(man, new Rect(70, 112 + CaveMan.Frame.Top * .66, CaveMan.Frame.Width * .66, CaveMan.Frame.Height * .66)));
            var wood = new Pen(CaveMan.Wood, 4) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            group.Children.Add(new GeometryDrawing(null, wood, Geometry.Parse("M184,112 L222,104 M184,104 L222,112")));
            group.Children.Add(new GeometryDrawing(Ember, null, Geometry.Parse("M196,105 C194,98 202,97 203,90 C208,97 212,99 209,106 Z")));
            group.Children.Add(new GeometryDrawing(FlameCore, null, new EllipseGeometry(new Point(203, 103), 3, 4)));
            var ink = new Pen(Cream, 2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            group.Children.Add(new GeometryDrawing(null, ink, Geometry.Parse("M150,44 L158,44 L150,54 L158,54 M164,26 L174,26 L164,38 L174,38 M181,8 L193,8 L181,22 L193,22")));
            group.Freeze();
            var image = new DrawingImage(group); image.Freeze();
            return sleeping = image;
        }
    }
}
