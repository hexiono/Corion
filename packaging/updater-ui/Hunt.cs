using System;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

using Corion.Shell;

namespace CorionUpdater;

/// <summary>
/// Copied from the Corion 5.0 Setup (Corion-Setup-5/src/Ui/Hunt.cs) so updating looks like installing.
/// Progress as a cave painting: a Bhimbetka-style hunter in white chalk chases an ochre-orange
/// deer across the rock and paints the trail behind him. Dust kicks up at their feet and each
/// has a soft shadow that shrinks when they leave the ground. At 100% the hunter jumps with his
/// arms up and the deer leaps away off the rock.
/// Frames are swapped path shapes (no bitmaps); positions, one clip and a few dust puffs change per tick.
/// </summary>
public partial class MainWindow
{
    private const double Ground = 108;
    private const double Scale = 1.45;

    // Hunter, 48x48 box, feet on y=46. Body = head + hourglass torso; limbs are strokes.
    private static readonly Geometry HunterBodyShape = Geometry.Parse("M20,7 A4,4 0 1 0 28,7 A4,4 0 1 0 20,7 Z M18,12 L30,12 L24,21 Z M24,21 L19,29 L29,29 Z");
    private static readonly Geometry[] HunterRun =
    {
        Geometry.Parse("M20,14 L13,20 M28,14 L35,13 M12,20 L46,8 M21,29 L15,37 L9,44 M27,29 L33,36 L40,37"),
        Geometry.Parse("M20,14 L14,21 M28,14 L35,14 M12,21 L46,10 M22,29 L21,37 L18,46 M26,29 L28,37 L31,46"),
        Geometry.Parse("M20,14 L13,20 M28,14 L35,13 M12,20 L46,8 M21,29 L17,37 L12,39 M27,29 L31,38 L35,46"),
        Geometry.Parse("M20,14 L14,21 M28,14 L35,14 M12,21 L46,10 M22,29 L21,37 L18,46 M26,29 L28,37 L31,46"),
    };
    private static readonly double[] HunterLift = { 3.5, 0, 3.5, 0 };
    private static readonly Geometry HunterCheer = Geometry.Parse("M20,13 L14,3 M28,13 L34,3 M34,3 L36,-16 M21,29 L17,46 M27,29 L31,46");

    // Deer, 48x40 box, hooves on y=38. Slim body, long neck, ear, branching antlers.
    private static readonly Geometry DeerBodyShape = Geometry.Parse(
        "M9,19 C11,13 20,12 28,13 C32,13 35,14 36,16 C35,21 30,22 24,22 C18,22 12,23 9,19 Z " +
        "M33,15 C35,11 37,8 39,6 L44,7.5 C45,8 44.5,9 43.5,9 L41,10 C39,13 38,16 36,19 Z " +
        "M39,6.5 L37.5,3 L40.8,5.3 Z");
    private const string DeerHead = "M39.5,6 C38.5,3 37,1 35,0 M38.2,3 L35.5,3.6 M40.8,5.6 C42,3 43.5,1 45.5,0.3 M42.4,3 L45,3.6 M9.5,17 L6,14 ";
    private static readonly Geometry[] DeerGallop =
    {
        Geometry.Parse(DeerHead + "M33,20 L38,26 L44,28 M31,21 L35,28 L40,31 M13,20 L7,26 L1,27 M15,21 L10,28 L5,31"),
        Geometry.Parse(DeerHead + "M33,20 L34,28 L31,34 M31,21 L31,29 L29,35 M13,20 L15,28 L18,34 M15,21 L17,29 L20,35"),
        Geometry.Parse(DeerHead + "M33,20 L35,29 L36,38 M31,21 L32,30 L33,38 M13,20 L10,27 L6,31 M15,21 L12,28 L9,33"),
        Geometry.Parse(DeerHead + "M33,20 L37,27 L41,32 M31,21 L34,28 L37,33 M13,20 L12,29 L11,38 M15,21 L15,30 L16,38"),
    };
    private static readonly double[] DeerLift = { 9, 3, 0, 0 };

    private double _huntWidth = -1;
    private readonly RectangleGeometry _trailClip = new();
    private readonly List<(Ellipse Puff, int Age)> _dust = new();

