using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace CorionSetup;

/// <summary>
/// Repair progress: the cave-painting man kneels by a pile of sticks and strikes two stones
/// together. Sparks fly; as the repair goes on there is smoke, then a glowing ember, then the
/// fire catches. Success: the flames rise and he stands up cheering. Failure: the smoke thins
/// out, he stands, slumps, winds up and throws the stone away.
/// Drawn on twos with held poses, like the hunt; flames flicker as swapped drawings.
/// </summary>
public partial class MainWindow
{
    private static readonly Geometry KneelBody = Geometry.Parse("M21,15 A4,4 0 1 0 29,15 A4,4 0 1 0 21,15 Z M19,20 L31,20 L25,29 Z M25,29 L20,36 L30,36 Z");
    private const string KneelLegs = "M22,36 L17,46 L28,46 M28,36 L36,39 L37,46 ";
    // Striking: raise, strike, recoil. The second point list is where the two stones are.
    private static readonly (Geometry Limbs, Point Low, Point High)[] Strike =
    {
        (Geometry.Parse(KneelLegs + "M20,22 L27,28 L37,32 M30,22 L36,16 L38,10"), new Point(38.5, 32.5), new Point(38.5, 9)),
        (Geometry.Parse(KneelLegs + "M20,22 L27,28 L37,32 M30,22 L35,26 L38,29"), new Point(38.5, 32.5), new Point(38.5, 28.5)),
        (Geometry.Parse(KneelLegs + "M20,22 L27,28 L37,32 M30,22 L37,21 L41,19"), new Point(38.5, 32.5), new Point(41.5, 18.5)),
    };
    private static readonly Geometry StandCheer = Geometry.Parse("M20,13 L14,3 M28,13 L34,3 M21,29 L17,46 M27,29 L31,46");
    private static readonly Geometry StandSlump = Geometry.Parse("M20,14 L17,22 L16,29 M28,14 L31,22 L32,29 M21,29 L17,46 M27,29 L31,46");
    private static readonly Geometry StandWindup = Geometry.Parse("M20,14 L16,22 L15,29 M28,14 L18,10 L8,7 M21,29 L17,46 M27,29 L33,46");
    private static readonly Geometry StandThrow = Geometry.Parse("M20,14 L16,22 L15,29 M28,14 L38,8 L44,2 M22,29 L16,46 M27,29 L34,44");
    private static readonly Geometry StandFollow = Geometry.Parse("M20,14 L16,22 L15,29 M28,14 L37,20 L42,26 M21,29 L17,46 M27,29 L31,46");

    private static readonly Color Ember = Color.FromRgb(0xEC, 0x8A, 0x42);
    private static readonly Color FlameCore = Color.FromRgb(0xF7, 0xC5, 0x5A);
    private static readonly Brush ChalkBrush = new SolidColorBrush(Color.FromRgb(0xEF, 0xE9, 0xDE));

    private Canvas _fire, _sparks, _flames;
    private Canvas _fireMan;
    private Path _fireManBody, _fireManLimbs;
    private Ellipse _stoneA, _stoneB, _glow;
    private readonly List<(UIElement Dot, double X, double Y, double Vx, double Vy, int Age)> _particles = new();
    private Point _thrown;
    private int _failTicks;

    private void EnsureFire()
    {
        if (_fire != null) return;
        _fire = new Canvas();
        _glow = new Ellipse { Width = 120, Height = 50, Fill = new RadialGradientBrush(Color.FromArgb(0xAA, Ember.R, Ember.G, Ember.B), Color.FromArgb(0, Ember.R, Ember.G, Ember.B)) };
        _fire.Children.Add(_glow);
        _flames = new Canvas();
        _sparks = new Canvas();
        _fireMan = new Canvas { Width = 48, Height = 48 };
        _fireManBody = new Path { Fill = ChalkBrush };
        _fireManLimbs = new Path { Stroke = ChalkBrush, StrokeThickness = 2.4, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round };
        _fireMan.Children.Add(_fireManBody);
        _fireMan.Children.Add(_fireManLimbs);
        var stone = new SolidColorBrush(Color.FromRgb(0x9A, 0x93, 0x88));
        _stoneA = new Ellipse { Width = 6, Height = 5, Fill = stone };
        _stoneB = new Ellipse { Width = 6, Height = 5, Fill = stone };
        HuntStage.Children.Add(_fire);
        _fire.Children.Add(new Ellipse { Width = 40, Height = 6, Fill = new SolidColorBrush(Color.FromArgb(0x73, 0, 0, 0)), Tag = "manShadow" });
        _fire.Children.Add(_fireMan);
        _fire.Children.Add(_flames);
        _fire.Children.Add(_stoneA);
        _fire.Children.Add(_stoneB);
        _fire.Children.Add(_sparks);
    }

