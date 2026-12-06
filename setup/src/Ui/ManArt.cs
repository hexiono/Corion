using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace CorionSetup;

/// <summary>
/// Puts the detailed caveman (CaveMan.cs) into the scenes. Each scene's figure is still a 48x48 canvas with its
/// feet at (24, 46), so squash, lean and placement code is unchanged; the old stick paths are hidden and an
/// image of the posed caveman sits in the same box. Drawings are cached per pose.
/// </summary>
public partial class MainWindow
{
    private const double ManScale = 0.44; // 100-unit caveman into the 48-unit box
    private static readonly Dictionary<CavePose, ImageSource> ManCache = new();

    private static readonly CavePose[] ManRun = CavePoses.Run(CaveTool.Spear);
    private static readonly CavePose[] ManFlee = CavePoses.Flee();
    private static readonly CavePose ManCheer = CavePoses.Cheer(), ManCrouch = CavePoses.CheerCrouch();
    private static readonly CavePose[] ManStrike = CavePoses.Strike();
    private static readonly CavePose ManSad = CavePoses.Sad(), ManWindup = CavePoses.Windup(), ManThrow = CavePoses.Throw(), ManFollow = CavePoses.Follow(), ManSlump = CavePoses.Slump();
    private static readonly CavePose[] ManWave = { CavePoses.Wave(false), CavePoses.Wave(true) };

    private static ImageSource ManImage(CavePose pose, bool left = false)
    {
        if (left) return CaveMan.Draw(pose, true);
        if (!ManCache.TryGetValue(pose, out var image)) ManCache[pose] = image = CaveMan.Draw(pose);
        return image;
    }

    /// <summary>Shows the pose in a figure canvas (48 box, feet at 24,46), hiding its old stick paths.</summary>
    private static void SetMan(Canvas figure, CavePose pose)
    {
        var art = figure.Children.OfType<Image>().FirstOrDefault(i => (string)i.Tag == "man");
        if (art == null)
        {
            foreach (UIElement child in figure.Children) child.Visibility = Visibility.Collapsed;
            art = new Image { Tag = "man", Width = CaveMan.Frame.Width * ManScale, Height = CaveMan.Frame.Height * ManScale, Stretch = Stretch.Fill };
            RenderOptions.SetBitmapScalingMode(art, BitmapScalingMode.HighQuality);
            Canvas.SetLeft(art, 24 + CaveMan.Frame.Left * ManScale);
            Canvas.SetTop(art, 46 + CaveMan.Frame.Top * ManScale);
            figure.Children.Add(art);
        }
        art.Source = ManImage(pose);
    }

    /// <summary>A hand position in the 48-box of a figure.</summary>
    private static Point ManHand(CavePose pose, bool front)
    {
        var h = CaveMan.Hand(pose, front);
        return new Point(24 + h.X * ManScale, 46 + h.Y * ManScale);
    }

    // ---- Little loops on the end screens (finish, goodbye, repair failed) ----

    private readonly DispatcherTimer _manLoop = new() { Interval = TimeSpan.FromMilliseconds(1000.0 / 15) };
    private Image _manLoopImage;
    private CavePose[] _manLoopFrames;
    private int _manLoopTick, _manLoopHold;

    private void PlayManLoop(Image target, int hold, params CavePose[] frames)
    {
        _manLoopImage = target; _manLoopFrames = frames; _manLoopHold = Math.Max(1, hold); _manLoopTick = 0;
        target.Source = ManImage(frames[0]);
        if (!_motion || frames.Length < 2) { _manLoop.Stop(); return; }
        if (_manLoop.Tag == null) { _manLoop.Tick += (_, _) => { _manLoopTick++; if (_manLoopTick % _manLoopHold == 0) _manLoopImage.Source = ManImage(_manLoopFrames[_manLoopTick / _manLoopHold % _manLoopFrames.Length]); }; _manLoop.Tag = true; }
        _manLoop.Start();
    }
}
