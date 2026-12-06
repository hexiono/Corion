using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;

namespace Corion.Shell;

// A drag-scoped, thread-local observer survives the asynchronous scroll capture
// and Windows' modal caption loop. It never consumes or synthesizes input.
internal sealed class TabDragInput : IDisposable
{
    private readonly HookCallback mouseCallback;
    private readonly HookCallback keyboardCallback;
    private nint mouseHook, keyboardHook;
    private bool disposed;
    public Point? ReleasedAt { get; private set; }
    public bool IsCancelled { get; private set; }
    public bool CanMerge { get; }

    public TabDragInput()
    {
        mouseCallback = ObserveMouse;
        keyboardCallback = ObserveKeyboard;
        var thread = GetCurrentThreadId();
        mouseHook = SetWindowsHookEx(7, mouseCallback, 0, thread); // WH_MOUSE
        var mouseError = mouseHook == 0 ? Marshal.GetLastWin32Error() : 0;
        keyboardHook = SetWindowsHookEx(2, keyboardCallback, 0, thread); // WH_KEYBOARD
        CanMerge = mouseHook != 0 && keyboardHook != 0;
        if (!CanMerge)
            CrashLog.Write("Tab drag input observation unavailable",
                new Win32Exception(mouseHook == 0 ? mouseError : Marshal.GetLastWin32Error()));
    }

    private nint ObserveMouse(int code, nint message, nint data)
    {
        // MOUSEHOOKSTRUCT begins with a physical-screen POINT. Freeze the first
        // release; subsequent cursor motion cannot redirect a completed drop.
        if (!disposed && !IsCancelled && ReleasedAt is null && code >= 0 &&
            (message == 0x0202 || message == 0x00A2)) // WM_LBUTTONUP / WM_NCLBUTTONUP
            ReleasedAt = new Point(Marshal.ReadInt32(data), Marshal.ReadInt32(data, 4));
        return CallNextHookEx(0, code, message, data);
    }

    private nint ObserveKeyboard(int code, nint key, nint flags)
    {
        if (!disposed && ReleasedAt is null && code >= 0 && ((long)flags & 0x80000000L) == 0 &&
            (key == 27 || (key == 9 && ((long)flags & 0x20000000L) != 0))) IsCancelled = true;
        return CallNextHookEx(0, code, key, flags);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        if (mouseHook != 0) { UnhookWindowsHookEx(mouseHook); mouseHook = 0; }
        if (keyboardHook != 0) { UnhookWindowsHookEx(keyboardHook); keyboardHook = 0; }
        GC.KeepAlive(mouseCallback); GC.KeepAlive(keyboardCallback);
    }

    private delegate nint HookCallback(int code, nint wParam, nint lParam);

    [DllImport("user32.dll", EntryPoint = "SetWindowsHookExW", SetLastError = true)]
    private static extern nint SetWindowsHookEx(int id, HookCallback callback, nint module, uint thread);
    [DllImport("user32.dll")]
    private static extern nint CallNextHookEx(nint hook, int code, nint wParam, nint lParam);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();
}
