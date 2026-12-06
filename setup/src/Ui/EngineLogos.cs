using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace CorionSetup;

/// <summary>
/// The two engine marks, drawn as vectors on a 100×100 canvas so they stay sharp at any DPI
/// and sit straight on the card with no tile or frame:
///   5.0-Rust      Rust's gear ring with five inward pins and a slab-serif R, in chalk white.
///   5.0-Chromium  Chromium's three-part ring around a centre dot, in its three blues.
/// </summary>
public partial class MainWindow
{
    private static readonly Color Chalk = Color.FromRgb(0xF2, 0xED, 0xE6);

    private void BuildEngineLogos()
    {
        RustLogo.Child = RustMark();
        ChromiumLogo.Child = ChromiumMark();
    }

    private static Canvas RustMark()
    {
        var c = new Point(50, 50);
        Point At(double r, double deg) => new(c.X + r * Math.Cos(deg * Math.PI / 180), c.Y + r * Math.Sin(deg * Math.PI / 180));

        // Ring with 32 small teeth.
        const int teeth = 32;
        var ring = new PathFigure { IsClosed = true, IsFilled = true };
        var step = 360.0 / teeth;
        for (var k = 0; k < teeth; k++)
        {
            var a = k * step - 90;
            var pts = new[] { At(43.5, a), At(43.5, a + step * 0.25), At(48.5, a + step * 0.36), At(48.5, a + step * 0.64), At(43.5, a + step * 0.75) };
            if (k == 0) ring.StartPoint = pts[0];
            for (var i = k == 0 ? 1 : 0; i < pts.Length; i++) ring.Segments.Add(new LineSegment(pts[i], true));
        }
        Geometry shape = new PathGeometry(new[] { ring });
        shape = Geometry.Combine(shape, new EllipseGeometry(c, 36.5, 36.5), GeometryCombineMode.Exclude, null);

        // Five pins pointing in from the ring, each with a small hole.
        for (var k = 0; k < 5; k++)
        {
            var a = -90 + k * 72;
            var pin = new PathFigure { StartPoint = At(38, a - 8.5), IsClosed = true, IsFilled = true };
            pin.Segments.Add(new LineSegment(At(29.5, a), true));
            pin.Segments.Add(new LineSegment(At(38, a + 8.5), true));
            shape = Geometry.Combine(shape, new PathGeometry(new[] { pin }), GeometryCombineMode.Union, null);
            shape = Geometry.Combine(shape, new EllipseGeometry(At(34.2, a), 1.9, 1.9), GeometryCombineMode.Exclude, null);
        }

        // The R: heavy slab serif, centred optically a touch left and down like the original.
        var text = new FormattedText("R", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Georgia"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal), 50, Brushes.White, 1.0);
        var r = text.BuildGeometry(new Point(0, 0));
        var b = r.Bounds;
        r.Transform = new TranslateTransform(c.X - b.Width / 2 - b.X - 0.5, c.Y - b.Height / 2 - b.Y + 0.5);
        shape = Geometry.Combine(shape, r, GeometryCombineMode.Union, null);
        shape.Freeze();

        var canvas = new Canvas { Width = 100, Height = 100 };
        canvas.Children.Add(new Path { Data = shape, Fill = new SolidColorBrush(Chalk) });
        return canvas;
    }

    private static Canvas ChromiumMark()
    {
        // Three regions, each bounded by a line tangent to the inner circle, like the real mark.
        const double outer = 49, inner = 24.5, dot = 19.5;
        var c = new Point(50, 50);
        Point At(double r, double deg) => new(c.X + r * Math.Cos(deg * Math.PI / 180), c.Y + r * Math.Sin(deg * Math.PI / 180));
        var offset = Math.Acos(inner / outer) * 180 / Math.PI; // 60° when inner = outer / 2
        // Top darkest, bottom-left middle, right lightest.
        var colors = new[] { Color.FromRgb(0x4C, 0x8D, 0xF6), Color.FromRgb(0x2A, 0x6C, 0xE0), Color.FromRgb(0x8A, 0xB8, 0xFA) };

        var canvas = new Canvas { Width = 100, Height = 100 };
        for (var k = 0; k < 3; k++)
        {
            var t0 = k * 120.0; var t1 = t0 + 120;
            var f = new PathFigure { StartPoint = At(inner, t0), IsClosed = true, IsFilled = true };
            f.Segments.Add(new LineSegment(At(outer, t0 + offset), true));
            f.Segments.Add(new ArcSegment(At(outer, t1 + offset), new Size(outer, outer), 0, false, SweepDirection.Clockwise, true));
            f.Segments.Add(new LineSegment(At(inner, t1), true));
            f.Segments.Add(new ArcSegment(At(inner, t0), new Size(inner, inner), 0, false, SweepDirection.Counterclockwise, true));
            var g = new PathGeometry(new[] { f });
            g.Freeze();
            canvas.Children.Add(new Path { Data = g, Fill = new SolidColorBrush(colors[k]) });
        }
        // The gap ring is left open so the card shows through: the mark sits in the UI, not on a sticker.
        var centre = new Ellipse { Width = dot * 2, Height = dot * 2, Fill = new SolidColorBrush(Color.FromRgb(0x3B, 0x7B, 0xEA)) };
        Canvas.SetLeft(centre, c.X - dot); Canvas.SetTop(centre, c.Y - dot);
        canvas.Children.Add(centre);
        return canvas;
    }
}
