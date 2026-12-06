using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Corion.Shell;

/// <summary>Finite animations for managed shell surfaces only; never animate a CEF HWND.</summary>
internal static class ShellMotion
{
    internal static readonly TimeSpan Control = TimeSpan.FromMilliseconds(100);
    internal static readonly TimeSpan Flyout = TimeSpan.FromMilliseconds(180);
    internal static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(120);
    internal static readonly TimeSpan Burn = TimeSpan.FromMilliseconds(820); // UI preview: room for the burn line to cross the tab
    internal static bool Enabled => SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;
    public static readonly DependencyProperty ReduceMotionProperty = DependencyProperty.RegisterAttached(
        "ReduceMotion", typeof(bool), typeof(ShellMotion), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits));
    public static bool GetReduceMotion(DependencyObject element) => (bool)element.GetValue(ReduceMotionProperty);
    public static void SetReduceMotion(DependencyObject element, bool value) => element.SetValue(ReduceMotionProperty, value);
    private static bool EnabledFor(DependencyObject element) => Enabled && !GetReduceMotion(element);

    internal static void OpenFlyout(FrameworkElement surface, bool allowMotion = true)
    {
        // Animate popup contents inside their separate HWND. Their dark native
        // background stays opaque throughout; the browser beneath is untouched.
        if (!EnabledFor(surface) || !allowMotion) return;
        var transform = new TranslateTransform();
        surface.SetCurrentValue(UIElement.RenderTransformProperty, transform);
        var motion = new DoubleAnimation(4, 0, Flyout)
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        };
        transform.BeginAnimation(TranslateTransform.YProperty, motion, HandoffBehavior.SnapshotAndReplace);
    }

    internal static void SettleHeader(FrameworkElement header, double offset)
    {
        // TranslatePoint includes an unfinished earlier settle. Preserve that
        // contribution when replacing its transform during a fast second drop.
        offset += header.RenderTransform.Value.OffsetX;
        var transform = new TranslateTransform();
        header.SetCurrentValue(UIElement.RenderTransformProperty, transform);
        if (!EnabledFor(header) || Math.Abs(offset) < .5) return;
        transform.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(offset, 0, Settle)
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        }, HandoffBehavior.SnapshotAndReplace);
    }

    public static readonly DependencyProperty FeedbackProperty = DependencyProperty.RegisterAttached(
        "Feedback", typeof(bool), typeof(ShellMotion), new PropertyMetadata(false, FeedbackChanged));
    public static bool GetFeedback(DependencyObject element) => (bool)element.GetValue(FeedbackProperty);
    public static void SetFeedback(DependencyObject element, bool value) => element.SetValue(FeedbackProperty, value);

    private static void FeedbackChanged(DependencyObject element, DependencyPropertyChangedEventArgs args)
    {
        if (element is not FrameworkElement surface) return;
        if ((bool)args.NewValue)
        {
            surface.MouseEnter += HoverChanged;
            surface.MouseLeave += HoverChanged;
        }
        else
        {
            surface.MouseEnter -= HoverChanged;
            surface.MouseLeave -= HoverChanged;
        }
    }

    private static void HoverChanged(object sender, System.Windows.Input.MouseEventArgs args)
    {
        if (sender is not System.Windows.Controls.Control control ||
            control.Template?.FindName("HoverFeedback", control) is not FrameworkElement surface) return;
        var opacity = control.IsMouseOver ? 1d : 0d;
        var previous = surface.Opacity;
        surface.BeginAnimation(UIElement.OpacityProperty, null);
        surface.SetCurrentValue(UIElement.OpacityProperty, opacity);
        if (!EnabledFor(surface)) return;
        // The animation keeps its end value: a template reapplies the value underneath, which hid the highlight again.
        surface.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(previous, opacity, Control)
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
        });
    }
}
