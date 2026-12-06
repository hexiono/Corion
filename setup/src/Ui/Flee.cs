using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace CorionSetup;

/// <summary>
/// Uninstall progress: the same cave-painting man, now without his spear, runs the other way
/// (the whole stage is mirrored) with a woolly mammoth thundering after him. He still paints the
/// trail as he goes. At 100% the mammoth gives up, stops and raises its trunk, and the man runs off
/// the rock. Same drawing rules as the hunt: on twos, held drawings, squash and stretch, boil.
/// </summary>
public partial class MainWindow
{
    // Man in a panic: arms flung up, no spear. Legs are the hunt's run cycle.
    private static readonly Geometry[] FleeRun =
    {
        Geometry.Parse("M20,14 L13,7 L10,1 M28,14 L35,8 L39,2 M21,29 L15,37 L9,44 M27,29 L33,36 L40,37"),
        Geometry.Parse("M20,14 L13,10 L7,9 M28,14 L36,11 L42,10 M22,29 L21,37 L18,46 M26,29 L28,37 L31,46"),
        Geometry.Parse("M20,14 L12,6 L11,0 M28,14 L36,7 L38,1 M21,29 L17,37 L12,39 M27,29 L31,38 L35,46"),
        Geometry.Parse("M20,14 L13,10 L7,9 M28,14 L36,11 L42,10 M22,29 L21,37 L18,46 M26,29 L28,37 L31,46"),
    };

    // Woolly mammoth, 84×64 box facing +x, feet on y=62: domed head and hump, shaggy fringe, curled trunk, tusk.
    private static readonly Geometry MammothBodyShape = Geometry.Parse(
        "M10,34 C8,18 22,7 38,8 C48,8 55,11 60,17 C66,16 72,21 73,29 C74,35 72,40 70,43 L66,43 " +
        "C66,38 64,36 60,36 C58,42 52,46 44,46 L24,46 C16,46 11,42 10,34 Z");
    private static readonly Geometry MammothHair = Geometry.Parse(
        "M14,44 L12,51 M19,46 L18,52 M25,46 L24,53 M31,46 L30,52 M37,46 L37,53 M43,46 L43,52 M50,44 L51,50 M10,32 L3,37 M58,20 C55,24 56,30 60,31");
    private static readonly Geometry[] MammothLegs =
    {
        Geometry.Parse("M18,44 L13,61 M27,45 L29,61 M52,43 L47,61 M60,41 L65,61"),
        Geometry.Parse("M18,44 L18,61 M27,45 L25,61 M52,43 L54,61 M60,41 L58,61"),
        Geometry.Parse("M18,44 L23,61 M27,45 L21,60 M52,43 L59,61 M60,41 L53,60"),
        Geometry.Parse("M18,44 L18,61 M27,45 L25,61 M52,43 L54,61 M60,41 L58,61"),
    };
    private static readonly Geometry MammothTrunkDown = Geometry.Parse("M71,40 C75,48 75,54 71,58 C69,60 67,59 67,57");
    private static readonly Geometry MammothTrunkUp = Geometry.Parse("M71,36 C77,30 80,22 78,14 C77,11 74,11 74,14");
    private static readonly Geometry MammothTusk = Geometry.Parse("M66,40 C70,47 79,47 84,38");
    private static readonly double[] MammothDrop = { 0, 2, 0, 2 }; // heavy: it sinks on each footfall

    private Canvas _mammoth;
    private Path _mammothLegs, _mammothTrunk;
    private Ellipse _mammothShadow;

