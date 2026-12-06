using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace CorionSetup;

/// <summary>
/// Intro, about 5 s (redone 1 Dec 2026): pitch black. Flint strikes flash the cave for a moment; the third one lights a
/// fire and the cave painting comes out of the dark. The caveman takes his spear, winds up and throws. It hits the rock,
/// the wall cracks, and CORION is knocked out of the stone letter by letter. The letters then move to their place on the
/// welcome screen. The man and the fire are drawn on twos like the other scenes; spear, rock and letters move at full rate.
/// Any key or click skips; no intro without motion. Preview: intro-at=2.7 holds that moment for a picture.
/// </summary>
public partial class MainWindow
{
    private const double StrikeOne = 0.45, StrikeTwo = 0.9, StrikeThree = 1.35, TakeSpear = 1.85, Wind = 2.2, Release = 2.62, Hit = 2.9, FirstLetter = 3.02, LetterGap = 0.1, Home = 4.25, Done = 4.95;
    private const double IntroWordScale = 1.55;
    private readonly System.Diagnostics.Stopwatch _introClock = new();
    private readonly List<(Polygon Chip, Vector Speed, Point Start, double Born, double Spin)> _introChips = new();
    private readonly List<Path> _introCracks = new();
    private TimeSpan _introLastFrame;
    private int _introDrawing = -1, _introLettersOut;
    private Point _introFire, _introHit;
    private RadialGradientBrush _introLight;
    private Vector _introHomeShift;
    private bool _introHomeKnown, _introRockHit;

    private static readonly CavePose IntroHold = CavePoses.Stand(CaveTool.Spear);
    private static readonly CavePose IntroWind = Aim(CavePoses.Windup()), IntroStep = Aim(CavePose.Lerp(CavePoses.Windup(), CavePoses.Throw(), 0.45));
    private static CavePose Aim(CavePose pose) { pose = pose.Clone(); pose.Tool = CaveTool.Spear; pose.ToolAngle = 100 - pose.FrontArm - pose.FrontElbow; return pose; }

