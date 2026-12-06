using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Corion.Shell;

/// <summary>
/// Smooth look changes (1 Dec 2026). A picture of the window as it was is held over it while the new theme or shape is
/// applied underneath, then it is wiped away from the click with a thin torch edge, or faded. Chromium's page and the
/// WPF frame change together this way. The picture is drawn by Windows' compositor on its own thread, so it keeps the
/// monitor's frame rate while the window underneath is busy; it lets clicks through and is gone after the change.
/// </summary>
internal sealed unsafe class ChromeSweep
{
    private const int SweepMs = 620, FadeMs = 200, Feather = 110, Rough = 9;
    private readonly int left, top, width, height;
    private readonly ManualResetEventSlim shown = new(), go = new();
    private readonly nint screenDc, memoryDc, bitmap;
    private readonly uint* pixels;
    private uint[]? original;
    private bool sweep;
    private int centerX, centerY, settle;
    private static int active;

    /// <summary>Holds the window's current picture over it, or returns null when motion is off or the window is not in front.</summary>
    internal static ChromeSweep? Cover(Window window, bool allowed)
    {
        if (!allowed || !window.IsVisible || window.WindowState == WindowState.Minimized) return null;
        var handle = new WindowInteropHelper(window).Handle;
        // The picture is taken from the screen, so the window has to be the one in front.
        if (handle == 0 || GetForegroundWindow() != handle || DwmGetWindowAttribute(handle, 9 /* extended frame bounds */, out var bounds, sizeof(Rect4)) != 0) return null;
        if (bounds.Right - bounds.Left is < 100 or > 8000 || bounds.Bottom - bounds.Top is < 100 or > 8000) return null;
        if (Interlocked.CompareExchange(ref active, 1, 0) != 0) return null;
        try { return new ChromeSweep(bounds); }
        catch (Exception error) { Volatile.Write(ref active, 0); CrashLog.Write("Look change picture unavailable", error); return null; }
    }

    private ChromeSweep(Rect4 bounds)
    {
        (left, top, width, height) = (bounds.Left, bounds.Top, bounds.Right - bounds.Left, bounds.Bottom - bounds.Top);
        screenDc = GetDC(0);
        memoryDc = CreateCompatibleDC(screenDc);
        var info = new BitmapInfo { Size = 40, Width = width, Height = -height, Planes = 1, Bits = 32 };
        bitmap = CreateDIBSection(screenDc, ref info, 0, out var bits, 0, 0);
        if (bitmap == 0) { DeleteDC(memoryDc); _ = ReleaseDC(0, screenDc); throw new InvalidOperationException("The picture could not be made."); }
        pixels = (uint*)bits;
        SelectObject(memoryDc, bitmap);
        BitBlt(memoryDc, 0, 0, width, height, screenDc, left, top, 0x00CC0020 | 0x40000000);
        GdiFlush();
        for (var index = 0; index < width * height; index++) pixels[index] |= 0xFF000000;
        new Thread(Run) { IsBackground = true, Name = "Corion look change" }.Start();
        shown.Wait(150);
    }

    /// <summary>Wipes the old look away from the pointer.</summary>
    internal void Sweep()
    {
        GetCursorPos(out var cursor);
        centerX = Math.Clamp(cursor.X - left, 0, width); centerY = Math.Clamp(cursor.Y - top, 0, height);
        sweep = true; settle = 150; go.Set();
    }

    internal void Fade() { settle = 110; go.Set(); }

    private void Run()
    {
        nint window = 0;
        try
        {
            window = CreateWindowEx(0x08000000 | 0x80000 | 0x80 | 0x20 | 0x8 /* no activate, layered, tool, click-through, topmost */,
                "Static", "Corion look change", 0x80000000, left, top, width, height, 0, 0, 0, 0);
            if (window == 0) return;
            Show(window, 255);
            ShowWindow(window, 8 /* SW_SHOWNA */);
            _ = DwmFlush();
            shown.Set();
            // Whatever happens on the UI thread, the picture never stays longer than this.
            if (!go.Wait(1500)) return;
            Thread.Sleep(settle);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            if (!sweep)
                while (clock.ElapsedMilliseconds < FadeMs)
                {
                    var t = clock.Elapsed.TotalMilliseconds / FadeMs;
                    Show(window, (byte)(255 * (1 - t * t * (3 - 2 * t))));
                    if (DwmFlush() != 0) Thread.Sleep(8);
                }
            else
            {
                original = new uint[width * height];
                for (var index = 0; index < original.Length; index++) original[index] = pixels[index];
                clock.Restart();
                var reach = Math.Sqrt(Math.Pow(Math.Max(centerX, width - centerX), 2) + Math.Pow(Math.Max(centerY, height - centerY), 2)) + Feather + Rough;
                var cleared = 0d;
                while (clock.ElapsedMilliseconds < SweepMs)
                {
                    var t = clock.Elapsed.TotalMilliseconds / SweepMs;
                    var radius = reach * (t < .5 ? 2 * t * t : 1 - Math.Pow(-2 * t + 2, 2) / 2);
                    Wipe(radius, cleared);
                    cleared = Math.Max(0, radius - Feather - Rough);
                    Show(window, 255);
                    if (DwmFlush() != 0) Thread.Sleep(8);
                }
            }
        }
        catch (Exception error) { CrashLog.Write("Look change", error); }
        finally
        {
            shown.Set();
            if (window != 0) DestroyWindow(window);
            DeleteDC(memoryDc); DeleteObject(bitmap); _ = ReleaseDC(0, screenDc);
            original = null;
            Volatile.Write(ref active, 0);
        }
    }

