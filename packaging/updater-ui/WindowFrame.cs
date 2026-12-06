using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace CorionUpdater;

/// <summary>
/// Rounded corners, a dark border and the system shadow from Windows 11 (DWM), so the window
/// doesn't need AllowsTransparency, which forces WPF into slow software drawing.
/// On Windows 10 the window is square, which is how Windows 10 apps look anyway.
/// </summary>
internal static class WindowFrame
{
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWA_BORDER_COLOR = 34;
    private const int DWMWCP_ROUND = 2;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    public static void Apply(Window window)
    {
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            int on = 1, round = DWMWCP_ROUND, border = 0x00262626; // COLORREF 0x00BBGGRR
            DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref on, sizeof(int));
            DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));
            DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref border, sizeof(int));
        }
        catch { }
    }
}