    private void SetRepairStage(bool on)
    {
        EnsureFire();
        _fire.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        var hunt = on ? Visibility.Collapsed : Visibility.Visible;
        TrailGhost.Visibility = TrailPaint.Visibility = Hunter.Visibility = HunterShadow.Visibility = hunt;
        if (on) { Deer.Visibility = DeerShadow.Visibility = Visibility.Collapsed; if (_mammoth != null) _mammoth.Visibility = _mammothShadow.Visibility = Visibility.Collapsed; }
        _particles.Clear();
        _sparks.Children.Clear();
        _failTicks = 0;
    }

    private static double Clamp01(double v) => Math.Max(0, Math.Min(1, v));

    private void UpdateFire()
    {
        var width = HuntStage.ActualWidth;
        if (width <= 0) return;
        Canvas.SetLeft(ProgressPercent, width / 2 + 34 + 48); // just right of the fire
        Canvas.SetTop(ProgressPercent, Ground - 8);
        ProgressPercent.Text = Math.Floor(_percent) + "%";
        if (_tick % 2 == 1) { AgeParticles(); return; } // on twos

        var pile = new Point(width / 2 + 34, Ground);
        var man = new Point(pile.X - 118, Ground); // canvas left of the 48-box man (before scale)
        var failing = _repairFails && _failTicks > 0;

        // How far along the fire is.
        double smoke = Clamp01((_percent - 22) / 30), ember = Clamp01((_percent - 50) / 32), flame = _percent < 86 ? 0 : Clamp01((_percent - 86) / 14);
        if (_percent >= 100) flame = 1;
        if (failing)
        {
            var fade = Clamp01(1 - _failTicks / 22.0);
            smoke *= fade; ember *= fade; flame = 0;
        }

        // ---- the man ----
        Point? low = null, high = null;
        (double X, double Y) squash = (1, 1);
        var rest = Ground - 46 * Scale;
        if (_percent >= 100 && !_repairFails && _doneTicks > 4)
        {
            var hop = (_doneTicks % 12) / 12.0;
            SetMan(_fireMan, hop < 0.25 ? ManCrouch : ManCheer);
            rest -= hop < 0.25 ? 0 : Math.Sin((hop - 0.25) / 0.75 * Math.PI) * 8;
            squash = hop < 0.25 ? (1.06, 0.93) : (0.97, 1.04);
            _stoneA.Visibility = _stoneB.Visibility = Visibility.Visible;
            Place(_stoneA, new Point(man.X + 30, Ground - 3));
            Place(_stoneB, new Point(man.X + 40, Ground - 3));
        }
        else if (failing && _failTicks > 20)
        {
            var f = _failTicks;
            // Sad, wind up, throw the stone away, follow through, then sit down slumped.
            SetMan(_fireMan, f < 32 ? ManSad : f < 40 ? ManWindup : f < 44 ? ManThrow : f < 58 ? ManFollow : ManSlump);
            squash = f is >= 20 and < 24 ? (1.05, 0.94) : f is >= 40 and < 44 ? (0.96, 1.05) : (1, 1);
            _stoneB.Visibility = Visibility.Visible;
            _stoneA.Visibility = Visibility.Visible;
            Place(_stoneA, new Point(man.X + 34, Ground - 3)); // the other stone, dropped
            if (f < 32) Place(_stoneB, ManPoint(man, ManHand(ManSad, true)));
            else if (f < 40) Place(_stoneB, ManPoint(man, ManHand(ManWindup, true)));
            else
            {
                // Thrown: up and away in an arc, spinning, gone off the rock.
                if (f < 42) _thrown = ManPoint(man, ManHand(ManThrow, true));
                var t = f - 40;
                Place(_stoneB, new Point(_thrown.X + t * 10, _thrown.Y - t * 6 + t * t * 0.32));
                _stoneB.Opacity = Clamp01(1 - (t - 18) / 8.0);
            }
        }
        else
        {
            // Striking rhythm, 14 ticks: raise, strike (sparks), recoil. When it's failing he slows down.
            var cycle = failing ? 22 : 14;
            var c = _tick % cycle;
            var pose = c < 6 ? 0 : c < 10 ? 1 : 2;
            SetMan(_fireMan, ManStrike[pose]);
            squash = pose == 1 ? (1.03, 0.97) : (1, 1);
            low = ManPoint(man, ManHand(ManStrike[pose], false));
            high = ManPoint(man, ManHand(ManStrike[pose], true));
            if (c == 6 && (!failing || _failTicks < 12)) StrikeSparks(low.Value, pile, failing ? 2 : 5);
            _stoneA.Visibility = _stoneB.Visibility = Visibility.Visible;
            _stoneB.Opacity = 1;
            Place(_stoneA, low.Value);
            Place(_stoneB, high.Value);
        }
        var lean = new Random(_tick / 6).NextDouble() - 0.5;
        Pose(_fireMan, squash, lean * 2.4, 24, 46);
        Canvas.SetLeft(_fireMan, man.X);
        Canvas.SetTop(_fireMan, rest);
        foreach (UIElement child in _fire.Children)
            if (child is Ellipse { Tag: "manShadow" } shadow) { Canvas.SetLeft(shadow, man.X + 24 * Scale - 20); Canvas.SetTop(shadow, Ground + 1); }

        // ---- the fire ----
        DrawPile(pile, smoke, ember, flame);
        if (smoke > 0.05 && _tick % 6 == 0) Smoke(pile, smoke);
        AgeParticles();
    }

