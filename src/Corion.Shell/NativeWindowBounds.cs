using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;

namespace Corion.Shell;

// Physical monitor bounds and native placement avoid mixing screen pixels with WPF DIPs.
internal static class NativeWindowBounds
{
    public static WindowPlacement CapturePlacement(nint window)
    {
        var placement = new WindowPlacement { Length = Marshal.SizeOf<WindowPlacement>() };
        if (!GetWindowPlacement(window, ref placement)) throw new Win32Exception(Marshal.GetLastWin32Error());
        return placement;
    }

    public static NativeRect GetMonitorBounds(nint window)
    {
        var monitor = MonitorFromWindow(window, 2); // MONITOR_DEFAULTTONEAREST
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref info)) throw new Win32Exception(Marshal.GetLastWin32Error());
        return info.Monitor;
    }

    /// <summary>
    /// A maximized window goes straight to the whole monitor: its restore position becomes the monitor and it is
    /// shown normal in one step, so Windows never draws the small restored window in between (F11 from maximized).
    /// </summary>
    public static void UnmaximizeOnto(nint window, NativeRect monitor)
    {
        var placement = CapturePlacement(window);
        var nearest = MonitorFromWindow(window, 2);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        // rcNormalPosition is in workspace coordinates (relative to the work area, i.e. without the taskbar).
        var (dx, dy) = GetMonitorInfo(nearest, ref info) ? (info.Work.Left - info.Monitor.Left, info.Work.Top - info.Monitor.Top) : (0, 0);
        placement.NormalPosition = new NativeRect { Left = monitor.Left - dx, Top = monitor.Top - dy, Right = monitor.Right - dx, Bottom = monitor.Bottom - dy };
        placement.ShowCommand = 1; // SW_SHOWNORMAL
        placement.Flags = 0;
        if (!SetWindowPlacement(window, ref placement)) throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    public static void FillMonitor(nint window, NativeRect bounds)
    {
        const uint flags = 0x0004 | 0x0010 | 0x0020; // NOZORDER | NOACTIVATE | FRAMECHANGED
        if (!SetWindowPos(window, 0, bounds.Left, bounds.Top,
                bounds.Right - bounds.Left, bounds.Bottom - bounds.Top, flags))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    public static void RestorePlacement(nint window, WindowPlacement placement)
    {
        // Back to maximized: maximize first, then hand over the restore rectangle while already maximized.
        // SetWindowPlacement alone moved the window to its small restore rectangle for a frame first.
        if (placement.ShowCommand == 3 /* SW_SHOWMAXIMIZED */ && !IsZoomed(window)) ShowWindow(window, 3);
        if (!SetWindowPlacement(window, ref placement)) throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsZoomed(nint window);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool ShowWindow(nint window, int command);

    public static void PositionUnderPointer(nint window, Point screenPoint, double gripX, double gripY)
    {
        if (!GetWindowRect(window, out var bounds)) throw new Win32Exception(Marshal.GetLastWin32Error());
        var width = bounds.Right - bounds.Left;
        var height = bounds.Bottom - bounds.Top;
        var x = (int)Math.Round(screenPoint.X - Math.Clamp(gripX, 12, Math.Max(12, width - 160)));
        var y = (int)Math.Round(screenPoint.Y - gripY);
        const uint flags = 0x0004 | 0x0010; // NOZORDER | NOACTIVATE
        if (!SetWindowPos(window, 0, x, y, width, height, flags))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    public static void BeginCaptionDrag(nint window, Point screenPoint)
    {
        ReleaseCapture();
        var coordinates = unchecked(((int)screenPoint.Y & 0xffff) << 16 | ((int)screenPoint.X & 0xffff));
        SendMessage(window, 0x00A1, 2, coordinates); // WM_NCLBUTTONDOWN, HTCAPTION
    }

    public static bool IsLeftButtonDown => (GetAsyncKeyState(1) & 0x8000) != 0;

    public static nint WindowUnderPointer(Point point, nint movingWindow)
    {
        var hit = GetAncestor(WindowFromPoint(new NativePoint { X = (int)point.X, Y = (int)point.Y }), 2); // GA_ROOT
        if (hit != movingWindow) return hit;
        // Look through the moving window, respecting the actual native Z order.
        // A non-Corion window between it and a target must block that target.
        var visited = new HashSet<nint>();
        for (var next = GetWindow(movingWindow, 2); next != 0 && visited.Add(next) && visited.Count <= 4096;
             next = GetWindow(next, 2)) // GW_HWNDNEXT
            if (IsWindowVisible(next) && !IsIconic(next) && GetWindowRect(next, out var bounds) &&
                point.X >= bounds.Left && point.X < bounds.Right && point.Y >= bounds.Top && point.Y < bounds.Bottom)
                return next;
        return 0;
    }

    public static Point CurrentPointer(Point fallback) =>
        GetCursorPos(out var point) ? new Point(point.X, point.Y) : fallback;

    [StructLayout(LayoutKind.Sequential)]
    public struct NativePoint { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    public struct NativeRect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    public struct WindowPlacement
    {
        public int Length, Flags, ShowCommand;
        public NativePoint MinPosition, MaxPosition;
        public NativeRect NormalPosition;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor, Work;
        public uint Flags;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowPlacement(nint window, ref WindowPlacement placement);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPlacement(nint window, ref WindowPlacement placement);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromWindow(nint window, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint window, nint insertAfter,
        int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint window, out NativeRect bounds);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out NativePoint point);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);

    [DllImport("user32.dll")]
    private static extern nint WindowFromPoint(NativePoint point);

    [DllImport("user32.dll")]
    private static extern nint GetAncestor(nint window, uint flags);

    [DllImport("user32.dll")]
    private static extern nint GetWindow(nint window, uint command);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(nint window);

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessage(nint window, uint message, nint wParam, nint lParam);
}
