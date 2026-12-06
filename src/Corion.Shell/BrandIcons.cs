using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace Corion.Shell;

/// <summary>
/// Real icons for browsers and search engines in setup:
///   1. a browser installed on this PC: its own app icon, read from its exe;
///   2. otherwise the official icon bundled in assets/site-icons (setup-*.png, sources in its README);
///   3. otherwise a drawn mark.
/// </summary>
internal static class BrandIcons
{
    private static readonly Dictionary<string, (string Asset, string Exe, string[] Paths)> Known = new(StringComparer.Ordinal)
    {
        ["chrome"] = ("setup-chrome.png", "chrome.exe", [@"%ProgramFiles%\Google\Chrome\Application\chrome.exe", @"%ProgramFiles(x86)%\Google\Chrome\Application\chrome.exe", @"%LocalAppData%\Google\Chrome\Application\chrome.exe"]),
        ["edge"] = ("setup-edge.png", "msedge.exe", [@"%ProgramFiles(x86)%\Microsoft\Edge\Application\msedge.exe", @"%ProgramFiles%\Microsoft\Edge\Application\msedge.exe"]),
        ["firefox"] = ("setup-firefox.png", "firefox.exe", [@"%ProgramFiles%\Mozilla Firefox\firefox.exe", @"%ProgramFiles(x86)%\Mozilla Firefox\firefox.exe"]),
        ["brave"] = ("setup-brave.png", "brave.exe", [@"%ProgramFiles%\BraveSoftware\Brave-Browser\Application\brave.exe", @"%LocalAppData%\BraveSoftware\Brave-Browser\Application\brave.exe"]),
        ["opera"] = ("setup-opera.png", "", [@"%LocalAppData%\Programs\Opera\opera.exe", @"%LocalAppData%\Programs\Opera\launcher.exe"]),
        ["operagx"] = ("setup-operagx.png", "", [@"%LocalAppData%\Programs\Opera GX\opera.exe", @"%LocalAppData%\Programs\Opera GX\launcher.exe"]),
        ["vivaldi"] = ("", "vivaldi.exe", [@"%LocalAppData%\Vivaldi\Application\vivaldi.exe", @"%ProgramFiles%\Vivaldi\Application\vivaldi.exe"]),
        ["zen"] = ("", "zen.exe", [@"%ProgramFiles%\Zen Browser\zen.exe", @"%LocalAppData%\Zen Browser\zen.exe"]),
        ["brave-search"] = ("setup-brave-search.png", "", []),
        ["duck"] = ("setup-duckduckgo.png", "", []),
        ["google"] = ("setup-google.png", "", []),
        ["bing"] = ("setup-bing.png", "", []),
    };

    /// <summary>The icon as an element of the given size, or null when there is none (caller draws its own).</summary>
    internal static FrameworkElement? For(string id, double size)
    {
        if (!Known.TryGetValue(id, out var entry)) return null;
        var source = Installed(entry.Exe, entry.Paths) ?? (entry.Asset.Length > 0 ? Bundled(entry.Asset) : null);
        if (source is null) return null;
        // Opera and Opera GX ship their logos on a white tile, which showed as a
        // white square on the dark cards. Make that tile transparent.
        if (id is "opera" or "operagx") source = WithoutWhiteTile(source);
        var image = new Image { Source = source, Width = size, Height = size, Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        return image;
    }

    /// <summary>
    /// Turns near-white, colourless pixels transparent (softly, so edges stay smooth).
    /// Coloured pixels such as Opera's red "O" are left as they are.
    /// </summary>
    internal static BitmapSource WithoutWhiteTile(BitmapSource source)
    {
        var bitmap = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        int width = bitmap.PixelWidth, height = bitmap.PixelHeight, stride = width * 4;
        var pixels = new byte[stride * height];
        bitmap.CopyPixels(pixels, stride, 0);
        for (var i = 0; i < pixels.Length; i += 4)
        {
            int b = pixels[i], g = pixels[i + 1], r = pixels[i + 2];
            int low = Math.Min(r, Math.Min(g, b)), high = Math.Max(r, Math.Max(g, b));
            if (low < 190 || high - low > 40) continue;
            // 190 → keep, 245+ → fully transparent.
            var keep = Math.Clamp((245 - low) / 55.0, 0, 1);
            pixels[i + 3] = (byte)(pixels[i + 3] * keep);
            // Premultiplied-looking edges: darken what remains so no white halo shows.
            pixels[i] = (byte)(b * keep); pixels[i + 1] = (byte)(g * keep); pixels[i + 2] = (byte)(r * keep);
        }
        var result = BitmapSource.Create(width, height, source.DpiX, source.DpiY, PixelFormats.Bgra32, null, pixels, stride);
        result.Freeze();
        return result;
    }

    private static BitmapSource? Bundled(string asset)
    {
        try
        {
            // Icons that are also copied to Pages/engine-icons (Settings uses them) drop out of the built-in
            // resources, so the drawn stand-ins showed in setup (found 2 Dec 2026). Read the copied file then.
            Stream? stream = null;
            try { stream = Application.GetResourceStream(new Uri("pack://application:,,,/assets/site-icons/" + asset))?.Stream; }
            catch (IOException) { }
            var copied = Path.Combine(AppContext.BaseDirectory, "Pages", "engine-icons", asset);
            if (stream is null && File.Exists(copied)) stream = File.OpenRead(copied);
            if (stream is null) return null;
            using (stream)
            {
                var image = new BitmapImage();
                image.BeginInit(); image.StreamSource = stream; image.CacheOption = BitmapCacheOption.OnLoad; image.EndInit(); image.Freeze();
                return image;
            }
        }
        catch (Exception error) when (error is IOException or NotSupportedException or ArgumentException) { return null; }
    }

    private static BitmapSource? Installed(string exeName, string[] paths)
    {
        var candidates = paths.Select(Environment.ExpandEnvironmentVariables).ToList();
        if (exeName.Length > 0)
        {
            // App Paths is where browsers register their exe.
            foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
            {
                try
                {
                    using var key = hive.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\App Paths\" + exeName);
                    if (key?.GetValue(null) is string registered) candidates.Insert(0, registered.Trim('"'));
                }
                catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
            }
        }
        foreach (var path in candidates.Where(File.Exists))
        {
            var icon = IntPtr.Zero;
            try
            {
                if (PrivateExtractIcons(path, 0, 64, 64, out icon, out _, 1, 0) != 1 || icon == IntPtr.Zero) continue;
                var source = Imaging.CreateBitmapSourceFromHIcon(icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                source.Freeze();
                return source;
            }
            catch (Exception error) when (error is COMException or ArgumentException or IOException) { }
            finally { if (icon != IntPtr.Zero) DestroyIcon(icon); }
        }
        return null;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint PrivateExtractIcons(string file, int index, int cx, int cy, out IntPtr icon, out uint id, uint count, uint flags);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);
}