    private Point ManPoint(Point man, Point local) => new(man.X + local.X * Scale, Ground - 46 * Scale + local.Y * Scale);

    private static void Place(Ellipse e, Point centre)
    {
        Canvas.SetLeft(e, centre.X - e.Width / 2);
        Canvas.SetTop(e, centre.Y - e.Height / 2);
    }

    private void DrawPile(Point pile, double smoke, double ember, double flame)
    {
        _flames.Children.Clear();
        var random = new Random(_tick / 2 * 13 + 3); // a new flame drawing every drawing
        double J(double a) => (random.NextDouble() - 0.5) * a;

        // Glow on the rock under the pile.
        _glow.Opacity = Math.Max(ember * 0.6, flame * (0.85 + J(0.2)));
        _glow.Width = 90 + flame * 90; _glow.Height = 34 + flame * 30;
        Canvas.SetLeft(_glow, pile.X - _glow.Width / 2);
        Canvas.SetTop(_glow, pile.Y - _glow.Height / 2 - 4);

        // Flames: three tongues, outer orange, inner yellow, redrawn each drawing.
        if (flame > 0)
        {
            var h = 12 + 44 * flame;
            foreach (var (dx, scale, color) in new[] { (-9.0, 0.7, Ember), (9.0, 0.75, Ember), (0.0, 1.0, Ember), (0.0, 0.55, FlameCore) })
            {
                var tip = new Point(pile.X + dx * flame + J(6 * flame), pile.Y - 6 - h * scale + J(5));
                var baseW = (11 + 9 * flame) * (scale < 0.6 ? 0.6 : 1);
                var f = new PathFigure { StartPoint = new Point(pile.X + dx * flame - baseW, pile.Y - 4), IsClosed = true };
                f.Segments.Add(new BezierSegment(new Point(pile.X + dx * flame - baseW - 2, pile.Y - 4 - h * scale * 0.45), new Point(tip.X - 4 + J(3), tip.Y + h * scale * 0.3), tip, true));
                f.Segments.Add(new BezierSegment(new Point(tip.X + 4 + J(3), tip.Y + h * scale * 0.3), new Point(pile.X + dx * flame + baseW + 2, pile.Y - 4 - h * scale * 0.45), new Point(pile.X + dx * flame + baseW, pile.Y - 4), true));
                _flames.Children.Add(new Path { Data = new PathGeometry(new[] { f }), Fill = new SolidColorBrush(color), Opacity = color == FlameCore ? 0.95 : 0.9 });
            }
        }

        // Sticks: three crossed, in charcoal-brown that warms up with the ember. Ring of stones.
        var warm = Math.Max(ember, flame);
        var stick = new SolidColorBrush(Color.FromRgb((byte)(0x6A + 0x60 * warm), (byte)(0x4A + 0x10 * warm), 0x34));
        var sticks = new StreamGeometry();
        using (var g = sticks.Open())
        {
            g.BeginFigure(new Point(pile.X - 18, pile.Y - 1), false, false); g.LineTo(new Point(pile.X + 12, pile.Y - 13), true, true);
            g.BeginFigure(new Point(pile.X - 12, pile.Y - 13), false, false); g.LineTo(new Point(pile.X + 18, pile.Y - 1), true, true);
            g.BeginFigure(new Point(pile.X - 16, pile.Y - 4), false, false); g.LineTo(new Point(pile.X + 16, pile.Y - 5), true, true);
        }
        _flames.Children.Insert(0, new Path { Data = sticks, Stroke = stick, StrokeThickness = 3.6, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
        var stoneBrush = new SolidColorBrush(Color.FromRgb(0x7E, 0x77, 0x6D));
        foreach (var dx in new[] { -26.0, -15, 15, 26 })
        {
            var s = new Ellipse { Width = 10, Height = 6, Fill = stoneBrush };
            Canvas.SetLeft(s, pile.X + dx - 5); Canvas.SetTop(s, pile.Y - 4);
            _flames.Children.Add(s);
        }
        // A bright ember dot in the sticks before the flame catches.
        if (ember > 0.05 && flame <= 0)
        {
            var e = new Ellipse { Width = 7, Height = 5, Fill = new SolidColorBrush(FlameCore), Opacity = ember * (0.6 + 0.4 * Math.Abs(Math.Sin(_tick / 5.0))) };
            Canvas.SetLeft(e, pile.X - 3.5 + J(1)); Canvas.SetTop(e, pile.Y - 8);
            _flames.Children.Add(e);
        }
    }

    private void StrikeSparks(Point at, Point pile, int count)
    {
        if (!_motion) return;
        var random = new Random(_tick);
        for (var i = 0; i < count; i++)
        {
            var dot = new Ellipse { Width = 3, Height = 3, Fill = new SolidColorBrush(i % 2 == 0 ? FlameCore : Ember) };
            var vx = (pile.X - at.X) / 9.0 * (0.6 + random.NextDouble() * 0.7);
            var vy = -3 - random.NextDouble() * 4;
            _sparks.Children.Add(dot);
            _particles.Add((dot, at.X + 3, at.Y - 1, vx, vy, 0));
        }
    }

    private void Smoke(Point pile, double amount)
    {
        if (!_motion) return;
        var random = new Random(_tick * 3);
        var puff = new Ellipse { Width = 10, Height = 8, Fill = new SolidColorBrush(Color.FromArgb((byte)(0x60 * amount), 0xCF, 0xC8, 0xBE)) };
        _sparks.Children.Add(puff);
        _particles.Add((puff, pile.X - 5 + (random.NextDouble() - 0.5) * 8, pile.Y - 16, (random.NextDouble() - 0.3) * 0.8, -1.3, 0));
    }

    /// <summary>Sparks fall in an arc and die quickly; smoke rises, grows and fades.</summary>
    private void AgeParticles()
    {
        for (var i = _particles.Count - 1; i >= 0; i--)
        {
            var (dot, x, y, vx, vy, age) = _particles[i];
            var spark = ((Ellipse)dot).Width < 5;
            age++;
            if (age > (spark ? 10 : 40)) { _sparks.Children.Remove(dot); _particles.RemoveAt(i); continue; }
            x += vx; y += vy;
            if (spark) vy += 0.9; else vx *= 0.98;
            _particles[i] = (dot, x, y, vx, vy, age);
            Canvas.SetLeft(dot, x); Canvas.SetTop(dot, y);
            if (spark) dot.Opacity = 1 - age / 10.0;
            else { var g = 1 + age * 0.06; dot.RenderTransform = new ScaleTransform(g, g, 5, 4); dot.Opacity = 1 - age / 40.0; }
        }
    }
}
