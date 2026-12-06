using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Corion.Shell;

/// <summary>
/// The "Make Corion your default" scene, drawn like the cave painting behind setup:
/// a stickman lies on his back with his club by a small fire. When Corion becomes
/// the default browser the fire flares up and the stickmen jump up and celebrate.
/// </summary>
internal sealed class CaveFireScene : Canvas
{
    private const double Ground = 196, FireX = 300;
    private static readonly Brush Ochre = Frozen("#C9582F"), OchreDark = Frozen("#8E3A1E");
    private readonly bool motion;
    private readonly Random random = new(7);
    private readonly Canvas lying = new(), party = new();
    private readonly List<Path> flames = [];
    private readonly Ellipse glow;
    private readonly List<(Ellipse Dot, double X, double Y, double Life, double Speed)> embers = [];
    private readonly Stickman leader, dancerA, dancerB;
    private readonly Line lyingChest;
    private double level, target, time;
    private TimeSpan last;

    internal CaveFireScene(bool motion)
    {
        this.motion = motion;
        Width = 600; Height = 220; ClipToBounds = true;

        // Ground: a few uneven strokes, like charcoal on rock.
        foreach (var (x1, x2, y) in new[] { (40.0, 250.0, Ground + 1), (270.0, 560.0, Ground + 2), (120.0, 330.0, Ground + 7) })
            Children.Add(new Line { X1 = x1, X2 = x2, Y1 = y, Y2 = y + 1, Stroke = OchreDark, StrokeThickness = 2, Opacity = 0.55, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });

        // Firelight on the rock behind the fire.
        glow = new Ellipse
        {
            Width = 260, Height = 170,
            Fill = new RadialGradientBrush(Color.FromArgb(150, 242, 140, 60), Color.FromArgb(0, 242, 140, 60)),
            RenderTransformOrigin = new Point(0.5, 0.75)
        };
        SetLeft(glow, FireX - 130); SetTop(glow, Ground - 140);
        Children.Add(glow);

        // Logs, crossed.
        foreach (var (x1, y1, x2, y2) in new[] { (270.0, Ground, 330.0, Ground - 12), (270.0, Ground - 12, 330.0, Ground) })
            Children.Add(new Line { X1 = x1, Y1 = y1, X2 = x2, Y2 = y2, Stroke = OchreDark, StrokeThickness = 6, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });

        // Flames: outer, middle, core, plus two small side tongues.
        foreach (var (dx, height, width, color, opacity) in new[]
                 {
                     (0.0, 58.0, 30.0, "#D9622A", 0.95), (-14.0, 34.0, 16.0, "#D9622A", 0.9), (15.0, 38.0, 17.0, "#D9622A", 0.9),
                     (0.0, 40.0, 19.0, "#F09A3E", 0.95), (1.0, 22.0, 10.0, "#FFD27A", 0.9)
                 })
        {
            var flame = new Path
            {
                Data = Flame(width, height), Fill = Frozen(color), Opacity = opacity,
                RenderTransformOrigin = new Point(0.5, 1),
                RenderTransform = new TransformGroup { Children = { new ScaleTransform(), new SkewTransform() } }
            };
            SetLeft(flame, FireX + dx - width / 2); SetTop(flame, Ground - 8 - height);
            flames.Add(flame);
            Children.Add(flame);
        }

        for (var i = 0; i < 18; i++)
        {
            var dot = new Ellipse { Width = 3, Height = 3, Fill = Frozen("#FFB561"), Opacity = 0 };
            embers.Add((dot, FireX, Ground - 20, 0, 0));
            Children.Add(dot);
        }

        // The resting stickman: on his back, one knee up, hand behind his head, club beside him.
        Line Stroke(double x1, double y1, double x2, double y2, double thickness = 3.4) =>
            new() { X1 = x1, Y1 = y1, X2 = x2, Y2 = y2, Stroke = Ochre, StrokeThickness = thickness, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
        lyingChest = Stroke(120, Ground - 11, 166, Ground - 8);
        lying.Children.Add(lyingChest);
        lying.Children.Add(Stroke(126, Ground - 11, 108, Ground - 27));   // elbow up past the head
        lying.Children.Add(Stroke(108, Ground - 27, 101, Ground - 13));   // hand tucked behind the head
        lying.Children.Add(Stroke(166, Ground - 8, 184, Ground - 30));    // thigh, knee up
        lying.Children.Add(Stroke(184, Ground - 30, 198, Ground - 4));    // shin
        lying.Children.Add(Stroke(166, Ground - 8, 206, Ground - 4));     // other leg, stretched out
        lying.Children.Add(Stroke(140, Ground - 10, 150, Ground - 2));    // arm resting on the ground
        lying.Children.Add(Club(150, Ground - 2, 196, Ground + 0.5));     // club lying beside him
        var head = new Ellipse { Width = 15, Height = 15, Fill = Ochre };
        SetLeft(head, 104); SetTop(head, Ground - 20);
        lying.Children.Add(head);
        Children.Add(lying);

        // The party: the same man up on his feet with his club, and two friends.
        leader = new Stickman(party, Ochre, hasClub: true);
        dancerA = new Stickman(party, Ochre, hasClub: false);
        dancerB = new Stickman(party, Ochre, hasClub: true);
        party.Opacity = 0;
        Children.Add(party);

        Render(0);
        Loaded += (_, _) => { if (this.motion) CompositionTarget.Rendering += Tick; };
        Unloaded += (_, _) => CompositionTarget.Rendering -= Tick;
    }

    /// <summary>True once Corion is the default browser: the fire flares and everyone celebrates.</summary>
    internal void SetCelebrating(bool celebrating)
    {
        target = celebrating ? 1 : 0;
        if (!motion) { level = target; Render(0); }
    }

    private void Tick(object? sender, EventArgs e)
    {
        var now = ((RenderingEventArgs)e).RenderingTime;
        var delta = last == TimeSpan.Zero ? 0.016 : Math.Clamp((now - last).TotalSeconds, 0, 0.1);
        if (now == last) return;
        last = now;
        time += delta;
        // Ease toward the target state over about a second.
        level += (target - level) * Math.Min(1, delta * 2.6);
        Render(delta);
    }

    private void Render(double delta)
    {
        var t = time;
        var fire = 1 + 0.75 * level;

        // Flicker: each flame stretches and leans on its own rhythm.
        for (var i = 0; i < flames.Count; i++)
        {
            var group = (TransformGroup)flames[i].RenderTransform;
            var scale = (ScaleTransform)group.Children[0];
            var skew = (SkewTransform)group.Children[1];
            var wobble = motion ? Math.Sin(t * (7.1 + i * 1.7) + i * 1.3) * 0.5 + Math.Sin(t * (11.3 + i) + i) * 0.5 : 0;
            scale.ScaleY = fire * (1 + 0.12 * wobble);
            scale.ScaleX = (1 + 0.35 * level) * (1 - 0.06 * wobble);
            skew.AngleX = motion ? Math.Sin(t * (3.1 + i * 0.7) + i * 2) * (5 + 3 * level) : 0;
        }
        var glowScale = (1 + 0.45 * level) * (motion ? 1 + 0.04 * Math.Sin(t * 9.3) : 1);
        glow.RenderTransform = new ScaleTransform(glowScale, glowScale);
        glow.Opacity = 0.55 + 0.4 * level;

        // Embers float up; far more of them once the fire flares.
        if (motion)
        {
            for (var i = 0; i < embers.Count; i++)
            {
                var (dot, x, y, life, speed) = embers[i];
                if (life <= 0)
                {
                    if (random.NextDouble() > delta * (2.5 + 14 * level)) { dot.Opacity = 0; continue; }
                    x = FireX + (random.NextDouble() - 0.5) * (20 + 30 * level);
                    y = Ground - 30 - random.NextDouble() * 10;
                    life = 1; speed = 30 + random.NextDouble() * (40 + 50 * level);
                }
                y -= speed * delta;
                x += Math.Sin(t * 3 + i) * 12 * delta;
                life -= delta * 0.7;
                dot.Opacity = Math.Max(0, life);
                SetLeft(dot, x); SetTop(dot, y);
                embers[i] = (dot, x, y, life, speed);
            }
        }

        // The resting man breathes slowly; he fades out as the party starts.
        lyingChest.Y1 = Ground - 11 - (motion ? Math.Max(0, Math.Sin(t * 1.6)) * 1.2 : 0);
        lying.Opacity = 1 - level;
        party.Opacity = level;
        if (level > 0.01)
        {
            leader.Pose(185, Ground, t, phase: 0, energy: level, clubHigh: true);
            dancerA.Pose(410, Ground, t, phase: 1.9, energy: level, clubHigh: false);
            dancerB.Pose(470, Ground, t, phase: 3.4, energy: level, clubHigh: true);
        }
    }

    private static Path Club(double x1, double y1, double x2, double y2)
    {
        // A tapered club: thin handle, thick knobbed end.
        var dx = x2 - x1; var dy = y2 - y1; var length = Math.Sqrt(dx * dx + dy * dy);
        var nx = -dy / length; var ny = dx / length;
        var figure = new PathFigure { StartPoint = new Point(x1 + nx * 1.5, y1 + ny * 1.5), IsClosed = true };
        figure.Segments.Add(new LineSegment(new Point(x2 + nx * 4.5, y2 + ny * 4.5), true));
        figure.Segments.Add(new ArcSegment(new Point(x2 - nx * 4.5, y2 - ny * 4.5), new Size(4.5, 4.5), 0, false, SweepDirection.Clockwise, true));
        figure.Segments.Add(new LineSegment(new Point(x1 - nx * 1.5, y1 - ny * 1.5), true));
        return new Path { Data = new PathGeometry([figure]), Fill = Ochre };
    }

    private static Geometry Flame(double width, double height)
    {
        var w = width; var h = height;
        return Geometry.Parse(FormattableString.Invariant(
            $"M{w / 2},0 C{w * 0.62},{h * 0.28} {w},{h * 0.45} {w},{h * 0.72} C{w},{h * 0.9} {w * 0.78},{h} {w / 2},{h} C{w * 0.22},{h} 0,{h * 0.9} 0,{h * 0.72} C0,{h * 0.48} {w * 0.36},{h * 0.36} {w / 2},0 Z"));
    }

    private static Brush Frozen(string hex) { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); b.Freeze(); return b; }

