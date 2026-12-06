// Shared with Corion-Setup-5/src/Ui (same file, namespace changed). Keep both in step.
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

namespace Corion.Shell;

/// <summary>Things a caveman can hold.</summary>
public enum CaveTool { None, Club, Spear, Stone, Slab, Brush, Torch }

/// <summary>
/// One posture of the caveman. Angles in degrees. Limbs: 0 = hanging straight down, positive = swung toward
/// the way he faces. Elbow/knee angles are relative to the upper part (elbows bend forward = positive,
/// knees bend backward = negative). Lean: torso tilt from upright, positive = forward.
/// </summary>
public sealed class CavePose
{
    public double Lean, Head, HipDrop, Rise;
    public double BackArm = -10, BackElbow = 20, FrontArm = 12, FrontElbow = 25;
    public double BackLeg = -6, BackKnee = -4, FrontLeg = 6, FrontKnee = -4;
    public double ToolAngle; // tool direction relative to the front forearm
    public CaveTool Tool;
    public bool ToolInBackHand;

    public CavePose Clone() => (CavePose)MemberwiseClone();

    /// <summary>Blend two poses (for in-betweens). Tool settings come from the nearer one.</summary>
    public static CavePose Lerp(CavePose a, CavePose b, double t)
    {
        double L(double x, double y) => x + (y - x) * t;
        var p = (t < 0.5 ? a : b).Clone();
        p.Lean = L(a.Lean, b.Lean); p.Head = L(a.Head, b.Head); p.HipDrop = L(a.HipDrop, b.HipDrop); p.Rise = L(a.Rise, b.Rise);
        p.BackArm = L(a.BackArm, b.BackArm); p.BackElbow = L(a.BackElbow, b.BackElbow);
        p.FrontArm = L(a.FrontArm, b.FrontArm); p.FrontElbow = L(a.FrontElbow, b.FrontElbow);
        p.BackLeg = L(a.BackLeg, b.BackLeg); p.BackKnee = L(a.BackKnee, b.BackKnee);
        p.FrontLeg = L(a.FrontLeg, b.FrontLeg); p.FrontKnee = L(a.FrontKnee, b.FrontKnee);
        p.ToolAngle = L(a.ToolAngle, b.ToolAngle);
        return p;
    }
}

/// <summary>
/// The setup's caveman, drawn like a painted figure on the rock but with real detail: heavy brow, shaggy hair and
/// beard, a fur tunic over one shoulder with a ragged hem and spots, tapered muscular limbs, hands, wrapped feet,
/// and what he holds. Built from a pose so every scene (run, cheer, kneel, slump, wave, carry, read, paint) is
/// the same man. Output is a frozen DrawingImage in a fixed frame so poses never shift the picture.
/// Coordinates: 100 units tall figure, feet on y = 0, facing right; the frame is x -70..70, y -150..18.
/// </summary>
public static class CaveMan
{
    public static readonly Rect Frame = new Rect(-70, -150, 140, 168);

    public static Brush Skin = Frozen(Color.FromRgb(0xD6, 0xA2, 0x77));
    public static Brush Hair = Frozen(Color.FromRgb(0x6E, 0x45, 0x29));
    public static Brush Fur = Frozen(Color.FromRgb(0x9A, 0x64, 0x3A));
    public static Brush FurMark = Frozen(Color.FromRgb(0x52, 0x31, 0x1B));
    public static Brush Wood = Frozen(Color.FromRgb(0xA8, 0x74, 0x47));
    public static Brush Rock = Frozen(Color.FromRgb(0x8E, 0x86, 0x7B));
    public static Brush Flame = Frozen(Color.FromRgb(0xF0, 0xA4, 0x3C));

    private static SolidColorBrush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    // Body measures.
    private const double Thigh = 23, Shin = 22, Foot = 10, Torso = 33, UpperArm = 18, Forearm = 17, Neck = 6;

    private static Vector Dir(double degrees)
    {
        var r = degrees * Math.PI / 180;
        return new Vector(Math.Sin(r), Math.Cos(r)); // 0 = down, + = forward (right)
    }

    private static Vector Up(double degrees)
    {
        var r = degrees * Math.PI / 180;
        return new Vector(Math.Sin(r), -Math.Cos(r)); // 0 = up, + = forward
    }

    private static Vector Perp(Vector v) => new Vector(-v.Y, v.X);

