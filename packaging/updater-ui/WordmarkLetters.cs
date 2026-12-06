#nullable disable
// Same file in Corion-Setup-5 (src/Ui/WordmarkLetters.cs). Keep both in step.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace CorionWordmark
{
    /// <summary>
    /// CORION as on the start page: heavy letters filled with the horse painting, cream outline.
    /// One shape per letter (so the intro can bring them in one by one); the painting runs on across all six.
    /// </summary>
    internal static class WordmarkLetters
    {
        internal static void Build(Panel into, double size)
        {
            into.Children.Clear();
            AutomationProperties.SetName(into, "Corion");
            var face = new Typeface(new FontFamily("Segoe UI Variable Display, Segoe UI"), FontStyles.Normal, FontWeights.Black, FontStretches.Normal);
            var letters = new List<FormattedText>();
            var gap = size * 0.1; // the start page's letter spacing
            var total = -gap;
            foreach (var letter in "CORION")
            {
                var text = new FormattedText(letter.ToString(), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, size, Brushes.White, 1.0);
                letters.Add(text);
                total += text.WidthIncludingTrailingWhitespace + gap;
            }
            var picture = SystemParameters.HighContrast ? null : Picture();
            var x = 0.0;
            foreach (var text in letters)
            {
                var width = text.WidthIncludingTrailingWhitespace;
                var geometry = text.BuildGeometry(new Point(0, 0));
                geometry.Freeze();
                Brush fill;
                if (SystemParameters.HighContrast) fill = SystemColors.WindowTextBrush;
                else if (picture == null) fill = new SolidColorBrush(Color.FromRgb(0xC9, 0xA0, 0x74));
                else fill = new ImageBrush(picture)
                {
                    Stretch = Stretch.UniformToFill, ViewportUnits = BrushMappingMode.Absolute,
                    Viewport = new Rect(-x, 0, total, text.Height),
                };
                fill.Freeze();
                var path = new Path { Data = geometry, Fill = fill, Width = width, Height = text.Height, Stretch = Stretch.None };
                if (!SystemParameters.HighContrast)
                {
                    path.Stroke = new SolidColorBrush(Color.FromArgb(0xE6, 0xF3, 0xEE, 0xE4));
                    path.StrokeThickness = Math.Max(1, size / 48);
                    path.StrokeLineJoin = PenLineJoin.Round;
                }
                path.Margin = new Thickness(0, 0, into.Children.Count == letters.Count - 1 ? 0 : gap, 0);
                path.Opacity = 0;
                path.RenderTransform = new TranslateTransform(0, 12);
                into.Children.Add(path);
                x += width + gap;
            }
        }

        private static BitmapSource Picture()
        {
            try
            {
                var image = new BitmapImage();
                image.BeginInit();
                image.UriSource = new Uri("pack://application:,,,/cave-horse.jpg");
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.DecodePixelWidth = 640;
                image.EndInit();
                image.Freeze();
                return image;
            }
            catch (System.IO.IOException) { return null; }
        }
    }
}
