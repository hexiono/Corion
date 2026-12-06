using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Corion.Shell;

/// <summary>
/// Snapshot launch (26 Nov 2026): when the last normal window closes, its exact pixels and
/// position are saved; on the next plain launch they are on screen before WPF, Chromium or any Corion
/// service has loaded, then the real window takes over once its first page has loaded.
/// Private windows are never captured. Only used while startup restores the last session.
/// Off with CORION_STARTUP_SNAPSHOT=off.
/// File: &lt;profile&gt;\startup-snapshot.bin = "CSNP", version, x, y, width, height (int32 each), then BGRA rows.
/// </summary>
internal static class StartupSnapshot
{
    private const int Magic = 0x504E5343, Version = 1, HeaderBytes = 24;
    private static readonly TimeSpan SafetyLimit = TimeSpan.FromSeconds(10);
    private static IntPtr window;
    private static int dismissed, shown;
    private static Mutex? running;
    private static WndProc? procedure; // kept alive for the native window

    internal static string PathFor(string? profileId) => Path.Combine(ProfilePaths.DirectoryFor(profileId), "startup-snapshot.bin");

    /// <summary>First thing in Main. Plain launches only; never when this profile's Corion already runs.</summary>
    internal static void TryShow(string[] args)
    {
        try
        {
            if (string.Equals(Environment.GetEnvironmentVariable("CORION_STARTUP_SNAPSHOT"), "off", StringComparison.OrdinalIgnoreCase)) return;
            string? profile = null;
            foreach (var arg in args)
            {
                if (!arg.StartsWith("--corion-profile=", StringComparison.Ordinal)) return; // a link, file or action launch
                if (arg == "--corion-profile=default") { profile = null; continue; }
                if (!Guid.TryParseExact(arg["--corion-profile=".Length..], "N", out var id) || id == Guid.Empty) return;
                profile = id.ToString("N");
            }
            if (args.Length == 0)
            {
                var first = ProfileRules.Startup;
                if (first == ProfileRules.Ask) return;
                if (first != ProfileRules.Default) profile = first;
            }
            if (ProfileRules.HasPin(ProfileRules.KeyFor(profile))) return; // nothing is shown before the PIN
            running = new Mutex(false, "Local\\" + AppEdition.Id + ".SnapshotLaunch." +(profile ?? "default"), out var createdNew);
            if (!createdNew) return; // the live Corion takes this launch; no picture
            var path = PathFor(profile);
            if (!File.Exists(path)) return;
            var thread = new Thread(() => Run(path)) { IsBackground = true, Name = "Corion snapshot launch" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { }
    }

    /// <summary>The real window is on screen: clicks go through the picture to it.</summary>
    internal static void WindowShown()
    {
        var hwnd = Volatile.Read(ref window);
        if (hwnd == IntPtr.Zero) return;
        SetWindowLongPtr(hwnd, GwlExStyle, GetWindowLongPtr(hwnd, GwlExStyle) | WsExTransparent | WsExLayered);
        SetLayeredWindowAttributes(hwnd, 0, 255, LwaAlpha);
    }

    /// <summary>The first page has loaded: give Chromium a moment to present it, then remove the picture.</summary>
    internal static void PageLoaded()
    {
        if (Volatile.Read(ref window) == IntPtr.Zero) return;
        _ = Task.Delay(150).ContinueWith(_ => Dismiss());
    }

    internal static void Dismiss()
    {
        if (Interlocked.Exchange(ref dismissed, 1) != 0) return;
        var hwnd = Volatile.Read(ref window);
        if (hwnd != IntPtr.Zero) PostMessage(hwnd, WmClose, IntPtr.Zero, IntPtr.Zero);
    }

    /// <summary>Called when the last normal window closes.</summary>
    internal static void SaveOrClear(Window source, bool keep)
    {
        var path = StartupPath();
        try
        {
            if (!keep || source.WindowState == WindowState.Minimized) { if (File.Exists(path)) File.Delete(path); return; }
            var hwnd = new WindowInteropHelper(source).Handle;
            if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out var rect)) return;
            int width = rect.Right - rect.Left, height = rect.Bottom - rect.Top;
            if (width is <= 0 or > 16384 || height is <= 0 or > 16384) return;
            var screen = GetDC(IntPtr.Zero);
            var memory = CreateCompatibleDC(screen);
            var info = new BitmapInfo { Size = 40, Width = width, Height = -height, Planes = 1, BitCount = 32 };
            var bitmap = CreateDIBSection(memory, ref info, 0, out var bits, IntPtr.Zero, 0);
            var old = SelectObject(memory, bitmap);
            try
            {
                if (!PrintWindow(hwnd, memory, PwRenderFullContent)) return;
                GdiFlush();
                var temporary = path + ".tmp";
                using (var file = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
                {
                    Span<int> header = [Magic, Version, rect.Left, rect.Top, width, height];
                    file.Write(MemoryMarshal.AsBytes(header));
                    unsafe { file.Write(new ReadOnlySpan<byte>((void*)bits, checked(width * height * 4))); }
                }
                File.Move(temporary, path, overwrite: true);
            }
            finally { SelectObject(memory, old); DeleteObject(bitmap); DeleteDC(memory); ReleaseDC(IntPtr.Zero, screen); }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or OverflowException)
        { CrashLog.Write("Startup snapshot not saved", error); }
    }

    private static string StartupPath() => PathFor(ProfilePaths.CurrentId);

    private static unsafe void Run(string path)
    {
        IntPtr bitmap = IntPtr.Zero, memory = IntPtr.Zero;
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
            Span<int> header = stackalloc int[6];
            if (file.Read(MemoryMarshal.AsBytes(header)) != HeaderBytes || header[0] != Magic || header[1] != Version) return;
            int x = header[2], y = header[3], width = header[4], height = header[5];
            if (width is <= 0 or > 16384 || height is <= 0 or > 16384 || file.Length != HeaderBytes + (long)width * height * 4) return;
            var info = new BitmapInfo { Size = 40, Width = width, Height = -height, Planes = 1, BitCount = 32 };
            memory = CreateCompatibleDC(IntPtr.Zero);
            bitmap = CreateDIBSection(memory, ref info, 0, out var bits, IntPtr.Zero, 0);
            if (bitmap == IntPtr.Zero) return;
            file.ReadExactly(new Span<byte>((void*)bits, width * height * 4));
            SelectObject(memory, bitmap);
            procedure = (hwnd, message, wParam, lParam) =>
            {
                switch (message)
                {
                    case WmEraseBackground: return 1;
                    case WmPaint:
                        var dc = BeginPaint(hwnd, out var paint);
                        BitBlt(dc, 0, 0, width, height, memory, 0, 0, SrcCopy);
                        EndPaint(hwnd, ref paint);
                        return 0;
                    case WmDestroy: PostQuitMessage(0); return 0;
                }
                return DefWindowProc(hwnd, message, wParam, lParam);
            };
            var windowClass = new WindowClass { Size = (uint)Marshal.SizeOf<WindowClass>(), Procedure = Marshal.GetFunctionPointerForDelegate(procedure),
                Instance = GetModuleHandle(null), ClassName = "CorionSnapshotLaunch" };
            RegisterClassEx(ref windowClass);
            var hwndNew = CreateWindowEx(WsExToolWindow | WsExTopmost | WsExNoActivate, "CorionSnapshotLaunch", "Corion",
                WsPopup, x, y, width, height, IntPtr.Zero, IntPtr.Zero, windowClass.Instance, IntPtr.Zero);
            if (hwndNew == IntPtr.Zero) return;
            var round = 2; // DWMWCP_ROUND: same corners as the real window
            DwmSetWindowAttribute(hwndNew, 33, ref round, sizeof(int));
            Volatile.Write(ref window, hwndNew);
            if (Volatile.Read(ref dismissed) != 0) { DestroyWindow(hwndNew); return; }
            ShowWindow(hwndNew, SwShowNoActivate);
            UpdateWindow(hwndNew);
            Interlocked.Exchange(ref shown, 1);
            StartupTrace.Mark("snapshot shown");
            _ = Task.Delay(SafetyLimit).ContinueWith(_ => Dismiss());
            while (GetMessage(out var message, IntPtr.Zero, 0, 0) > 0) { TranslateMessage(ref message); DispatchMessage(ref message); }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or EndOfStreamException) { }
        finally
        {
            Volatile.Write(ref window, IntPtr.Zero);
            if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
            if (memory != IntPtr.Zero) DeleteDC(memory);
        }
    }

