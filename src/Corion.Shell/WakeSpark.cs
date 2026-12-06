using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Corion.Shell;

/// <summary>A few struck sparks over a tab that has just woken up. Nothing is drawn the rest of the time.</summary>
public sealed class WakeSpark : FrameworkElement
{
    public static readonly DependencyProperty CountProperty = DependencyProperty.Register(nameof(Count), typeof(int), typeof(WakeSpark), new PropertyMetadata(0, Woken));
    public static readonly DependencyProperty ProgressProperty = DependencyProperty.Register(nameof(Progress), typeof(double), typeof(WakeSpark), new FrameworkPropertyMetadata(1d, FrameworkPropertyMetadataOptions.AffectsRender));
    private static readonly Brush Hot = Brushes.Moccasin, Ember = Brushes.DarkOrange;
    public int Count { get => (int)GetValue(CountProperty); set => SetValue(CountProperty, value); }
    public double Progress { get => (double)GetValue(ProgressProperty); set => SetValue(ProgressProperty, value); }

    private static void Woken(DependencyObject target, DependencyPropertyChangedEventArgs args)
    {
        if ((int)args.NewValue == 0 || !ShellMotion.Enabled) return;
        ((WakeSpark)target).BeginAnimation(ProgressProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(620)) { FillBehavior = FillBehavior.Stop });
    }

    protected override void OnRender(DrawingContext drawing)
    {
        if (Progress >= 1 || ActualHeight <= 0) return;
        var out_ = 1 - Math.Pow(1 - Progress, 2); var middle = new Point(16, ActualHeight / 2);
        drawing.PushOpacity(1 - Progress);
        for (var k = 0; k < 9; k++)
        {
            var angle = k * 40 * Math.PI / 180 + .3; var far = 5 + out_ * (12 + k % 3 * 5);
            drawing.PushTransform(new RotateTransform(angle * 180 / Math.PI, middle.X, middle.Y));
            drawing.DrawRectangle(k % 2 == 0 ? Hot : Ember, null, new Rect(middle.X + far, middle.Y - .8, 4 - 2.5 * Progress, 1.6));
            drawing.Pop();
        }
        drawing.Pop();
    }
}