    // Only the ring between the last cleared circle and the new edge is written.
    private void Wipe(double radius, double cleared)
    {
        var outer = radius + Rough;
        var firstRow = Math.Max(0, (int)(centerY - outer)); var lastRow = Math.Min(height - 1, (int)(centerY + outer));
        for (var y = firstRow; y <= lastRow; y++)
        {
            double dy = y - centerY;
            var reach = outer * outer - dy * dy;
            if (reach <= 0) continue;
            var far = (int)Math.Sqrt(reach);
            var inside = cleared * cleared - dy * dy;
            var near = inside > 0 ? (int)Math.Sqrt(inside) : 0;
            Span(y, dy, Math.Max(0, centerX - far), Math.Min(width - 1, centerX - near), radius);
            Span(y, dy, Math.Max(0, centerX + near), Math.Min(width - 1, centerX + far), radius);
        }
    }

    private void Span(int y, double dy, int from, int to, double radius)
    {
        for (var x = from; x <= to; x++)
        {
            double dx = x - centerX;
            // A slightly uneven edge, like torchlight on rock.
            var distance = Math.Sqrt(dx * dx + dy * dy) + Rough * Math.Sin(x * .031 + y * .013) * Math.Cos(y * .027 - x * .009);
            var t = Math.Clamp((distance - (radius - Feather)) / Feather, 0, 1);
            var alpha = t * t * (3 - 2 * t);
            if (alpha <= 0) { pixels[y * width + x] = 0; continue; }
            var ember = Math.Max(0, 1 - Math.Abs(t - .55) * 3.2) * .5;
            var keep = alpha * (1 - ember);
            var source = original![y * width + x];
            var red = ((source >> 16) & 255) * keep + 0xC2 * ember;
            var green = ((source >> 8) & 255) * keep + 0x74 * ember;
            var blue = (source & 255) * keep + 0x43 * ember;
            pixels[y * width + x] = (uint)((keep + ember) * 255) << 24 | (uint)red << 16 | (uint)green << 8 | (uint)blue;
        }
    }

    private void Show(nint window, byte opacity)
    {
        var size = new Pair { X = width, Y = height }; var source = new Pair(); var place = new Pair { X = left, Y = top };
        var blend = new Blend { Opacity = opacity, Format = 1 };
        UpdateLayeredWindow(window, screenDc, ref place, ref size, memoryDc, ref source, 0, ref blend, 2);
    }

    [StructLayout(LayoutKind.Sequential)] private struct Rect4 { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct Pair { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct Blend { public byte Operation, Flags, Opacity, Format; }
    [StructLayout(LayoutKind.Sequential)] private struct BitmapInfo { public int Size, Width, Height; public short Planes, Bits; public int Compression, ImageSize, XPels, YPels, Used, Important, Colors; }
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint window, int attribute, out Rect4 value, int size);
    [DllImport("dwmapi.dll")] private static extern int DwmFlush();
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern nint GetDC(nint window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint window, nint dc);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Pair point);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint CreateWindowEx(uint ex, string type, string name, uint style, int x, int y, int w, int h, nint parent, nint menu, nint instance, nint data);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint window);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint window, int command);
    [DllImport("user32.dll")] private static extern bool UpdateLayeredWindow(nint window, nint target, ref Pair place, ref Pair size, nint source, ref Pair from, uint key, ref Blend blend, uint flags);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint item);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc, nint item);
    [DllImport("gdi32.dll")] private static extern bool GdiFlush();
    [DllImport("gdi32.dll")] private static extern bool BitBlt(nint target, int x, int y, int w, int h, nint source, int sx, int sy, uint operation);
    [DllImport("gdi32.dll")] private static extern nint CreateDIBSection(nint dc, ref BitmapInfo info, uint usage, out nint bits, nint section, uint offset);
}
