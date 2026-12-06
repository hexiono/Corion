using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace Corion.Shell;

// UiOptions.CorionLetterHeaders: the start page's CORION (Segoe 900, picture inside the letters, cream outline)
// for native windows such as the Library and Downloads. High contrast gets plain letters in the system text colour.
internal static class CorionLetters
{
    private static readonly Typeface Face = new(new FontFamily("Segoe UI Variable Display, Segoe UI"), FontStyles.Normal, FontWeights.Black, FontStretches.Normal);
    private static readonly Dictionary<string, ImageBrush> Pictures = new(StringComparer.OrdinalIgnoreCase);

    internal static FrameworkElement Create(double size, Uri? picture)
    {
        var text = new FormattedText("CORION", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Face, size, Brushes.White, 1.0);
        var geometry = text.BuildGeometry(new Point(0, 0));
        geometry.Freeze();
        var path = new System.Windows.Shapes.Path { Data = geometry, SnapsToDevicePixels = true, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
        if (SystemParameters.HighContrast)
        {
            path.SetResourceReference(Shape.FillProperty, SystemColors.WindowTextBrushKey);
        }
        else
        {
            path.Fill = (Brush?)Picture(picture) ?? new SolidColorBrush(Color.FromRgb(0xC9, 0xA0, 0x74));
            path.Stroke = new SolidColorBrush(Color.FromArgb(0xD9, 0xF3, 0xEB, 0xDD));
            path.StrokeThickness = Math.Max(.6, size / 40);
        }
        System.Windows.Automation.AutomationProperties.SetName(path, "Corion");
        return path;
    }

    private static ImageBrush? Picture(Uri? custom)
    {
        var file = custom is { IsFile: true } && File.Exists(custom.LocalPath) && !custom.LocalPath.EndsWith(".gif", StringComparison.OrdinalIgnoreCase)
            ? custom.LocalPath
            : System.IO.Path.Combine(AppContext.BaseDirectory, "assets", "backgrounds", "bhimbetka-horse-1920.jpg");
        if (Pictures.TryGetValue(file, out var cached)) return cached;
        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.UriSource = new Uri(file, UriKind.Absolute);
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.DecodePixelWidth = 480; // the letters are small; no need for the full picture in memory
            bitmap.EndInit();
            bitmap.Freeze();
            var brush = new ImageBrush(bitmap) { Stretch = Stretch.UniformToFill, AlignmentY = AlignmentY.Center };
            brush.Freeze();
            Pictures[file] = brush;
            return brush;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException)
        {
            return null;
        }
    }
}
