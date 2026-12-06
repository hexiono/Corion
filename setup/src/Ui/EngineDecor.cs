using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace CorionSetup;

/// <summary>
/// Each engine card has a small hand-animated character in its corner, drawn in that engine's own style.
///   5.0-Rust      Ferris, Rust's orange crab (public domain mascot): scuttles sideways, stops,
///                 blinks, snaps his claws, scuttles back.
///   5.0-Chromium  a Chromium-blue globe (the web) turning, with a little browser tab orbiting it.
/// Both are drawn frame by frame at 12 drawings a second ("on twos"), every drawing slightly
/// different (line boil), instead of smooth tweens. Clipped to the card; brighter when picked.
/// </summary>
public partial class MainWindow
{
    private static readonly Color FerrisOrange = Color.FromRgb(0xF2, 0x6A, 0x2E);
    private static readonly Color FerrisDark = Color.FromRgb(0xA8, 0x3E, 0x12);
    private static readonly Color Ice = Color.FromRgb(0x8C, 0xC4, 0xFF);
    private static readonly Color Blue = Color.FromRgb(0x4C, 0x8D, 0xF6);

    private readonly DispatcherTimer _artTimer = new() { Interval = TimeSpan.FromMilliseconds(83) };
    private int _art;

    private void BuildEngineDecor()
    {
        RustDeco.SizeChanged += (_, _) => DrawArt();
        ChromiumDeco.SizeChanged += (_, _) => DrawArt();
        _artTimer.Tick += (_, _) =>
        {
            if (_current != EnginePanel) return; // not seen elsewhere
            _art++;
            DrawArt();
        };
        if (_motion) _artTimer.Start();
        UpdateDecorState();
    }

    private void UpdateDecorState()
    {
        Brighten(RustDeco, RustCard.IsChecked == true);
        Brighten(ChromiumDeco, ChromiumCard.IsChecked == true);
    }

    private void Brighten(Canvas deco, bool on)
    {
        var to = on ? 0.95 : 0.45;
        if (_motion) deco.BeginAnimation(OpacityProperty, new DoubleAnimation(to, Ms(400)));
        else deco.Opacity = to;
    }

    private void DrawArt()
    {
        DrawFerris();
        DrawGlobe();
    }

    private static void Prepare(Canvas deco)
    {
        deco.Children.Clear();
        deco.Clip = new RectangleGeometry(new Rect(0, 0, deco.ActualWidth, deco.ActualHeight), 12, 12);
    }

    // ================= 5.0-Rust: Ferris =================

    // The loop, in drawings: walk right, stop and blink, snap claws twice, walk back, rest.
    private const int FerrisLoop = 104;

    private void DrawFerris()
    {
        var w = RustDeco.ActualWidth; var h = RustDeco.ActualHeight;
        if (w <= 0 || h <= 0) return;
        Prepare(RustDeco);
        RustDeco.Children.Add(Glow(w - 70, h - 30, 140, FerrisOrange, 0x2C));

        var f = _art % FerrisLoop;
        double x; int legs; bool blink = false; double claw = 0.35; double bob = 0;
        // Each step moves 3 px and is held for one drawing: a sideways scuttle, not a glide.
        if (f < 28) { x = f * 3; legs = f % 4; bob = legs % 2 == 0 ? 0 : -1.5; }
        else if (f < 52)
        {
            x = 84; legs = 0;
            var g = f - 28;
            blink = g is 6 or 7;                                   // blink
            if (g >= 12 && g < 24) claw = (g / 2) % 2 == 0 ? 0.05 : 0.6; // snap, snap, snap
            if (g >= 11 && g < 24) bob = -1;                      // a little lift while snapping
        }
        else if (f < 80) { x = 84 - (f - 52) * 3; legs = (f - 52) % 4; bob = legs % 2 == 0 ? 0 : -1.5; }
        else { x = 0; legs = 0; blink = f is 92 or 93; }

        var random = new Random(_art / 3 * 7 + 1); // boil: a new drawing of the same pose every 3 frames
        var crab = Ferris(legs, claw, blink, random);
        var scale = 0.95;
        crab.RenderTransform = new ScaleTransform(scale, scale);
        Canvas.SetLeft(crab, w - 230 + x);
        Canvas.SetTop(crab, h - 86 * scale - 4 + bob);
        RustDeco.Children.Add(new Ellipse { Width = 90, Height = 7, Fill = new SolidColorBrush(Color.FromArgb(0x55, 0, 0, 0)), Margin = new Thickness(w - 230 + x + 13, h - 10, 0, 0) });
        RustDeco.Children.Add(crab);
    }

