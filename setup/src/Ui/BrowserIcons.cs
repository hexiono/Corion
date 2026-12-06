using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CorionSetup.Ui
{
    /// <summary>
    /// Icons beside the import choices (2 Dec 2026): an installed browser shows its own app icon read from its exe;
    /// otherwise the official icon bundled in assets/browsers; Corion 4 uses Corion's mark. Same order as BrandIcons in Corion.
    /// </summary>
    internal static class BrowserIcons
    {
        private static readonly Dictionary<string, string[]> Exes = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["chrome"] = new[] { @"%ProgramFiles%\Google\Chrome\Application\chrome.exe", @"%ProgramFiles(x86)%\Google\Chrome\Application\chrome.exe", @"%LocalAppData%\Google\Chrome\Application\chrome.exe" },
            ["edge"] = new[] { @"%ProgramFiles(x86)%\Microsoft\Edge\Application\msedge.exe", @"%ProgramFiles%\Microsoft\Edge\Application\msedge.exe" },
            ["firefox"] = new[] { @"%ProgramFiles%\Mozilla Firefox\firefox.exe", @"%ProgramFiles(x86)%\Mozilla Firefox\firefox.exe" },
            ["brave"] = new[] { @"%ProgramFiles%\BraveSoftware\Brave-Browser\Application\brave.exe", @"%LocalAppData%\BraveSoftware\Brave-Browser\Application\brave.exe" },
            ["vivaldi"] = new[] { @"%LocalAppData%\Vivaldi\Application\vivaldi.exe", @"%ProgramFiles%\Vivaldi\Application\vivaldi.exe" },
            ["opera"] = new[] { @"%LocalAppData%\Programs\Opera\opera.exe", @"%LocalAppData%\Programs\Opera\launcher.exe" },
            ["operagx"] = new[] { @"%LocalAppData%\Programs\Opera GX\opera.exe", @"%LocalAppData%\Programs\Opera GX\launcher.exe" },
        };

        internal static ImageSource For(string id)
        {
            try
            {
                if (id == "corion4") return Bundled("corion-mark.png");
                ImageSource source = null;
                if (Exes.TryGetValue(id, out var paths))
                    foreach (var path in paths)
                    {
                        var full = Environment.ExpandEnvironmentVariables(path);
                        if (!File.Exists(full)) continue;
                        using (var icon = System.Drawing.Icon.ExtractAssociatedIcon(full))
                        {
                            if (icon == null) continue;
                            var bitmap = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                            bitmap.Freeze();
                            source = bitmap;
                            break;
                        }
                    }
                if (source == null && id != "vivaldi") source = Bundled("browsers/" + id + ".png");
                if (source is BitmapSource picture && (id == "opera" || id == "operagx")) source = WithoutWhiteTile(picture);
                return source;
            }
            catch (Exception) { return null; }
        }

        private static ImageSource Bundled(string name)
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.UriSource = new Uri("pack://application:,,,/" + name, UriKind.Absolute);
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 48;
            image.EndInit();
            image.Freeze();
            return image;
        }

        /// <summary>Near-white, colourless pixels become transparent (Opera ships its logo on a white tile).</summary>
        private static BitmapSource WithoutWhiteTile(BitmapSource source)
        {
            var bitmap = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
            int width = bitmap.PixelWidth, height = bitmap.PixelHeight, stride = width * 4;
            var pixels = new byte[stride * height];
            bitmap.CopyPixels(pixels, stride, 0);
            for (var i = 0; i < pixels.Length; i += 4)
            {
                int b = pixels[i], g = pixels[i + 1], r = pixels[i + 2];
                var low = Math.Min(r, Math.Min(g, b)); var spread = Math.Max(r, Math.Max(g, b)) - low;
                if (spread > 28 || low < 215) continue;
                var keep = Math.Max(0, Math.Min(1, (255 - low) / 40.0));
                pixels[i + 3] = (byte)(pixels[i + 3] * keep);
            }
            var result = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
            result.Freeze();
            return result;
        }
    }
}