    /// <summary>Paints the whole trail once for the current width; progress only moves its clip.</summary>
    private void BuildTrail(double width)
    {
        _huntWidth = width;
        var random = new Random(8); // same marks every time
        var dabs = new GeometryGroup { FillRule = FillRule.Nonzero };
        var ghost = new StreamGeometry();
        using (var g = ghost.Open())
        {
            g.BeginFigure(new Point(0, TrailY(0)), false, false);
            for (double x = 6; x <= width; x += 6) g.LineTo(new Point(x, TrailY(x)), true, false);
        }
        for (double x = 2; x < width - 4; x += 5 + random.NextDouble() * 3)
        {
            // Short chalk marks with a little wobble, like finger-painted lines.
            var length = 6 + random.NextDouble() * 6;
            var thick = 2.4 + random.NextDouble() * 2.2;
            var angle = (random.NextDouble() - 0.5) * 18;
            var y = TrailY(x) + (random.NextDouble() - 0.5) * 2.4;
            dabs.Children.Add(new EllipseGeometry(new Point(x + length / 2, y), length / 2, thick / 2)
            {
                Transform = new RotateTransform(angle, x + length / 2, y),
            });
            // Now and then a dot pair above the line, like the dots around Bhimbetka figures.
            if (random.NextDouble() < 0.07)
            {
                dabs.Children.Add(new EllipseGeometry(new Point(x + 3, y - 10 - random.NextDouble() * 6), 1.6, 1.6));
                dabs.Children.Add(new EllipseGeometry(new Point(x + 9, y - 12 - random.NextDouble() * 6), 1.3, 1.3));
            }
        }
        dabs.Freeze();
        ghost.Freeze();
        TrailPaint.Data = dabs;
        TrailGhost.Data = ghost;
        TrailPaint.Clip = _trailClip;
        Canvas.SetLeft(ProgressPercent, width - 34);
        Canvas.SetTop(ProgressPercent, Ground + 8);
        HunterBody.Data = HunterBodyShape;
        DeerBody.Data = DeerBodyShape;
        Dust.Children.Clear();
        _dust.Clear();
    }

    private static double TrailY(double x) => Ground - 1 + 2.2 * Math.Sin(x / 37.0) + 1.2 * Math.Sin(x / 11.0);

    // Squash and stretch per drawing (x, y), feet planted: stretched in the air, squashed on contact.
    private static readonly (double X, double Y)[] HunterSquash = { (0.97, 1.04), (1.04, 0.95), (0.97, 1.04), (1.04, 0.95) };
    private static readonly (double X, double Y)[] DeerSquash = { (1.07, 0.95), (1.0, 1.0), (0.95, 1.05), (1.02, 0.98) };
    private double _boilHunter, _boilDeer;

    private void UpdateHunt()
    {
        var width = HuntStage.ActualWidth;
        if (width <= 0) return;
        var fresh = Math.Abs(width - _huntWidth) > 0.5;
        if (fresh) BuildTrail(width);
        // Drawn on twos: a new drawing every other tick (15 a second), never a smooth slide
        // under swapping legs, which is what made it look machine-made.
        if (_tick % 2 == 1 && !fresh) return;

        var run = width - 62; // he ends with the trail full; nothing runs ahead of him
        var hx = Math.Round(_percent / 100.0 * run);
        _trailClip.Rect = new Rect(0, 0, Math.Max(0, hx + 16), 160);
        ProgressPercent.Text = Math.Floor(_percent) + "%";

        // Boil: every third drawing the figures are "redrawn" a hair differently.
        if (_tick % 6 == 0)
        {
            var random = new Random(_tick);
            _boilHunter = (random.NextDouble() - 0.5) * 3.2;
            _boilDeer = (random.NextDouble() - 0.5) * 2.6;
        }


        double hunterLift, deerX, deerLift;
        (double X, double Y) hunterSquash, deerSquash;
        var done = _percent >= 100;
        if (done)
        {
            // Victory: crouch (anticipation), spring up stretched, land, again.
            // The deer bounds off with longer and longer leaps and fades.
            var hop = (_doneTicks % 12) / 12.0;
            SetMan(hop < 0.25 ? ManCrouch : ManCheer);
            hunterLift = hop < 0.25 ? 0 : Math.Sin((hop - 0.25) / 0.75 * Math.PI) * 11;
            hunterSquash = hop < 0.25 ? (1.07, 0.92) : hunterLift > 6 ? (0.95, 1.06) : (1.0, 1.0);
            var frame = (_tick / 4) % 4;
            DeerLegs.Data = DeerGallop[frame];
            deerX = hx + 84 + _doneTicks * _doneTicks * 0.35 + _doneTicks * 6;
            deerLift = DeerLift[frame] * 1.6;
            deerSquash = DeerSquash[frame];
            Deer.Opacity = DeerShadow.Opacity = 0;
        }
        else
        {
            // Each drawing is held for four ticks: a 4-drawing run cycle a little over half a second.
            var frame = (_tick / 4) % 4;
            SetMan(ManCarry[frame]);
            hunterLift = HunterLift[frame];
            hunterSquash = HunterSquash[frame];
            if (frame % 2 == 1 && _tick % 4 == 0) KickDust(hx + 10, Ground - 1, 0.9);

            var gallop = (_tick / 4 + 1) % 4; // a drawing out of step with the hunter, so they don't move in unison
            DeerLegs.Data = DeerGallop[gallop];
            deerX = Math.Round(hx + 82 + Math.Sin(_tick / 14.0) * 10);
            deerLift = DeerLift[gallop];
            deerSquash = DeerSquash[gallop];
            Deer.Opacity = DeerShadow.Opacity = 0; // updating: he carries the new stone, no deer
        }

        Pose(Hunter, hunterSquash, _boilHunter, 24, 46);
        Pose(Deer, deerSquash, _boilDeer, 24, 38);
        Canvas.SetLeft(Hunter, hx - 14);
        Canvas.SetTop(Hunter, Ground - 46 * Scale - hunterLift);
        PlaceShadow(HunterShadow, hx - 14 + 24 * Scale, hunterLift);
        Canvas.SetLeft(Deer, deerX);
        Canvas.SetTop(Deer, Ground - 38 * Scale - deerLift);
        PlaceShadow(DeerShadow, deerX + 24 * Scale, deerLift);
        AgeDust();
    }

