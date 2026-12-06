using System.Runtime.InteropServices;

namespace Corion.Shell;

/// <summary>
/// Event-driven replacement for polling (27 Nov 2026): one small thread with a message-only window that
///   - reports the next keyboard/mouse input (Raw Input, only while <see cref="ListenForInput"/> is on, so
///     moving the mouse in other apps costs nothing), and
///   - reports foreground changes, window move/size ends and minimize/restore anywhere on the desktop
///     (WinEvent hooks, out of context: Windows posts them, nothing is injected into other apps).
/// Its thread sleeps in GetMessage between events: no timer, no wake-ups while nothing happens.
/// </summary>
internal static class InputWatch
{
    /// <summary>Raised on the watch thread for the first input after <see cref="ListenForInput"/>(true).</summary>
    internal static event Action? Input;
    /// <summary>Raised on the watch thread: foreground window changed (argument: new foreground window).</summary>
    internal static event Action<IntPtr>? ForegroundChanged;
    /// <summary>Raised on the watch thread: some window finished moving/resizing, was minimized or restored.</summary>
    internal static event Action? WindowsChanged;

    private static IntPtr window;
    private static Thread? thread;
    private static volatile bool listening;
    private static readonly object gate = new();
    private static WndProc? proc;
    private static WinEventProc? hook;

    internal static void Start()
    {
        lock (gate)
        {
            if (thread is not null) return;
            var ready = new ManualResetEventSlim();
            thread = new Thread(() => Run(ready)) { IsBackground = true, Name = "Corion input watch" };
            thread.Start();
            ready.Wait(TimeSpan.FromSeconds(2));
        }
    }

    /// <summary>Turns input reports on (until the next input arrives) or off.</summary>
    internal static void ListenForInput(bool on)
    {
        if (listening == on) return;
        listening = on;
        var target = window;
        if (target != IntPtr.Zero) PostMessage(target, on ? WmListen : WmStopListening, IntPtr.Zero, IntPtr.Zero);
    }

    private static void Run(ManualResetEventSlim ready)
    {
        try
        {
            proc = WindowProcedure;
            var wc = new WndClassEx { Size = (uint)Marshal.SizeOf<WndClassEx>(), Proc = proc, Instance = GetModuleHandle(null), ClassName = "CorionInputWatch" };
            RegisterClassEx(ref wc);
            window = CreateWindowEx(0, "CorionInputWatch", string.Empty, 0, 0, 0, 0, 0, new IntPtr(-3) /* HWND_MESSAGE */, IntPtr.Zero, wc.Instance, IntPtr.Zero);
            hook = WinEvent;
            SetWinEventHook(EventSystemForeground, EventSystemForeground, IntPtr.Zero, hook, 0, 0, WinEventOutOfContext | WinEventSkipOwnThread);
            SetWinEventHook(EventSystemMoveSizeEnd, EventSystemMoveSizeEnd, IntPtr.Zero, hook, 0, 0, WinEventOutOfContext | WinEventSkipOwnThread);
            SetWinEventHook(EventSystemMinimizeStart, EventSystemMinimizeEnd, IntPtr.Zero, hook, 0, 0, WinEventOutOfContext | WinEventSkipOwnThread);
            // Windows shown, hidden or raised without being activated (a covering window closes, a tool raises
            // a window): these change what covers Corion too. Only top-level windows count (filtered below).
            SetWinEventHook(EventObjectShow, EventObjectReorder, IntPtr.Zero, hook, 0, 0, WinEventOutOfContext | WinEventSkipOwnThread);
            if (listening) Register(true);
        }
        catch (Exception error) { CrashLog.Write("Input watch unavailable", error); }
        finally { ready.Set(); }
        while (GetMessage(out var message, IntPtr.Zero, 0, 0) > 0) { TranslateMessage(ref message); DispatchMessage(ref message); }
    }

    private static IntPtr WindowProcedure(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam)
    {
        switch (message)
        {
            case WmInput:
                // One report is enough: stop listening at once (no flood of mouse-move messages), then tell.
                if (listening) { listening = false; Register(false); Safe(() => Input?.Invoke()); }
                else Register(false);
                break;
            case WmListen: if (listening) Register(true); return IntPtr.Zero;
            case WmStopListening: if (!listening) Register(false); return IntPtr.Zero;
        }
        return DefWindowProc(hwnd, message, wParam, lParam);
    }

