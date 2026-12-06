using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using WpfPath = System.Windows.Shapes.Path;

namespace Corion.Shell;

/// <summary>A complete person glyph; a profile photo replaces only its circular head.</summary>
public sealed class ProfileAvatar : Viewbox
{
    private readonly Ellipse head;
    public static readonly DependencyProperty PictureProperty = DependencyProperty.Register(nameof(Picture), typeof(ImageSource),
        typeof(ProfileAvatar), new PropertyMetadata(null, (owner, _) => ((ProfileAvatar)owner).UpdatePicture()));
    public ImageSource? Picture { get => (ImageSource?)GetValue(PictureProperty); set => SetValue(PictureProperty, value); }

    public ProfileAvatar()
    {
        Width = Height = 20; Stretch = Stretch.Uniform; IsHitTestVisible = false; Focusable = false;
        var canvas = new Canvas { Width = 24, Height = 24 };
        var body = new WpfPath { Data = Geometry.Parse("M3,23 L3,19 C3,12 21,12 21,19 L21,23"),
            Stroke = Brushes.WhiteSmoke, StrokeThickness = 1.7, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
        body.SetResourceReference(Shape.StrokeProperty, "ChromeText"); canvas.Children.Add(body);
        head = new Ellipse { Width = 12, Height = 12, Stroke = Brushes.WhiteSmoke, StrokeThickness = 1.5 };
        head.SetResourceReference(Shape.StrokeProperty, "ChromeText"); Canvas.SetLeft(head, 6); Canvas.SetTop(head, 0);
        canvas.Children.Add(head); Child = canvas; UpdatePicture();
    }
    private void UpdatePicture() => head.Fill = Picture is { } image
        ? new ImageBrush(image) { Stretch = Stretch.UniformToFill, AlignmentX = AlignmentX.Center, AlignmentY = AlignmentY.Center }
        : Brushes.Transparent;
}
