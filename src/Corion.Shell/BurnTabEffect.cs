using System.Windows;
using System.Windows.Media;

namespace Corion.Shell;

/// <summary>Native ember and char visuals driven by the tab's single burn Storyboard.</summary>
public sealed class BurnTabEffect : FrameworkElement
{
    public static readonly DependencyProperty IsBurningProperty = DependencyProperty.Register(
        nameof(IsBurning), typeof(bool), typeof(BurnTabEffect), new FrameworkPropertyMetadata(false, OnBurnChanged));

    public static readonly DependencyProperty EmberColorProperty = DependencyProperty.Register(
        nameof(EmberColor), typeof(Color), typeof(BurnTabEffect),
        new FrameworkPropertyMetadata(Color.FromRgb(255, 106, 0), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty EmberIntensityProperty = DependencyProperty.Register(
        nameof(EmberIntensity), typeof(double), typeof(BurnTabEffect),
        new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty CharProgressProperty = DependencyProperty.Register(
        nameof(CharProgress), typeof(double), typeof(BurnTabEffect),
        new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));

    public bool IsBurning { get => (bool)GetValue(IsBurningProperty); set => SetValue(IsBurningProperty, value); }
    public Color EmberColor { get => (Color)GetValue(EmberColorProperty); set => SetValue(EmberColorProperty, value); }
    public double EmberIntensity { get => (double)GetValue(EmberIntensityProperty); set => SetValue(EmberIntensityProperty, value); }
    public double CharProgress { get => (double)GetValue(CharProgressProperty); set => SetValue(CharProgressProperty, value); }

    public BurnTabEffect()
    {
        ClipToBounds = true;
    }

    private static void OnBurnChanged(DependencyObject target, DependencyPropertyChangedEventArgs args)
    {
        var effect = (BurnTabEffect)target;
        if (!(bool)args.NewValue) effect.ResetVisualState();
        effect.InvalidateVisual();
    }

    internal void ResetVisualState()
    {
        BeginAnimation(EmberColorProperty, null);
        BeginAnimation(EmberIntensityProperty, null);
        BeginAnimation(CharProgressProperty, null);
        SetCurrentValue(EmberColorProperty, Color.FromRgb(255, 106, 0));
        SetCurrentValue(EmberIntensityProperty, 0d);
        SetCurrentValue(CharProgressProperty, 0d);
    }

    // 1 Dec 2026: the tab burns like a strip of hide. A ragged edge eats across it, flame tongues stand on the edge,
    // the burnt part is char with embers dying in it, and ash flakes lift off. Solid shapes only, no glow.
    // Driven by the same three animated values as before (colour, intensity, progress).
    private static readonly Brush Char = Fixed(Color.FromRgb(16, 13, 12)), Scorch = Fixed(Color.FromRgb(58, 32, 18)), Core = Fixed(Color.FromRgb(255, 222, 140)), Ash = Fixed(Color.FromRgb(120, 112, 106));
    private static Brush Fixed(Color color) { var brush = new SolidColorBrush(color); brush.Freeze(); return brush; }

    protected override void OnRender(DrawingContext drawing)
    {
        base.OnRender(drawing);
        if (!IsBurning || ActualWidth <= 0 || ActualHeight <= 0) return;
        var width = ActualWidth; var height = ActualHeight;
        var intensity = Math.Clamp(EmberIntensity, 0, 1);
        var progress = Math.Clamp(CharProgress, 0, 1);
        var radius = Math.Min(9, height / 2);
        var front = -12 + (width + 24) * progress;
        var ember = Fixed(EmberColor);
        // A new drawing every other step of the burn, like the rest of the cave.
        var step = (int)(progress * 34);

        drawing.PushClip(new RectangleGeometry(new Rect(0, 0, width, height), radius, radius));
        drawing.DrawGeometry(Scorch, null, Edge(front + 7, height, step));
        drawing.DrawGeometry(ember, null, Edge(front + 2.5, height, step));
        drawing.DrawGeometry(Char, null, Edge(front - 1.5, height, step));
        // Embers still dying in the char.
        for (var k = 0; k < 10; k++)
        {
            var x = Noise(k, 1) * width; var behind = front - x;
            if (behind < 6 || behind > 70) continue;
            drawing.PushOpacity((1 - behind / 70) * (.5 + .5 * Noise(k, step)));
            drawing.DrawRectangle(ember, null, new Rect(x, 4 + Noise(k, 2) * (height - 8), 1.5 + Noise(k, 3) * 2.5, 1.4));
            drawing.Pop();
        }
        drawing.Pop();

        if (progress >= 1 || intensity <= .02) return;
        // Flame tongues stand along the burning edge and lean back.
        for (var k = 0; k < 5; k++)
        {
            var foot = height * (.98 - k * .2);
            var x = front + Bite(foot / height, step);
            if (x < -4 || x > width + 4) continue;
            var tall = (7 + 9 * Noise(k, step)) * (.5 + .5 * intensity);
            drawing.DrawGeometry(ember, null, Tongue(x, foot, 4.6, tall, -3 - 4 * Noise(k, step + 9)));
            drawing.DrawGeometry(Core, null, Tongue(x, foot, 2.2, tall * .55, -2));
        }
        // Ash drifts up off the burnt part.
        for (var k = 0; k < 7; k++)
        {
            var life = (progress * 2.6 + k * .143) % 1.0;
            var x = front - 8 - Noise(k, 5) * 26 + Math.Sin(life * 6 + k) * 3; var y = height * .7 - life * height;
            if (x < 0 || x > width) continue;
            drawing.PushOpacity(1 - life);
            drawing.DrawRectangle(k % 3 == 0 ? ember : Ash, null, new Rect(x, y, 2.2, 1.6));
            drawing.Pop();
        }
    }

    private static double Noise(int a, int b) { var v = Math.Sin(a * 127.1 + b * 311.7 + 11) * 43758.5453; return v - Math.Floor(v); }
    private static double Bite(double at, int step) => Math.Sin(at * 9 + 1) * 3 + (Noise((int)(at * 6), step / 2) - .5) * 5;

    private static Geometry Edge(double x, double height, int step)
    {
        var shape = new StreamGeometry();
        using (var path = shape.Open())
        {
            path.BeginFigure(new Point(-20, 0), true, true);
            for (var k = 0; k <= 8; k++) path.LineTo(new Point(x + Bite(k / 8.0, step), height * k / 8), true, true);
            path.LineTo(new Point(-20, height), true, true);
        }
        shape.Freeze(); return shape;
    }

    private static Geometry Tongue(double x, double foot, double half, double tall, double lean)
    {
        var shape = new StreamGeometry();
        using (var path = shape.Open())
        {
            path.BeginFigure(new Point(x - half, foot), true, true);
            path.BezierTo(new Point(x - half - 1, foot - tall * .5), new Point(x + lean - 1, foot - tall * .7), new Point(x + lean, foot - tall), true, true);
            path.BezierTo(new Point(x + lean + 2, foot - tall * .6), new Point(x + half + 1, foot - tall * .4), new Point(x + half, foot), true, true);
        }
        shape.Freeze(); return shape;
    }
}