    private delegate IntPtr WndProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
    private const uint WmPaint = 0x000F, WmEraseBackground = 0x0014, WmDestroy = 0x0002, WmClose = 0x0010, SrcCopy = 0x00CC0020;
    private const uint WsPopup = 0x80000000, WsExToolWindow = 0x80, WsExTopmost = 0x8, WsExNoActivate = 0x08000000;
    private const long WsExTransparent = 0x20, WsExLayered = 0x80000;
    private const int GwlExStyle = -20, SwShowNoActivate = 4, LwaAlpha = 2;
    private const uint PwRenderFullContent = 2;
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct BitmapInfo { public int Size, Width, Height; public short Planes, BitCount; public int Compression, SizeImage, XPelsPerMeter, YPelsPerMeter, ClrUsed, ClrImportant; }
    [StructLayout(LayoutKind.Sequential)] private struct Paint { public IntPtr Dc; public int Erase; public Rect Area; public int Restore, IncUpdate; [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] Reserved; }
    [StructLayout(LayoutKind.Sequential)] private struct Msg { public IntPtr Hwnd; public uint Message; public IntPtr WParam, LParam; public uint Time; public int X, Y; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WindowClass { public uint Size, Style; public IntPtr Procedure; public int ClassExtra, WindowExtra; public IntPtr Instance, Icon, Cursor, Background; public string? MenuName; public string ClassName; public IntPtr SmallIcon; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr hwnd, IntPtr dc, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapInfo info, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr item);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr item);
    [DllImport("gdi32.dll")] private static extern bool GdiFlush();
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr dc, int x, int y, int width, int height, IntPtr source, int sx, int sy, uint rop);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClassEx(ref WindowClass windowClass);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowEx(uint exStyle, string className, string title, uint style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int command);
    [DllImport("user32.dll")] private static extern bool UpdateWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr DefWindowProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern int GetMessage(out Msg message, IntPtr hwnd, uint min, uint max);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref Msg message);
    [DllImport("user32.dll")] private static extern IntPtr DispatchMessage(ref Msg message);
    [DllImport("user32.dll")] private static extern void PostQuitMessage(int code);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern IntPtr BeginPaint(IntPtr hwnd, out Paint paint);
    [DllImport("user32.dll")] private static extern bool EndPaint(IntPtr hwnd, ref Paint paint);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern long GetWindowLongPtr(IntPtr hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern long SetWindowLongPtr(IntPtr hwnd, int index, long value);
    [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint key, byte alpha, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