    private static bool registered;
    /// <summary>False while someone else in this process (Chromium's pointer lock) owns mouse/keyboard Raw Input; then callers poll.</summary>
    internal static volatile bool Usable = true;

    private static void Register(bool on)
    {
        if (registered == on) return;
        if (on && OtherRegistration()) { Usable = false; listening = false; return; }
        Usable = true;
        var devices = new RawInputDevice[]
        {
            new() { UsagePage = 1, Usage = 2, Flags = on ? RidevInputSink : RidevRemove, Target = on ? window : IntPtr.Zero },
            new() { UsagePage = 1, Usage = 6, Flags = on ? RidevInputSink : RidevRemove, Target = on ? window : IntPtr.Zero },
        };
        if (RegisterRawInputDevices(devices, (uint)devices.Length, (uint)Marshal.SizeOf<RawInputDevice>())) registered = on;
    }

    private static bool OtherRegistration()
    {
        uint count = 0, size = (uint)Marshal.SizeOf<RawInputDevice>();
        GetRegisteredRawInputDevices(null, ref count, size);
        if (count == 0) return false;
        var list = new RawInputDevice[count];
        if (GetRegisteredRawInputDevices(list, ref count, size) == unchecked((uint)-1)) return true;
        return list.Any(d => d.UsagePage == 1 && d.Usage is 2 or 6 && d.Target != window);
    }

    private static void WinEvent(IntPtr hook, uint type, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (type == EventSystemForeground) { Safe(() => ForegroundChanged?.Invoke(hwnd)); return; }
        if (type is EventObjectShow or EventObjectHide)
        {
            // Tooltips, menus and child controls fire these constantly: only real top-level windows matter.
            if (idObject != 0 || hwnd == IntPtr.Zero || GetAncestor(hwnd, GaRoot) != hwnd) return;
        }
        else if (type == EventObjectReorder) { if (hwnd != GetDesktopWindow()) return; }
        else if (idObject != 0) return;
        Safe(() => WindowsChanged?.Invoke());
    }

    private static void Safe(Action action)
    {
        try { action(); } catch (Exception error) { CrashLog.Write("Input watch handler failed", error); }
    }

    private const uint WmInput = 0x00FF, WmListen = 0x8001, WmStopListening = 0x8002;
    private const uint RidevRemove = 0x1, RidevInputSink = 0x100;
    private const uint EventSystemForeground = 0x0003, EventSystemMoveSizeEnd = 0x000B, EventSystemMinimizeStart = 0x0016, EventSystemMinimizeEnd = 0x0017;
    private const uint WinEventOutOfContext = 0x0, WinEventSkipOwnThread = 0x1;
    private const uint EventObjectShow = 0x8002, EventObjectHide = 0x8003, EventObjectReorder = 0x8004, GaRoot = 2;
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr GetDesktopWindow();

    private delegate IntPtr WndProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
    private delegate void WinEventProc(IntPtr hook, uint type, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WndClassEx
    {
        public uint Size, Style; public WndProc Proc; public int ClassExtra, WindowExtra;
        public IntPtr Instance, Icon, Cursor, Background; public string? MenuName; public string ClassName; public IntPtr SmallIcon;
    }
    [StructLayout(LayoutKind.Sequential)] private struct RawInputDevice { public ushort UsagePage, Usage; public uint Flags; public IntPtr Target; }
    [StructLayout(LayoutKind.Sequential)] private struct Msg { public IntPtr Hwnd; public uint Message; public IntPtr WParam, LParam; public uint Time; public int X, Y; }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClassEx(ref WndClassEx wc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateWindowEx(uint exStyle, string className, string name, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr DefWindowProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern int GetMessage(out Msg message, IntPtr hwnd, uint min, uint max);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref Msg message);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr DispatchMessage(ref Msg message);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterRawInputDevices(RawInputDevice[] devices, uint count, uint size);
    [DllImport("user32.dll")] private static extern uint GetRegisteredRawInputDevices([Out] RawInputDevice[]? devices, ref uint count, uint size);
    [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventProc proc, uint process, uint thread, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
}