    /// <summary>Ferris on a 110×86 box, feet on y=84. Legs: 4-drawing scuttle cycle. Claw: 0 shut … 0.6 wide.</summary>
    private static Canvas Ferris(int legPhase, double clawOpen, bool blink, Random random)
    {
        double J(double a = 0.9) => (random.NextDouble() - 0.5) * a;
        var canvas = new Canvas { Width = 110, Height = 86 };
        var stroke = new SolidColorBrush(FerrisDark);

        // Legs first (behind the shell): three a side, alternating lift.
        var legGeo = new StreamGeometry();
        using (var g = legGeo.Open())
        {
            for (var side = -1; side <= 1; side += 2)
            {
                for (var i = 0; i < 3; i++)
                {
                    var lifted = (i + legPhase + (side > 0 ? 1 : 0)) % 2 == 0;
                    var hipX = 55 + side * (14 + i * 9);
                    var hip = new Point(hipX + J(), 62 + i * 2);
                    var knee = new Point(hipX + side * (13 + i * 2) + J(), (lifted ? 60 : 64) + i * 2 + J());
                    var foot = new Point(hipX + side * (17 + i * 3) + J(), lifted ? 78 : 84);
                    g.BeginFigure(hip, false, false);
                    g.LineTo(knee, true, true);
                    g.LineTo(foot, true, true);
                }
            }
        }
        canvas.Children.Add(new Path { Data = legGeo, Stroke = stroke, StrokeThickness = 3.2, StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });

        // Arms and claws.
        for (var side = -1; side <= 1; side += 2)
        {
            var shoulder = new Point(55 + side * 34, 50);
            var elbow = new Point(55 + side * 48 + J(), 40 + J());
            var wrist = new Point(55 + side * 50 + J(), 27 + J());
            var arm = new StreamGeometry();
            using (var g = arm.Open()) { g.BeginFigure(shoulder, false, false); g.LineTo(elbow, true, true); g.LineTo(wrist, true, true); }
            canvas.Children.Add(new Path { Data = arm, Stroke = stroke, StrokeThickness = 3.4, StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
            canvas.Children.Add(Claw(wrist, side, clawOpen, random));
        }

        // Shell: a wide dome with a row of rounded spikes on top, flatter underneath.
        var shell = new PathFigure { IsClosed = true, IsFilled = true };
        const double cx = 55, cy = 52, rx = 38, ry = 24;
        var spikes = 9;
        for (var i = 0; i <= spikes * 2; i++)
        {
            var a = Math.PI + i * Math.PI / (spikes * 2);
            var r = i % 2 == 1 && i > 1 && i < spikes * 2 - 1 ? 1.13 : 1.0;
            var p = new Point(cx + rx * r * Math.Cos(a) + J(0.7), cy + ry * r * Math.Sin(a) + J(0.7));
            if (i == 0) shell.StartPoint = p; else shell.Segments.Add(new LineSegment(p, true) { IsSmoothJoin = true });
        }
        shell.Segments.Add(new BezierSegment(new Point(cx + rx + 2, cy + 14), new Point(cx - rx - 2, cy + 14), new Point(cx - rx + J(), cy + J()), true));
        canvas.Children.Add(new Path
        {
            Data = new PathGeometry(new[] { shell }),
            Fill = new SolidColorBrush(FerrisOrange),
            Stroke = stroke,
            StrokeThickness = 2,
            StrokeLineJoin = PenLineJoin.Round,
        });

        // Eyes on stalks, and his smile.
        for (var side = -1; side <= 1; side += 2)
        {
            var baseP = new Point(cx + side * 9, 34);
            var eye = new Point(cx + side * 11 + J(0.6), 22 + J(0.6));
            canvas.Children.Add(Line(baseP, eye, stroke, 2.4));
            if (blink)
            {
                canvas.Children.Add(Line(new Point(eye.X - 4.5, eye.Y), new Point(eye.X + 4.5, eye.Y), new SolidColorBrush(Color.FromRgb(0x20, 0x14, 0x0E)), 2.2));
            }
            else
            {
                canvas.Children.Add(Dot(eye, 5.2, Brushes.White, stroke, 1.4));
                canvas.Children.Add(Dot(new Point(eye.X + side * 0.8, eye.Y + 0.6), 2.6, new SolidColorBrush(Color.FromRgb(0x20, 0x14, 0x0E)), null, 0));
            }
        }
        var smile = new PathGeometry(new[] { new PathFigure(new Point(cx - 7, 49 + J(0.5)), new[] { new QuadraticBezierSegment(new Point(cx, 55 + J(0.6)), new Point(cx + 7, 49 + J(0.5)), true) }, false) });
        canvas.Children.Add(new Path { Data = smile, Stroke = new SolidColorBrush(Color.FromRgb(0x20, 0x14, 0x0E)), StrokeThickness = 2, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
        return canvas;
    }

    /// <summary>A pincer: a fat lower jaw and a thinner upper jaw that opens by <paramref name="open"/> radians.</summary>
    private static Path Claw(Point at, int side, double open, Random random)
    {
        double J() => (random.NextDouble() - 0.5) * 0.8;
        Point Rot(double dx, double dy, double angle) => new(at.X + side * (dx * Math.Cos(angle) - dy * Math.Sin(angle)), at.Y + dx * Math.Sin(angle) + dy * Math.Cos(angle));
        const double baseAngle = -1.75; // claws point up and a little out (mirrored per side by Rot)
        var g = new GeometryGroup();
        // lower jaw
        var lower = new PathFigure { StartPoint = Rot(0, 3, baseAngle), IsClosed = true };
        lower.Segments.Add(new BezierSegment(Rot(6, 9 + J(), baseAngle), Rot(16, 7, baseAngle), Rot(19 + J(), 1, baseAngle), true));
        lower.Segments.Add(new BezierSegment(Rot(13, 1, baseAngle), Rot(6, -1, baseAngle), Rot(0, -2, baseAngle), true));
        g.Children.Add(new PathGeometry(new[] { lower }));
        // upper jaw, hinged at the wrist
        var a = baseAngle - open;
        var upper = new PathFigure { StartPoint = Rot(1, -1, a), IsClosed = true };
        upper.Segments.Add(new BezierSegment(Rot(6, -7 + J(), a), Rot(13, -6, a), Rot(16 + J(), -1, a), true));
        upper.Segments.Add(new BezierSegment(Rot(11, -2, a), Rot(6, 0, a), Rot(1, 1, a), true));
        g.Children.Add(new PathGeometry(new[] { upper }));
        return new Path { Data = g, Fill = new SolidColorBrush(FerrisOrange), Stroke = new SolidColorBrush(FerrisDark), StrokeThickness = 1.8, StrokeLineJoin = PenLineJoin.Round };
    }

    // ================= 5.0-Chromium: the globe =================

    private void DrawGlobe()
    {
        var w = ChromiumDeco.ActualWidth; var h = ChromiumDeco.ActualHeight;
        if (w <= 0 || h <= 0) return;
        Prepare(ChromiumDeco);
        var c = new Point(w - 66, h - 22);
        const double r = 60;
        ChromiumDeco.Children.Add(Glow(c.X, c.Y, 150, Ice, 0x2A));
        var random = new Random(_art / 3 * 11 + 5);
        double J(double a = 1.0) => (random.NextDouble() - 0.5) * a;

        // The tab's orbit: a tilted ellipse. Its position steps 6° a drawing.
        var orbitAngle = (_art * 6) % 360 * Math.PI / 180;
        const double ox = 1.42 * r, oy = 0.34 * r, tilt = -16 * Math.PI / 180;
        Point OnOrbit(double a)
        {
            double x = ox * Math.Cos(a), y = oy * Math.Sin(a);
            return new Point(c.X + x * Math.Cos(tilt) - y * Math.Sin(tilt), c.Y + x * Math.Sin(tilt) + y * Math.Cos(tilt));
        }
        var behind = Math.Sin(orbitAngle) < 0;
        var orbit = new StreamGeometry();
        using (var g = orbit.Open())
        {
            g.BeginFigure(OnOrbit(0), false, true);
            for (var i = 1; i <= 48; i++) g.LineTo(OnOrbit(i * Math.PI * 2 / 48 + J(0.01)), true, true);
        }
        ChromiumDeco.Children.Add(new Path { Data = orbit, Stroke = new SolidColorBrush(Color.FromArgb(0x55, Ice.R, Ice.G, Ice.B)), StrokeThickness = 1.2, StrokeDashArray = new DoubleCollection { 3, 4 } });
        var tab = BrowserTab(OnOrbit(orbitAngle), behind, random);
        if (behind) ChromiumDeco.Children.Add(tab);

        // Globe body.
        ChromiumDeco.Children.Add(new Ellipse
        {
            Width = 2 * r, Height = 2 * r, Margin = new Thickness(c.X - r + J(), c.Y - r + J(), 0, 0),
            Fill = new RadialGradientBrush(Color.FromArgb(0x66, 0x2A, 0x6C, 0xE0), Color.FromArgb(0x22, 0x2A, 0x6C, 0xE0)) { GradientOrigin = new Point(0.35, 0.3), Center = new Point(0.4, 0.35) },
            Stroke = new SolidColorBrush(Color.FromArgb(0xC0, Blue.R, Blue.G, Blue.B)), StrokeThickness = 2,
        });

        // Meridians turn 5° a drawing; each is the front half of an ellipse.
        var lines = new StreamGeometry();
        using (var g = lines.Open())
        {
            var spin = _art * 5 % 30;
            for (var k = 0; k < 6; k++)
            {
                var lon = (spin + k * 30) * Math.PI / 180; // 0..180°
                var bulge = r * Math.Cos(lon);
                if (Math.Abs(bulge) < 1.5) { g.BeginFigure(new Point(c.X + J(), c.Y - r), false, false); g.LineTo(new Point(c.X + J(), c.Y + r), true, true); continue; }
                g.BeginFigure(new Point(c.X + J(0.6), c.Y - r), false, false);
                g.ArcTo(new Point(c.X + J(0.6), c.Y + r), new Size(Math.Abs(bulge) + J(0.8), r), 0, false, bulge > 0 ? SweepDirection.Clockwise : SweepDirection.Counterclockwise, true, true);
            }
            // Latitudes: gentle curves (the globe leans toward us a little).
            foreach (var lat in new[] { -50.0, -22, 0, 22, 50 })
            {
                var y = c.Y + r * Math.Sin(lat * Math.PI / 180);
                var half = r * Math.Cos(lat * Math.PI / 180);
                g.BeginFigure(new Point(c.X - half, y + J(0.6)), false, false);
                g.QuadraticBezierTo(new Point(c.X, y + half * 0.16 + J()), new Point(c.X + half, y + J(0.6)), true, true);
            }
        }
        ChromiumDeco.Children.Add(new Path { Data = lines, Stroke = new SolidColorBrush(Color.FromArgb(0x90, Ice.R, Ice.G, Ice.B)), StrokeThickness = 1.3, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });

        if (!behind) ChromiumDeco.Children.Add(tab);
    }

    /// <summary>A small browser tab (page with a tab on top) riding the orbit; smaller and dimmer behind the globe.</summary>
    private static UIElement BrowserTab(Point at, bool behind, Random random)
    {
        double J() => (random.NextDouble() - 0.5) * 0.7;
        var s = behind ? 0.75 : 1.0;
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            // page
            c.BeginFigure(new Point(-13 + J(), -6 + J()), true, true);
            c.LineTo(new Point(13 + J(), -6 + J()), true, true);
            c.LineTo(new Point(13 + J(), 11 + J()), true, true);
            c.LineTo(new Point(-13 + J(), 11 + J()), true, true);
            // tab
            c.BeginFigure(new Point(-12 + J(), -6), true, true);
            c.LineTo(new Point(-10 + J(), -11 + J()), true, true);
            c.LineTo(new Point(0 + J(), -11 + J()), true, true);
            c.LineTo(new Point(2 + J(), -6), true, true);
        }
        var lines = new StreamGeometry();
        using (var c = lines.Open())
        {
            c.BeginFigure(new Point(-8, 0 + J()), false, false); c.LineTo(new Point(8 + J(), 0), true, true);
            c.BeginFigure(new Point(-8, 5 + J()), false, false); c.LineTo(new Point(3 + J(), 5), true, true);
        }
        var canvas = new Canvas { Opacity = behind ? 0.45 : 1, RenderTransform = new TransformGroup { Children = { new ScaleTransform(s, s), new TranslateTransform(at.X, at.Y) } } };
        canvas.Children.Add(new Path { Data = g, Fill = new SolidColorBrush(Color.FromRgb(0xE8, 0xF0, 0xFE)), Stroke = new SolidColorBrush(Blue), StrokeThickness = 1.6, StrokeLineJoin = PenLineJoin.Round });
        canvas.Children.Add(new Path { Data = lines, Stroke = new SolidColorBrush(Blue), StrokeThickness = 1.6, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
        return canvas;
    }

    // ================= shared =================

    private static Path Line(Point a, Point b, Brush brush, double thickness) => new()
    {
        Data = new LineGeometry(a, b), Stroke = brush, StrokeThickness = thickness, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
    };

    private static Path Dot(Point centre, double radius, Brush fill, Brush stroke, double thickness) => new()
    {
        Data = new EllipseGeometry(centre, radius, radius), Fill = fill, Stroke = stroke, StrokeThickness = thickness,
    };

    private static Ellipse Glow(double cx, double cy, double radius, Color color, byte alpha)
    {
        var glow = new Ellipse
        {
            Width = radius * 2, Height = radius * 2,
            Fill = new RadialGradientBrush(new GradientStopCollection
            {
                new GradientStop(Color.FromArgb(alpha, color.R, color.G, color.B), 0),
                new GradientStop(Color.FromArgb(0, color.R, color.G, color.B), 1),
            }),
        };
        Canvas.SetLeft(glow, cx - radius); Canvas.SetTop(glow, cy - radius);
        return glow;
    }
}
