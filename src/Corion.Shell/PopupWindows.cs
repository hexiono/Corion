using System.Runtime.InteropServices;
using CefSharp;

namespace Corion.Shell;

/// <summary>
/// Corion-UI issue 115: a popup left to Chromium became a whole Chromium browser window (tab strip, menu, settings,
/// extension notices) and ignored the size the page asked for. Corion now makes a plain window of its own for each
/// popup and Chromium puts the page inside it, as it does for tabs: only the page, at the requested size, with
/// "page title — site" in the title bar. Everything here runs on the CEF UI thread, which has its own message loop.
/// </summary>
internal static class PopupWindows
{
    private const string ClassName = "CorionPopupWindow";
    private const uint WsOverlappedWindow = 0x00CF0000, WsClipChildren = 0x02000000;
    private const uint WmSize = 0x0005, WmSetFocus = 0x0007, WmClose = 0x0010, WmDestroy = 0x0002, WmEraseBkgnd = 0x0014;
    private const uint SwpNoZOrder = 0x0004, SwpNoActivate = 0x0010;

    private sealed class Host
    {
        public IBrowser? Browser;
        public bool Closing;
        public string Title = "", Site = "";
    }

    private static readonly Dictionary<nint, Host> hosts = [];
    private static readonly WindowProcedure procedure = WindowProc; // kept alive for the window class
    private static bool registered;

    /// <summary>Makes the popup's window and returns it, or 0. Sizes are the page size in CSS pixels.</summary>
    internal static nint Create(IBrowser opener, IPopupFeatures features, out int clientWidth, out int clientHeight)
    {
        clientWidth = clientHeight = 0;
        try
        {
            if (!Register()) return 0;
            var openerWindow = opener.GetHost().GetWindowHandle();
            var dpi = GetDpiForWindow(openerWindow);
            if (dpi is < 96 or > 960) dpi = 96;
            var scale = dpi / 96.0;
            var width = features.Width is int w and >= 100 ? Math.Min(w, 4000) : 800;
            var height = features.Height is int h and >= 100 ? Math.Min(h, 3000) : 600;
            clientWidth = (int)Math.Round(width * scale);
            clientHeight = (int)Math.Round(height * scale);
            var frame = new Rect { Right = clientWidth, Bottom = clientHeight };
            AdjustWindowRectExForDpi(ref frame, WsOverlappedWindow, false, 0, dpi);
            int outerWidth = frame.Right - frame.Left, outerHeight = frame.Bottom - frame.Top, x, y;
            if (features.X is int left && features.Y is int top)
            {
                // Screen position from the page; the frame sits around the page as in other browsers.
                x = (int)Math.Round(left * scale) + frame.Left;
                y = (int)Math.Round(top * scale);
            }
            else if (GetWindowRect(GetAncestor(openerWindow, 2), out var owner) && owner.Right > owner.Left)
            {
                x = owner.Left + Math.Max(0, (owner.Right - owner.Left - outerWidth) / 2);
                y = owner.Top + Math.Max(0, (owner.Bottom - owner.Top - outerHeight) / 2);
            }
            else x = y = unchecked((int)0x80000000); // CW_USEDEFAULT
            var window = CreateWindowExW(0, ClassName, "Corion", WsOverlappedWindow | WsClipChildren,
                x, y, outerWidth, outerHeight, 0, 0, GetModuleHandleW(null), 0);
            if (window == 0) return 0;
            var dark = 1;
            DwmSetWindowAttribute(window, 20, ref dark, sizeof(int)); // dark title bar, like Corion
            var icon = ExtractIconW(GetModuleHandleW(null), Environment.ProcessPath ?? "", 0);
            if (icon > 1) { SendMessageW(window, 0x0080, 0, icon); SendMessageW(window, 0x0080, 1, icon); }
            hosts[window] = new Host();
            ShowWindow(window, 5);
            return window;
        }
        catch (Exception error) when (error is ObjectDisposedException or InvalidOperationException or DllNotFoundException or EntryPointNotFoundException)
        {
            return 0;
        }
    }

    internal static void Created(IBrowser popup)
    {
        if (HostOf(popup, out _) is { } host) host.Browser = popup;
    }

    /// <summary>CEF is about to close the popup (page's window.close, the X button or the tab closing): its next WM_CLOSE may destroy the window.</summary>
    internal static void Closing(IBrowser popup)
    {
        if (HostOf(popup, out _) is { } host) host.Closing = true;
    }

    /// <summary>The browser is gone; the window goes later from its own message loop, never inside this CEF callback.</summary>
    internal static void Closed(IBrowser popup)
    {
        if (HostOf(popup, out var window) is { } host) { host.Closing = true; host.Browser = null; PostMessageW(window, WmClose, 0, 0); }
    }