    /// <summary>Squash/stretch and a slight lean (the boil) about the feet, then the figure's size.</summary>
    private static void Pose(Canvas figure, (double X, double Y) squash, double lean, double feetX, double feetY)
    {
        figure.RenderTransform = new TransformGroup
        {
            Children =
            {
                new ScaleTransform(squash.X, squash.Y, feetX, feetY),
                new SkewTransform(lean, 0, feetX, feetY),
                new ScaleTransform(Scale, Scale),
            },
        };
    }

    /// <summary>Shadow under a figure: smaller and fainter the higher it is off the ground.</summary>
    private static void PlaceShadow(Ellipse shadow, double centreX, double lift)
    {
        var scale = Math.Max(0.55, 1 - lift / 22.0);
        shadow.RenderTransform = new ScaleTransform(scale, scale, shadow.Width / 2, shadow.Height / 2);
        Canvas.SetLeft(shadow, centreX - shadow.Width / 2);
        Canvas.SetTop(shadow, Ground + 1);
    }

    private void KickDust(double x, double y, double strength)
    {
        if (!_motion) return;
        var puff = new Ellipse { Width = 6, Height = 4, Fill = new SolidColorBrush(Color.FromArgb(0x70, 0xEF, 0xE9, 0xDE)), RenderTransformOrigin = new Point(0.5, 0.5) };
        puff.Tag = strength;
        Canvas.SetLeft(puff, x - 3);
        Canvas.SetTop(puff, y - 2);
        Dust.Children.Add(puff);
        _dust.Add((puff, 0));
    }

    private void AgeDust()
    {
        for (var i = _dust.Count - 1; i >= 0; i--)
        {
            var (puff, age) = _dust[i];
            age++;
            if (age > 16) { Dust.Children.Remove(puff); _dust.RemoveAt(i); continue; }
            _dust[i] = (puff, age);
            var grow = 1 + age * 0.18 * (double)puff.Tag;
            puff.RenderTransform = new TransformGroup { Children = { new ScaleTransform(grow, grow), new TranslateTransform(-age * 0.8, -age * 0.5) } };
            puff.Opacity = 1 - age / 16.0;
        }
    }

    // ---- The detailed caveman (src/Corion.Shell/Art). Updating: he carries the new stone slab along the trail. ----
    private static readonly CavePose[] ManCarry = CavePoses.Carry();
    private static readonly CavePose ManCheer = CavePoses.Cheer(), ManCrouch = CavePoses.CheerCrouch();
    private static readonly Dictionary<CavePose, ImageSource> ManCache = new();

    private void SetMan(CavePose pose)
    {
        var art = Hunter.Children.OfType<Image>().FirstOrDefault();
        if (art == null)
        {
            foreach (UIElement child in Hunter.Children) child.Visibility = Visibility.Collapsed;
            art = new Image { Width = CaveMan.Frame.Width * 0.44, Height = CaveMan.Frame.Height * 0.44, Stretch = Stretch.Fill };
            RenderOptions.SetBitmapScalingMode(art, BitmapScalingMode.HighQuality);
            Canvas.SetLeft(art, 24 + CaveMan.Frame.Left * 0.44);
            Canvas.SetTop(art, 46 + CaveMan.Frame.Top * 0.44);
            Hunter.Children.Add(art);
        }
        if (!ManCache.TryGetValue(pose, out var image)) ManCache[pose] = image = CaveMan.Draw(pose);
        art.Source = image;
    }
}