    private void EnsureMammoth()
    {
        if (_mammoth != null) return;
        var ochre = new SolidColorBrush(Color.FromRgb(0xC8, 0x69, 0x3A));
        _mammoth = new Canvas { Width = 84, Height = 64 };
        _mammothLegs = new Path { Stroke = ochre, StrokeThickness = 5, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
        _mammothTrunk = new Path { Stroke = ochre, StrokeThickness = 4.5, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, Data = MammothTrunkDown };
        _mammoth.Children.Add(_mammothLegs);
        _mammoth.Children.Add(new Path { Data = MammothBodyShape, Fill = ochre });
        _mammoth.Children.Add(new Path { Data = MammothHair, Stroke = ochre, StrokeThickness = 2.2, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
        _mammoth.Children.Add(_mammothTrunk);
        _mammoth.Children.Add(new Path { Data = MammothTusk, Stroke = new SolidColorBrush(Color.FromRgb(0xEF, 0xE9, 0xDE)), StrokeThickness = 2.6, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
        _mammoth.Children.Add(new Ellipse { Width = 3, Height = 3, Fill = new SolidColorBrush(Color.FromRgb(0x24, 0x18, 0x10)), Margin = new Thickness(64.5, 24.5, 0, 0) });
        _mammothShadow = new Ellipse { Width = 80, Height = 8, Fill = new SolidColorBrush(Color.FromArgb(0x73, 0, 0, 0)) };
        // Behind the man in drawing order.
        var at = HuntStage.Children.IndexOf(HunterShadow);
        HuntStage.Children.Insert(at, _mammothShadow);
        HuntStage.Children.Insert(at + 1, _mammoth);
    }

    /// <summary>Mirrors the stage for uninstall (running the other way); the % label is mirrored back so it reads.</summary>
    private void SetStageDirection(bool reversed)
    {
        HuntStage.RenderTransformOrigin = new Point(0.5, 0.5);
        HuntStage.RenderTransform = new ScaleTransform(reversed ? -1 : 1, 1);
        ProgressPercent.RenderTransformOrigin = new Point(0.5, 0.5);
        ProgressPercent.RenderTransform = new ScaleTransform(reversed ? -1 : 1, 1);
        EnsureMammoth();
        _mammoth.Visibility = _mammothShadow.Visibility = reversed ? Visibility.Visible : Visibility.Collapsed;
        Deer.Visibility = DeerShadow.Visibility = reversed ? Visibility.Collapsed : Visibility.Visible;
        Hunter.Opacity = HunterShadow.Opacity = 1;
    }

    private void UpdateFlee(double hx, double run)
    {
        double manX = hx, manLift, mamX, mamDrop;
        (double X, double Y) manSquash, mamSquash;
        var frame = (_tick / 4) % 4;
        if (_percent >= 100)
        {
            // He keeps running off the rock and fades; the mammoth pulls up, trunk raised, stamping.
            manX = run + _doneTicks * 7;
            SetMan(Hunter, ManFlee[frame]);
            manLift = HunterLift[frame];
            manSquash = HunterSquash[frame];
            Hunter.Opacity = HunterShadow.Opacity = Math.Max(0, 1 - _doneTicks / 24.0);
            var brake = Math.Min(_doneTicks, 8);
            mamX = run - 112 + brake * 5 - brake * brake * 0.3;
            _mammothLegs.Data = MammothLegs[_doneTicks < 8 ? 2 : (_doneTicks / 6) % 2 == 0 ? 1 : 0];
            _mammothTrunk.Data = _doneTicks < 6 ? MammothTrunkDown : MammothTrunkUp;
            mamDrop = 0;
            mamSquash = _doneTicks < 8 ? (1.05, 0.96) : (1.0, 1.0);
        }
        else
        {
            SetMan(Hunter, ManFlee[frame]);
            manLift = HunterLift[frame];
            manSquash = HunterSquash[frame];
            if (frame % 2 == 1 && _tick % 4 == 0) KickDust(manX + 10, Ground - 1, 0.9);
            // The mammoth gains and drops back a little, never quite catching him.
            var gait = (_tick / 4 + 2) % 4;
            _mammothLegs.Data = MammothLegs[gait];
            _mammothTrunk.Data = MammothTrunkDown;
            mamX = Math.Round(hx - 128 + Math.Sin(_tick / 16.0) * 12);
            mamDrop = MammothDrop[gait];
            mamSquash = gait % 2 == 1 ? (1.04, 0.96) : (0.98, 1.02);
            if (gait % 2 == 1 && _tick % 4 == 0) KickDust(mamX + 70, Ground - 1, 1.5);
        }

        Pose(Hunter, manSquash, _boilHunter, 24, 46);
        Pose(_mammoth, mamSquash, _boilDeer * 0.6, 42, 62);
        Canvas.SetLeft(Hunter, manX - 14);
        Canvas.SetTop(Hunter, Ground - 46 * Scale - manLift);
        PlaceShadow(HunterShadow, manX - 14 + 24 * Scale, manLift);
        Canvas.SetLeft(_mammoth, mamX);
        Canvas.SetTop(_mammoth, Ground - 62 * Scale + mamDrop);
        PlaceShadow(_mammothShadow, mamX + 42 * Scale, 0);
    }
}
