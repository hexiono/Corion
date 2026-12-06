using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace Corion.Shell;

/// <summary>The sleeve and the record label share one transient cover image.</summary>
internal sealed class VinylArtworkView : Viewbox, IDisposable
{
    private readonly ImageBrush sleeveCover = new() { Stretch = Stretch.UniformToFill };
    private readonly ImageBrush labelCover = new() { Stretch = Stretch.UniformToFill };
    private readonly Border sleeve;
    private readonly Ellipse label;
    private readonly RotateTransform rotation = new();
    private bool spinning;
    internal ImageSource? Artwork => sleeveCover.ImageSource;
    internal bool IsSpinning => spinning;

    internal VinylArtworkView(bool withSleeve)
    {
        Stretch = Stretch.Uniform;
        var canvas = new Canvas { Width = withSleeve ? 254 : 168, Height = 184 };
        var record = new Canvas { Width = 164, Height = 164, RenderTransformOrigin = new Point(.5, .5), RenderTransform = rotation };
        Canvas.SetLeft(record, withSleeve ? 88 : 2); Canvas.SetTop(record, 10);
        record.Children.Add(new Ellipse { Width = 164, Height = 164, Fill = new RadialGradientBrush(Color.FromRgb(36, 36, 38), Color.FromRgb(7, 7, 8)), Stroke = new SolidColorBrush(Color.FromRgb(76, 76, 80)), StrokeThickness = 1 });
        for (var diameter = 148; diameter >= 74; diameter -= 8)
        {
            var groove = new Ellipse { Width = diameter, Height = diameter, Stroke = new SolidColorBrush(Color.FromArgb(75, 106, 106, 110)), StrokeThickness = .7 };
            Canvas.SetLeft(groove, (164 - diameter) / 2d); Canvas.SetTop(groove, (164 - diameter) / 2d); record.Children.Add(groove);
        }
        record.Children.Add(new System.Windows.Shapes.Path { Data = Geometry.Parse("M16,52 A72,72 0 0 1 52,16 M20,59 A66,66 0 0 1 59,20 M112,149 A72,72 0 0 1 149,112"), Stroke = new SolidColorBrush(Color.FromArgb(65, 235, 235, 245)), StrokeThickness = 3 });
        label = new Ellipse { Width = 57, Height = 57, Fill = new SolidColorBrush(Color.FromRgb(232, 224, 213)), Stroke = new SolidColorBrush(Color.FromRgb(11, 11, 12)), StrokeThickness = 1 };
        Canvas.SetLeft(label, 53.5); Canvas.SetTop(label, 53.5); record.Children.Add(label);
        var spindle = new Ellipse { Width = 7, Height = 7, Fill = Brushes.Black, Stroke = new SolidColorBrush(Color.FromRgb(193, 189, 183)), StrokeThickness = 1 };
        Canvas.SetLeft(spindle, 78.5); Canvas.SetTop(spindle, 78.5); record.Children.Add(spindle);
        canvas.Children.Add(record);
        var placeholder = new Grid();
        placeholder.Children.Add(new Border { Background = new LinearGradientBrush(Color.FromRgb(45, 42, 39), Color.FromRgb(19, 18, 17), 45) });
        placeholder.Children.Add(new TextBlock { Text = "CORION\nRECORDS", FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center, Opacity = .75 });
        sleeve = new Border { Width = 168, Height = 168, Child = placeholder, BorderBrush = new SolidColorBrush(Color.FromRgb(94, 88, 80)), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(2), Visibility = withSleeve ? Visibility.Visible : Visibility.Collapsed,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 14, ShadowDepth = 4, Opacity = .5 } };
        Canvas.SetTop(sleeve, 8); canvas.Children.Add(sleeve);
        Child = canvas;
        Unloaded += (_, _) => SetSpinning(false);
    }

    internal void SetArtwork(ImageSource? image)
    {
        sleeveCover.ImageSource = labelCover.ImageSource = image;
        sleeve.Background = image is null ? null : sleeveCover;
        if (sleeve.Child is UIElement placeholder) placeholder.Visibility = image is null ? Visibility.Visible : Visibility.Hidden;
        label.Fill = image is null ? new SolidColorBrush(Color.FromRgb(232, 224, 213)) : labelCover;
    }

    internal void SetSpinning(bool enabled)
    {
        enabled &= SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;
        if (spinning == enabled) return;
        spinning = enabled;
        var angle = rotation.Angle;
        rotation.BeginAnimation(RotateTransform.AngleProperty, null); rotation.Angle = angle % 360;
        if (enabled) rotation.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(rotation.Angle, rotation.Angle + 360, TimeSpan.FromSeconds(8)) { RepeatBehavior = RepeatBehavior.Forever });
    }

    public void Dispose() { SetSpinning(false); SetArtwork(null); }
}