    private void PlayCaveIntro()
    {
        if (!_motion) { PlayIntro(); return; }
        IntroStage.Visibility = Visibility.Visible;
        IntroStage.UpdateLayout();
        double w = IntroStage.ActualWidth, h = IntroStage.ActualHeight;
        // The welcome screen's dark pool behind its text comes back when the word goes home.
        WelcomeWash.BeginAnimation(OpacityProperty, null); WelcomeWash.Opacity = 0;
        _introFire = new Point(w * 0.27, h * 0.8);
        _introHit = new Point(w * 0.5, h * 0.27);

        CorionWordmark.WordmarkLetters.Build(IntroWord, 58);
        foreach (UIElement letter in IntroWord.Children) { letter.RenderTransformOrigin = new Point(0.5, 0.5); letter.RenderTransform = new ScaleTransform(1, 1); }
        IntroWord.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Canvas.SetLeft(IntroWord, (w - IntroWord.DesiredSize.Width) / 2);
        Canvas.SetTop(IntroWord, h * 0.43 - IntroWord.DesiredSize.Height / 2);
        IntroWord.RenderTransform = new TransformGroup { Children = { new ScaleTransform(IntroWordScale, IntroWordScale, IntroWord.DesiredSize.Width / 2, IntroWord.DesiredSize.Height / 2), new TranslateTransform() } };

        // Firelight: a hole in the dark around the fire.
        _introLight = new RadialGradientBrush { MappingMode = BrushMappingMode.Absolute, Center = _introFire, GradientOrigin = _introFire };
        _introLight.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0, 0, 0), 0));
        _introLight.GradientStops.Add(new GradientStop(Color.FromArgb(0x2C, 0, 0, 0), 0.5));
        _introLight.GradientStops.Add(new GradientStop(Colors.Black, 1));
        IntroDark.OpacityMask = null;

        IntroSpear.Data = Geometry.Parse("M0,0 L-118,0 M0,0 L-17,-5 L-13,0 L-17,5 Z");
        IntroSpear.Visibility = Visibility.Hidden;
        BuildCracks();
        _introDrawing = -1; _introLettersOut = 0; _introRockHit = _introHomeKnown = false;
        _introLastFrame = TimeSpan.MinValue;
        _introClock.Restart();
        CompositionTarget.Rendering -= OnIntroFrame;
        CompositionTarget.Rendering += OnIntroFrame;
        IntroFrame(0);
    }

    private void OnIntroFrame(object sender, EventArgs e)
    {
        var now = ((RenderingEventArgs)e).RenderingTime; // the same frame can be reported twice
        if (now == _introLastFrame) return;
        _introLastFrame = now;
        var t = _introClock.Elapsed.TotalSeconds;
        if (App.IntroAt is { } hold && t >= hold) t = hold;
        IntroFrame(t);
    }

    private static double Ease(double k) => k <= 0 ? 0 : k >= 1 ? 1 : 1 - Math.Pow(1 - k, 3);
    private static double Part(double t, double from, double to) => Math.Max(0, Math.Min(1, (t - from) / (to - from)));

    private void IntroFrame(double t)
    {
        if (t >= Done) { EndCaveIntro(); return; }
        var drawing = (int)(t * 15);
        if (drawing != _introDrawing) { _introDrawing = drawing; DrawIntroFigures(t, drawing); }

        // Light: a flash per strike, then the fire's circle opens over the painting and the last part lifts it all.
        var lit = Part(t, StrikeThree, StrikeThree + 0.55);
        if (lit <= 0)
        {
            double Flash(double at) => t < at ? 0 : Math.Max(0, 1 - (t - at) / 0.16);
            IntroDark.OpacityMask = null;
            IntroDark.Opacity = 1 - 0.55 * Math.Max(Flash(StrikeOne), Flash(StrikeTwo));
        }
        else
        {
            IntroDark.OpacityMask = _introLight;
            var flicker = 1 + 0.035 * Math.Sin(drawing * 1.9) + 0.02 * Math.Sin(drawing * 4.3);
            _introLight.RadiusX = _introLight.RadiusY = Math.Max(1, IntroStage.ActualWidth * (0.12 + 0.78 * Ease(lit)) * flicker);
            IntroDark.Opacity = 1 - Ease(Part(t, Home, Done));
        }

        // The throw.
        if (t >= Release)
        {
            var hand = IntroHand(IntroStep);
            var k = Part(t, Release, Hit);
            var at = new Point(hand.X + (_introHit.X - hand.X) * k, hand.Y + (_introHit.Y - hand.Y) * k - Math.Sin(k * Math.PI) * 34);
            var slope = (_introHit.Y - hand.Y - Math.Cos(k * Math.PI) * Math.PI * 34) / (_introHit.X - hand.X);
            var quiver = t > Hit ? Math.Sin((t - Hit) * 62) * 5 * Math.Max(0, 1 - (t - Hit) / 0.55) : 0;
            IntroSpear.Visibility = Visibility.Visible;
            IntroSpear.RenderTransform = new TransformGroup { Children = { new RotateTransform(Math.Atan(slope) * 180 / Math.PI + quiver), new TranslateTransform(at.X, at.Y) } };
        }

        // The hit: rock chips, cracks and a short jolt.
        if (t >= Hit && !_introRockHit) { _introRockHit = true; ThrowChips(_introHit, 26, 330, Hit); }
        for (var i = 0; i < _introCracks.Count; i++)
        {
            var grow = Ease(Part(t, Hit + i * 0.012, Hit + 0.3 + i * 0.012));
            _introCracks[i].Visibility = grow > 0 ? Visibility.Visible : Visibility.Hidden;
            _introCracks[i].StrokeDashOffset = (1 - grow) * 600;
        }
        var jolt = t < Hit ? 0 : Math.Max(0, 1 - (t - Hit) / 0.32) * 9;
        for (var i = 0; i < _introLettersOut; i++) jolt = Math.Max(jolt, Math.Max(0, 1 - (t - FirstLetter - i * LetterGap) / 0.12) * 3.2);
        IntroShake.X = Math.Sin(t * 95) * jolt; IntroShake.Y = Math.Cos(t * 83) * jolt * 0.7;

        // Letters are knocked out of the wall, middle first.
        var order = new[] { 2, 3, 1, 4, 0, 5 };
        for (var i = 0; i < order.Length && i < IntroWord.Children.Count; i++)
        {
            var letter = IntroWord.Children[order[i]];
            var born = FirstLetter + i * LetterGap;
            var k = Part(t, born, born + 0.22);
            if (k > 0 && i >= _introLettersOut)
            {
                _introLettersOut = i + 1;
                var centre = letter.TranslatePoint(new Point(letter.RenderSize.Width / 2, letter.RenderSize.Height * 0.6), IntroCanvas);
                ThrowChips(centre, 9, 190, born);
            }
            letter.Opacity = k > 0 ? 1 : 0;
            // Lands a little large, settles with one small overshoot.
            var size = 1 + 0.42 * Math.Pow(1 - k, 2) - 0.07 * Math.Sin(k * Math.PI);
            ((ScaleTransform)letter.RenderTransform).ScaleX = ((ScaleTransform)letter.RenderTransform).ScaleY = size;
        }
        MoveChips(t);

        // Home: the word travels to its place on the welcome screen while the cave opens up.
        var go = Part(t, Home, Done - 0.05);
        if (go > 0)
        {
            if (!_introHomeKnown)
            {
                _introHomeKnown = true;
                var from = new Point(Canvas.GetLeft(IntroWord), Canvas.GetTop(IntroWord));
                _introHomeShift = Wordmark.TranslatePoint(new Point(0, 0), IntroCanvas) - from;
            }
            var smooth = go < 0.5 ? 4 * go * go * go : 1 - Math.Pow(-2 * go + 2, 3) / 2;
            var group = (TransformGroup)IntroWord.RenderTransform;
            var scale = (ScaleTransform)group.Children[0]; var shift = (TranslateTransform)group.Children[1];
            scale.ScaleX = scale.ScaleY = IntroWordScale + (1 - IntroWordScale) * smooth;
            shift.X = _introHomeShift.X * smooth; shift.Y = _introHomeShift.Y * smooth;
        }
        WelcomeWash.Opacity = Ease(go);
        IntroFade.Opacity = 1 - Part(t, Home, Home + 0.3);
        IntroSkip.Opacity = 1 - Part(t, Home, Home + 0.2);
    }

    private const double IntroManScale = 1.6;

    private Point IntroFeet => new(_introFire.X - 102, _introFire.Y + 4);

    private Point IntroHand(CavePose pose)
    {
        var hand = CaveMan.Hand(pose, true);
        return new Point(IntroFeet.X + hand.X * IntroManScale, IntroFeet.Y + hand.Y * IntroManScale);
    }

    private void DrawIntroFigures(double t, int drawing)
    {
        CavePose pose;
        if (t < TakeSpear)
        {
            // Raise, strike, recoil, timed so each strike lands on its flash.
            double Near(double at) => t - at;
            pose = t > StrikeThree ? ManStrike[2] : ManStrike[0];
            foreach (var at in new[] { StrikeOne, StrikeTwo, StrikeThree })
                if (Near(at) >= -0.02 && Near(at) < 0.1) pose = ManStrike[1];
                else if (Near(at) >= 0.1 && Near(at) < 0.24) pose = ManStrike[2];
        }
        else if (t < Wind) pose = IntroHold;
        else if (t < Release - 0.07) pose = IntroWind;
        else if (t < Release) pose = IntroStep;
        else if (t < Release + 0.13) pose = ManThrow;
        else if (t < Hit + 0.12) pose = ManFollow;
        else pose = drawing / 3 % 2 == 0 ? ManCheer : ManCrouch;
        IntroMan.Source = ManImage(pose);
        IntroMan.Width = CaveMan.Frame.Width * IntroManScale; IntroMan.Height = CaveMan.Frame.Height * IntroManScale;
        Canvas.SetLeft(IntroMan, IntroFeet.X + CaveMan.Frame.Left * IntroManScale);
        Canvas.SetTop(IntroMan, IntroFeet.Y + CaveMan.Frame.Top * IntroManScale - (pose == ManCheer ? 12 : 0));
        Canvas.SetLeft(IntroShadow, IntroFeet.X - IntroShadow.Width / 2); Canvas.SetTop(IntroShadow, IntroFeet.Y - 4);
        // Before the first strike there is nothing to see.
        IntroMan.Opacity = IntroShadow.Opacity = 1;

        // Sticks, sparks and flames.
        IntroFireArt.Children.Clear();
        var random = new Random(drawing * 13 + 3);
        double J(double range) => (random.NextDouble() - 0.5) * range;
        var sticks = Geometry.Parse($"M{_introFire.X - 26:0},{_introFire.Y:0} L{_introFire.X + 24:0},{_introFire.Y - 9:0} M{_introFire.X - 24:0},{_introFire.Y - 9:0} L{_introFire.X + 26:0},{_introFire.Y:0} M{_introFire.X - 16:0},{_introFire.Y + 3:0} L{_introFire.X + 15:0},{_introFire.Y + 2:0}");
        IntroFireArt.Children.Add(new Path { Data = sticks, Stroke = CaveMan.Wood, StrokeThickness = 5, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
        foreach (var at in new[] { StrikeOne, StrikeTwo, StrikeThree })
        {
            var age = t - at;
            if (age < 0 || age > 0.3) continue;
            for (var i = 0; i < 12; i++)
            {
                var angle = -Math.PI * (0.1 + 0.8 * random.NextDouble());
                var far = 10 + age * 210 * (0.4 + random.NextDouble());
                var spark = new Ellipse { Width = 3.4, Height = 3.4, Fill = new SolidColorBrush(i % 2 == 0 ? FlameCore : Ember) };
                Canvas.SetLeft(spark, _introFire.X - 22 + Math.Cos(angle) * far); Canvas.SetTop(spark, _introFire.Y - 26 + Math.Sin(angle) * far + age * age * 260);
                IntroFireArt.Children.Add(spark);
            }
        }
        var flame = Ease(Part(t, StrikeThree + 0.06, StrikeThree + 0.6));
        if (flame <= 0) return;
        var height = 16 + 62 * flame;
        foreach (var (dx, scale, color) in new[] { (-13.0, 0.68, Ember), (13.0, 0.74, Ember), (0.0, 1.0, Ember), (0.0, 0.55, FlameCore) })
        {
            var x = _introFire.X + dx * flame;
            var tip = new Point(x + J(9 * flame), _introFire.Y - 8 - height * scale + J(9));
            var wide = (13 + 9 * flame) * (scale < 0.6 ? 0.6 : 1);
            var figure = new PathFigure { StartPoint = new Point(x - wide, _introFire.Y - 4), IsClosed = true };
            figure.Segments.Add(new BezierSegment(new Point(x - wide - 3, _introFire.Y - height * scale * 0.45), new Point(tip.X - 5 + J(4), tip.Y + height * scale * 0.3), tip, true));
            figure.Segments.Add(new BezierSegment(new Point(tip.X + 5 + J(4), tip.Y + height * scale * 0.3), new Point(x + wide + 3, _introFire.Y - height * scale * 0.45), new Point(x + wide, _introFire.Y - 4), true));
            IntroFireArt.Children.Add(new Path { Data = new PathGeometry(new[] { figure }), Fill = new SolidColorBrush(color) });
        }
    }

    // Jagged lines out of the hit, the same every time.
    private void BuildCracks()
    {
        foreach (var crack in _introCracks) IntroCanvasCracks.Children.Remove(crack);
        _introCracks.Clear();
        var random = new Random(21);
        for (var i = 0; i < 9; i++)
        {
            var angle = Math.PI * 2 * i / 9 + (random.NextDouble() - 0.5) * 0.5;
            var length = 38 + random.NextDouble() * 62;
            var geometry = new StreamGeometry();
            using (var g = geometry.Open())
            {
                g.BeginFigure(_introHit, false, false);
                for (var step = 1; step <= 5; step++)
                {
                    var bend = angle + (random.NextDouble() - 0.5) * 0.4;
                    g.LineTo(new Point(_introHit.X + Math.Cos(bend) * length * step / 5, _introHit.Y + Math.Sin(bend) * length * step / 5), true, true);
                }
            }
            geometry.Freeze();
            // Dash of one full length: moving its offset draws the line from the hit outwards.
            var crack = new Path { Data = geometry, Stroke = new SolidColorBrush(Color.FromRgb(0x0A, 0x07, 0x05)), StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 600, 600 }, Visibility = Visibility.Hidden, StrokeLineJoin = PenLineJoin.Round };
            crack.StrokeThickness = 1.8; crack.StrokeDashArray = new DoubleCollection { 600, 600 };
            IntroCanvasCracks.Children.Add(crack);
            _introCracks.Add(crack);
        }
    }

    private void ThrowChips(Point from, int count, double strength, double born)
    {
        var random = new Random((int)(from.X * 7 + count));
        for (var i = 0; i < count; i++)
        {
            var size = 3 + random.NextDouble() * 7;
            var chip = new Polygon
            {
                Points = new PointCollection { new(-size, -size * 0.4), new(size * 0.2, -size * 0.8), new(size, size * 0.3), new(-size * 0.3, size * 0.8) },
                Fill = i % 3 == 0 ? CaveMan.Rock : new SolidColorBrush(i % 3 == 1 ? Color.FromRgb(0x6B, 0x5A, 0x4A) : Color.FromRgb(0xA8, 0x8A, 0x68)),
            };
            var angle = random.NextDouble() * Math.PI * 2;
            var speed = strength * (0.35 + random.NextDouble());
            IntroChips.Children.Add(chip);
            _introChips.Add((chip, new Vector(Math.Cos(angle) * speed, Math.Sin(angle) * speed - strength * 0.35), from, born, (random.NextDouble() - 0.5) * 900));
        }
    }

    private void MoveChips(double t)
    {
        for (var i = _introChips.Count - 1; i >= 0; i--)
        {
            var (chip, speed, start, born, spin) = _introChips[i];
            var age = t - born;
            if (age > 0.9) { IntroChips.Children.Remove(chip); _introChips.RemoveAt(i); continue; }
            chip.Opacity = Math.Min(1, (0.9 - age) / 0.3);
            chip.RenderTransform = new TransformGroup { Children = { new RotateTransform(spin * age), new TranslateTransform(start.X + speed.X * age, start.Y + speed.Y * age + 520 * age * age) } };
        }
    }

    private void OnSkipIntro(object sender, MouseButtonEventArgs e) => EndCaveIntro();

    private void EndCaveIntro()
    {
        if (IntroStage.Visibility != Visibility.Visible) return;
        CompositionTarget.Rendering -= OnIntroFrame;
        _introClock.Stop();
        IntroStage.Visibility = Visibility.Collapsed;
        WelcomeWash.Opacity = 1;
        IntroChips.Children.Clear(); _introChips.Clear(); IntroFireArt.Children.Clear();
        // The letters are already in place: only the rest of the welcome screen comes in.
        foreach (UIElement letter in Wordmark.Children) { letter.Opacity = 1; ((TranslateTransform)letter.RenderTransform).Y = 0; }
        PlayIntro(lettersIn: true);
    }
}