    /// <summary>A tapered limb segment with a slight muscle bulge, round at both ends.</summary>
    private static Geometry Limb(Point a, Point b, double wa, double wb, double bulge)
    {
        var d = b - a;
        if (d.Length < 0.01) return new EllipseGeometry(a, wa / 2, wa / 2);
        d.Normalize();
        var n = Perp(d);
        var mid = a + (b - a) * 0.42;
        var wm = (wa + wb) / 2 * bulge;
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(a + n * wa / 2, true, true);
            c.QuadraticBezierTo(mid + n * wm * 0.62, b + n * wb / 2, true, true);
            c.LineTo(b - n * wb / 2, true, true);
            c.QuadraticBezierTo(mid - n * wm * 0.58, a - n * wa / 2, true, true);
        }
        g.FillRule = FillRule.Nonzero;
        g.Freeze();
        // Round joints: solid discs at both ends, so knees and elbows join cleanly.
        var ends = new CombinedGeometry(GeometryCombineMode.Union, new EllipseGeometry(a, wa / 2, wa / 2), new EllipseGeometry(b, wb / 2, wb / 2));
        var joined = Geometry.Combine(g, ends, GeometryCombineMode.Union, null, 0.05, ToleranceType.Absolute);
        joined.Freeze();
        return joined;
    }

    private static Geometry Poly(bool closed, params Point[] points)
    {
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(points[0], true, closed);
            for (var i = 1; i < points.Length; i++) c.LineTo(points[i], true, true);
        }
        g.FillRule = FillRule.Nonzero;
        g.Freeze();
        return g;
    }

    /// <summary>Smooth closed blob through the points (for hair, beard, rocks).</summary>
    private static Geometry Blob(IList<Point> points)
    {
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            var n = points.Count;
            Point M(int i) => new Point((points[i % n].X + points[(i + 1) % n].X) / 2, (points[i % n].Y + points[(i + 1) % n].Y) / 2);
            c.BeginFigure(M(0), true, true);
            for (var i = 1; i <= n; i++) c.QuadraticBezierTo(points[i % n], M(i), true, true);
        }
        g.FillRule = FillRule.Nonzero;
        g.Freeze();
        return g;
    }

    /// <summary>Where a hand is (figure units, feet at 0,0, facing right). Scenes use it to place loose stones and sparks.</summary>
    public static Point Hand(CavePose p, bool front)
    {
        var hip = new Point(0, -(Thigh + Shin) + 2 + p.HipDrop - p.Rise);
        var up = Up(p.Lean);
        var chest = hip + up * Torso;
        var shoulder = chest + Perp(up) * (front ? 3.5 : -3.5) + up * -2;
        var arm = front ? p.FrontArm : p.BackArm;
        var elbow = front ? p.FrontElbow : p.BackElbow;
        return shoulder + Dir(arm) * UpperArm + Dir(arm + elbow) * Forearm;
    }

    public static DrawingImage Draw(CavePose p, bool facingLeft = false)
    {
        var dg = new DrawingGroup();
        // Invisible frame: every pose has the same bounds.
        dg.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(Frame)));
        var figure = new DrawingGroup();
        if (facingLeft) figure.Transform = new ScaleTransform(-1, 1);
        Build(figure, p);
        dg.Children.Add(figure);
        dg.Freeze();
        var image = new DrawingImage(dg);
        image.Freeze();
        return image;
    }

    private static void Add(DrawingGroup g, Brush fill, Geometry geometry) => g.Children.Add(new GeometryDrawing(fill, null, geometry));

    private static void Build(DrawingGroup g, CavePose p)
    {
        // Skeleton -----------------------------------------------------------------------------------------------
        var hip = new Point(0, -(Thigh + Shin) + 2 + p.HipDrop - p.Rise);
        Point Knee(double leg) => hip + Dir(leg) * Thigh;
        Point Ankle(double leg, double knee) => Knee(leg) + Dir(leg + knee) * Shin;
        var bKnee = Knee(p.BackLeg); var bAnkle = Ankle(p.BackLeg, p.BackKnee);
        var fKnee = Knee(p.FrontLeg); var fAnkle = Ankle(p.FrontLeg, p.FrontKnee);
        var up = Up(p.Lean);
        var chest = hip + up * Torso;
        var shoulderB = chest + Perp(up) * -3.5 + up * -2;
        var shoulderF = chest + Perp(up) * 3.5 + up * -2;
        var neck = chest + up * Neck;
        var headUp = Up(p.Lean + p.Head);
        var head = neck + headUp * 9;
        Point Elbow(Point s, double arm) => s + Dir(arm) * UpperArm;
        Point Hand(Point s, double arm, double elbow) => Elbow(s, arm) + Dir(arm + elbow) * Forearm;
        var bElbow = Elbow(shoulderB, p.BackArm); var bHand = Hand(shoulderB, p.BackArm, p.BackElbow);
        var fElbow = Elbow(shoulderF, p.FrontArm); var fHand = Hand(shoulderF, p.FrontArm, p.FrontElbow);

        // Back limbs first (they sit behind the body), a touch darker -------------------------------------------
        var back = new DrawingGroup { Opacity = 0.82 };
        Add(back, Skin, Limb(shoulderB, bElbow, 8, 6.5, 1.15));
        Add(back, Skin, Limb(bElbow, bHand, 6.5, 5, 1.1));
        Add(back, Skin, new EllipseGeometry(bHand, 3.6, 3.4));
        Add(back, Skin, Limb(hip + Perp(up) * -3, bKnee, 10, 7.5, 1.12));
        Add(back, Skin, Limb(bKnee, bAnkle, 7.5, 5, 1.14));
        Add(back, Fur, FootWrap(bAnkle, p.BackLeg + p.BackKnee));
        g.Children.Add(back);
        if (p.ToolInBackHand) DrawTool(g, p.Tool, bHand, p.BackArm + p.BackElbow + p.ToolAngle);

        // Front leg, torso, tunic --------------------------------------------------------------------------------
        Add(g, Skin, Limb(hip + Perp(up) * 3, fKnee, 10.5, 7.5, 1.12));
        Add(g, Skin, Limb(fKnee, fAnkle, 7.5, 5, 1.14));
        Add(g, Fur, FootWrap(fAnkle, p.FrontLeg + p.FrontKnee));

        var side = Perp(up); // points forward
        Point T(double along, double across) => hip + up * along + side * across;
        // Barrel chest, narrower waist, slight belly; back is straighter than the front.
        Add(g, Skin, Blob(new[] { T(-2, -8), T(10, -7.5), T(22, -9), T(32, -8.5), T(35, -2), T(35, 4), T(30, 10.5), T(20, 9.5), T(8, 9), T(-2, 8) }));
        // Fur tunic: over the back shoulder, across the chest, ragged hem at mid-thigh.
        var hem = new List<Point> { T(31, -9), T(34, -4), T(26, 3), T(20, 10.2) };
        var teeth = new[] { (-6.0, 11.5), (-11.0, 9.0), (-6.5, 5.5), (-12.5, 2.5), (-7.0, -1.0), (-12.0, -4.5), (-6.5, -7.0), (-10.5, -10.0) };
        foreach (var (a, c) in teeth) hem.Add(T(a, c));
        hem.Add(T(6, -10.2));
        hem.Add(T(20, -10));
        Add(g, Fur, Blob(hem));
        // Spots and stripes on the fur, and a cord belt.
        Add(g, FurMark, new EllipseGeometry(T(22, -4), 2.0, 1.4));
        Add(g, FurMark, new EllipseGeometry(T(12, 3), 1.7, 1.2));
        Add(g, FurMark, new EllipseGeometry(T(2, -5), 1.6, 1.1));
        Add(g, FurMark, new EllipseGeometry(T(-4, 4), 1.4, 1.0));
        Add(g, FurMark, Limb(T(9.5, -9.5), T(8, 9.5), 1.8, 1.8, 1));

        // Head: skull, heavy brow, big nose, jaw; shaggy hair behind and on top; long beard. --------------------
        var hu = headUp; var hs = Perp(hu);
        Point H(double along, double across) => head + hu * along + hs * across;
        Add(g, Hair, Blob(new[] { H(7, -10), H(11.5, -5), H(12, 1), H(9.5, 5.5), H(7.5, 4), H(7, 0), H(3, -3.5), H(-2, -6.5), H(-7, -8), H(-13, -11), H(-17, -8.5), H(-11, -12.5), H(-4, -13.5), H(2, -13) }));
        Add(g, Skin, Blob(new[] { H(7.5, -6), H(8.5, 1), H(5.5, 7), H(3.5, 8.8), H(1, 9.6), H(-1.5, 8), H(-4, 7.5), H(-7.5, 4), H(-8, -2), H(-5, -6.5), H(1, -8) }));
        Add(g, Hair, Poly(true, H(4.8, 1.5), H(5.4, 9.2), H(3.6, 9.6), H(3.2, 2.5))); // brow ridge shadow
        Add(g, FurMark, new EllipseGeometry(H(2.6, 4.2), 1.1, 1.1)); // eye under the brow
        Add(g, Hair, Blob(new[] { H(0.5, 2), H(-0.5, 8), H(-3.5, 10.5), H(-8.5, 10), H(-13, 8), H(-19, 5.5), H(-15, 3), H(-18.5, 0), H(-12, -1.5), H(-6, -3.5), H(-2, -2.5) })); // beard
        Add(g, Skin, Poly(true, H(-1.6, 5), H(-1.2, 8.6), H(-2.6, 8.4))); // lip line showing through

        // Front arm and hand on top ---------------------------------------------------------------------------
        if (!p.ToolInBackHand) DrawTool(g, p.Tool, fHand, p.FrontArm + p.FrontElbow + p.ToolAngle);
        Add(g, Skin, Limb(shoulderF, fElbow, 8.5, 6.8, 1.18));
        Add(g, Skin, Limb(fElbow, fHand, 6.8, 5.2, 1.12));
        Add(g, Skin, new EllipseGeometry(fHand, 3.8, 3.6));
        Add(g, Hair, Limb(shoulderF + (fElbow - shoulderF) * 0.15, shoulderF + (fElbow - shoulderF) * 0.35, 2.2, 1.6, 1)); // fur strap edge
    }

    private static Geometry FootWrap(Point ankle, double shinAngle)
    {
        // Wrapped foot pointing forward, flat to the ground when standing.
        var forward = new Vector(1, 0);
        var lift = Math.Max(-35, Math.Min(35, shinAngle * 0.5));
        var r = lift * Math.PI / 180;
        forward = new Vector(Math.Cos(r), Math.Sin(r));
        var toe = ankle + forward * Foot + new Vector(0, 1.5);
        var heel = ankle + forward * -2.5 + new Vector(0, 2.5);
        return Blob(new[] { heel, ankle + new Vector(-2, -2), ankle + new Vector(3, -2.5), toe + new Vector(0, -2.2), toe + new Vector(1.6, 0.6), toe + new Vector(-2, 2.4), heel + new Vector(1, 0.6) });
    }

    private static void DrawTool(DrawingGroup g, CaveTool tool, Point hand, double angle)
    {
        var d = Dir(angle);
        var n = Perp(d);
        switch (tool)
        {
            case CaveTool.Club:
            {
                // Grip at the thin end, a knobbly head past the hand.
                var end = hand + d * 30;
                Add(g, Wood, Limb(hand - d * 4, end, 3.2, 6.5, 1.0));
                Add(g, Wood, Blob(new[] { end + n * 5 + d * -2, end + n * 6.5 + d * 4, end + n * 2 + d * 8.5, end - n * 3 + d * 7.5, end - n * 6 + d * 2, end - n * 4.5 + d * -3, end + d * -4.5 }));
                Add(g, FurMark, new EllipseGeometry(end + d * 2 + n * 1.5, 1.2, 1.2));
                break;
            }
            case CaveTool.Spear:
            {
                var tail = hand - d * 22; var tip = hand + d * 30;
                Add(g, Wood, Limb(tail, tip, 2.2, 2.2, 1));
                Add(g, Rock, Poly(true, tip - n * 3.2, tip + d * 11, tip + n * 3.2, tip + d * 2));
                Add(g, Fur, Poly(true, tip - d * 1.5 + n * 2.5, tip - d * 5 + n * 1, tip - d * 5 - n * 1, tip - d * 1.5 - n * 2.5)); // binding
                break;
            }
            case CaveTool.Stone:
                Add(g, Rock, Blob(new[] { hand + n * 4 + d * 1, hand + n * 5 + d * 6, hand + n * 1 + d * 9, hand - n * 4 + d * 7, hand - n * 5 + d * 2, hand - n * 2 + d * -2 }));
                break;
            case CaveTool.Slab:
            {
                // A flat stone tablet held up in front, with scratched lines on it.
                var c = hand + d * 6;
                var u = new Vector(0, -1); var s = new Vector(1, 0);
                Add(g, Rock, Blob(new[] { c + s * -9 + u * -6, c + s * 10 + u * -7, c + s * 12 + u * 14, c + s * 2 + u * 17, c + s * -10 + u * 15 }));
                var marks = new GeometryGroup();
                for (var i = 0; i < 3; i++) marks.Children.Add(Limb(c + s * -5 + u * (2 + i * 4.5), c + s * (6 - i * 2) + u * (2 + i * 4.5), 1.1, 1.1, 1));
                marks.Freeze();
                Add(g, FurMark, marks);
                break;
            }
            case CaveTool.Brush:
                Add(g, Wood, Limb(hand - d * 3, hand + d * 14, 1.8, 1.8, 1));
                Add(g, Hair, Blob(new[] { hand + d * 13 + n * 2, hand + d * 19 + n * 1.5, hand + d * 21, hand + d * 19 - n * 1.5, hand + d * 13 - n * 2 }));
                break;
            case CaveTool.Torch:
            {
                var top = hand + d * 18;
                Add(g, Wood, Limb(hand - d * 4, top, 2.6, 3.2, 1));
                Add(g, Flame, Blob(new[] { top + n * 4, top + d * 6 + n * 3, top + d * 14 + n * 0.5, top + d * 9 - n * 2, top + d * 11 - n * 4, top - n * 4 }));
                break;
            }
        }
    }
}