    /// <summary>A standing stickman whose limbs are re-posed every frame.</summary>
    private sealed class Stickman
    {
        private readonly Ellipse head;
        private readonly Line body, armL, armR, foreL, foreR, thighL, thighR, shinL, shinR;
        private readonly Path? club;

        internal Stickman(Canvas host, Brush brush, bool hasClub)
        {
            Line L() { var l = new Line { Stroke = brush, StrokeThickness = 3.4, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round }; host.Children.Add(l); return l; }
            body = L(); armL = L(); armR = L(); foreL = L(); foreR = L(); thighL = L(); thighR = L(); shinL = L(); shinR = L();
            head = new Ellipse { Width = 15, Height = 15, Fill = brush };
            host.Children.Add(head);
            if (hasClub) { club = new Path { Fill = brush }; host.Children.Add(club); }
        }

        internal void Pose(double x, double ground, double t, double phase, double energy, bool clubHigh)
        {
            // Hop: a bouncy jump, bigger as the fire grows.
            var beat = t * 5.2 + phase;
            var jump = Math.Max(0, Math.Sin(beat)) * 16 * energy;
            var sway = Math.Sin(beat * 0.5) * 4 * energy;
            var hipX = x + sway; var hipY = ground - 34 - jump;
            var shoulderX = hipX + sway * 0.3; var shoulderY = hipY - 26;
            Set(body, hipX, hipY, shoulderX, shoulderY);
            CanvasPlace(head, shoulderX - 7.5, shoulderY - 17);

            // Legs tuck while in the air.
            var tuck = Math.Max(0, Math.Sin(beat)) * 10 * energy;
            Set(thighL, hipX, hipY, hipX - 8, hipY + 17 - tuck * 0.4);
            Set(shinL, hipX - 8, hipY + 17 - tuck * 0.4, hipX - 11, hipY + 34 - tuck);
            Set(thighR, hipX, hipY, hipX + 8, hipY + 17 - tuck * 0.4);
            Set(shinR, hipX + 8, hipY + 17 - tuck * 0.4, hipX + 12, hipY + 34 - tuck);

            // Arms wave overhead.
            var wave = Math.Sin(beat * 1.3) * 0.5;
            (double X, double Y) Arm(double side, double raise)
            {
                var angle = (-90 - side * (35 + 25 * raise)) * Math.PI / 180;
                return (shoulderX + Math.Cos(angle) * 15, shoulderY + 3 + Math.Sin(angle) * 15);
            }
            var elbowL = Arm(1, 0.5 + wave); var elbowR = Arm(-1, 0.5 - wave);
            Set(armL, shoulderX, shoulderY + 3, elbowL.X, elbowL.Y);
            Set(armR, shoulderX, shoulderY + 3, elbowR.X, elbowR.Y);
            var handL = (X: elbowL.X - 4, Y: elbowL.Y - 13);
            var handR = (X: elbowR.X + 4, Y: elbowR.Y - 13);
            Set(foreL, elbowL.X, elbowL.Y, handL.X, handL.Y);
            Set(foreR, elbowR.X, elbowR.Y, handR.X, handR.Y);
            if (club is not null)
            {
                // Club held up in the right hand, shaking with the beat.
                var lean = (clubHigh ? 15 : 40) + Math.Sin(beat * 2) * 12;
                var a = (-90 + lean) * Math.PI / 180;
                club.Data = ((Path)ClubShape(handR.X, handR.Y, handR.X + Math.Cos(a) * 30, handR.Y + Math.Sin(a) * 30)).Data;
            }
        }

        private static Path ClubShape(double x1, double y1, double x2, double y2) => Club(x1, y1, x2, y2);
        private static void Set(Line line, double x1, double y1, double x2, double y2) { line.X1 = x1; line.Y1 = y1; line.X2 = x2; line.Y2 = y2; }
        private static void CanvasPlace(UIElement element, double left, double top) { SetLeft(element, left); SetTop(element, top); }
    }
}
