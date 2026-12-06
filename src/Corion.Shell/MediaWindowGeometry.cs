using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace Corion.Shell;

/// <summary>Normal native window placement in physical pixels; never reparents a browser.</summary>
internal static class MediaWindowGeometry
{
    internal static Rect ClientBounds(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        var origin = new NativePoint();
        if (handle != 0 && GetClientRect(handle, out var rect) && ClientToScreen(handle, ref origin))
            return new(origin.X, origin.Y, rect.Right - rect.Left, rect.Bottom - rect.Top);
        return new(window.Left, window.Top, Math.Max(1, window.ActualWidth), Math.Max(1, window.ActualHeight));
    }

    internal static Rect WindowBounds(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        return handle != 0 && GetWindowRect(handle, out var rect) ?
            new(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top) : Rect.Empty;
    }

    internal static void Apply(Window window, Rect requested)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == 0 || requested.IsEmpty) return;
        var dpi = VisualTreeHelper.GetDpi(window);
        var bounds = new NativeRect { Left = (int)Math.Round(requested.Left), Top = (int)Math.Round(requested.Top),
            Right = (int)Math.Round(requested.Right), Bottom = (int)Math.Round(requested.Bottom) };
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(MonitorFromRect(ref bounds, 2), ref info)) return;
        var area = info.Work;
        var width = Math.Min(area.Right - area.Left, Math.Max(window.MinWidth * dpi.DpiScaleX, requested.Width));
        var height = Math.Min(area.Bottom - area.Top, Math.Max(window.MinHeight * dpi.DpiScaleY, requested.Height));
        var x = Math.Clamp(requested.X, area.Left, Math.Max(area.Left, area.Right - width));
        var y = Math.Clamp(requested.Y, area.Top, Math.Max(area.Top, area.Bottom - height));
        SetWindowPos(handle, 0, (int)Math.Round(x), (int)Math.Round(y), (int)Math.Round(width), (int)Math.Round(height), 0x0014);
    }

    [StructLayout(LayoutKind.Sequential)] private struct NativePoint { internal int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { internal int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { internal int Size; internal NativeRect Monitor, Work; internal uint Flags; }
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetClientRect(nint hwnd, out NativeRect rect);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetWindowRect(nint hwnd, out NativeRect rect);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool ClientToScreen(nint hwnd, ref NativePoint point);
    [DllImport("user32.dll")] private static extern nint MonitorFromRect(ref NativeRect rect, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetWindowPos(nint hwnd, nint insertAfter, int x, int y, int width, int height, uint flags);
}