    /// <summary>Title bar: "page title — site". The window has no address bar, so the site is shown here.</summary>
    internal static void Show(IBrowser popup, string? title, string? address = null)
    {
        if (HostOf(popup, out var window) is not { } host) return;
        if (title is not null) host.Title = title.Trim();
        if (address is not null) host.Site = SiteOf(address);
        var text = host.Title.Length > 120 ? host.Title[..120].TrimEnd() + "…" : host.Title;
        if (host.Site.Length > 0 && !text.Contains(host.Site, StringComparison.OrdinalIgnoreCase))
            text = text.Length == 0 ? host.Site : text + " — " + host.Site;
        SetWindowTextW(window, text.Length == 0 ? "Corion" : text);
    }

    private static Host? HostOf(IBrowser popup, out nint window)
    {
        window = 0;
        try
        {
            if (popup.IsDisposed) return null;
            var child = popup.GetHost().GetWindowHandle();
            if (child == 0) return null;
            window = GetAncestor(child, 2);
            return hosts.GetValueOrDefault(window);
        }
        catch (Exception error) when (error is ObjectDisposedException or InvalidOperationException) { return null; }
    }

    internal static string SiteOf(string address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri)) return "";
        return uri.Scheme switch
        {
            "http" => "Not secure · " + uri.Authority,
            "https" => uri.Authority,
            "blob" when Uri.TryCreate(uri.AbsolutePath, UriKind.Absolute, out var inner) && inner.Scheme is "http" or "https" => SiteOf(inner.AbsoluteUri),
            "about" or "blob" or "data" => "",
            _ => uri.Scheme,
        };
    }

    private static nint WindowProc(nint window, uint message, nint wParam, nint lParam)
    {
        hosts.TryGetValue(window, out var host);
        switch (message)
        {
            case WmEraseBkgnd:
                return 1; // the page paints the whole window
            case WmSize:
                var child = GetWindow(window, 5);
                if (child != 0) SetWindowPos(child, 0, 0, 0, (int)(lParam & 0xFFFF), (int)((lParam >> 16) & 0xFFFF), SwpNoZOrder | SwpNoActivate);
                return 0;
            case WmSetFocus:
                var page = GetWindow(window, 5);
                if (page != 0) SetFocus(page);
                return 0;
            case WmClose:
                // Let the page answer "leave site?" first; CEF sends WM_CLOSE again once the browser may go.
                if (host is { Closing: false, Browser: { IsDisposed: false } browser })
                {
                    host.Closing = true;
                    try { browser.GetHost().CloseBrowser(false); return 0; }
                    catch (ObjectDisposedException) { }
                }
                break;
            case WmDestroy:
                hosts.Remove(window);
                break;
        }
        return DefWindowProcW(window, message, wParam, lParam);
    }

    private static bool Register()
    {
        if (registered) return true;
        var info = new WindowClass
        {
            Size = (uint)Marshal.SizeOf<WindowClass>(),
            Procedure = Marshal.GetFunctionPointerForDelegate(procedure),
            Instance = GetModuleHandleW(null),
            Cursor = LoadCursorW(0, 32512),
            Background = CreateSolidBrush(0x00201C1C),
            Name = ClassName,
        };
        registered = RegisterClassExW(ref info) != 0 || Marshal.GetLastWin32Error() == 1410; // already registered
        return registered;
    }

    private delegate nint WindowProcedure(nint window, uint message, nint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WindowClass
    {
        public uint Size, Style;
        public nint Procedure;
        public int ClassExtra, WindowExtra;
        public nint Instance, Icon, Cursor, Background;
        public string? Menu;
        public string Name;
        public nint SmallIcon;
    }

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern ushort RegisterClassExW(ref WindowClass info);
    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern nint CreateWindowExW(uint exStyle, string className, string title, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32.dll")] private static extern nint DefWindowProcW(nint window, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint window);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint window, int command);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint window, uint command);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint window, uint flags);
    [DllImport("user32.dll")] private static extern nint SetFocus(nint window);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out Rect rect);
    [DllImport("user32.dll")] private static extern bool AdjustWindowRectExForDpi(ref Rect rect, uint style, bool menu, uint exStyle, uint dpi);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool SetWindowTextW(nint window, string text);
    [DllImport("user32.dll")] private static extern bool PostMessageW(nint window, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern nint SendMessageW(nint window, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern nint LoadCursorW(nint instance, nint name);
    [DllImport("gdi32.dll")] private static extern nint CreateSolidBrush(uint color);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern nint ExtractIconW(nint instance, string file, uint index);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandleW(string? name);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(nint window, uint attribute, ref int value, int size);
}
