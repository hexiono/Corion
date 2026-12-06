using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;
using Corion.WindowsIntegration;

namespace Corion.Shell;

public partial class MainWindow
{
    private const int TaskbarWindowDestroy = 0x0002; // WM_DESTROY; HWND is still valid.
    private HwndSource? taskbarWindowSource;
    private uint taskbarButtonCreatedMessage;
    private bool ownsTaskbarWindowIdentity;
    private bool taskbarReconnectQueued;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var handle = new WindowInteropHelper(this).Handle;
        RoundWindowCorners(handle);
        try
        {
            ShortcutIdentity.SetWindowAppId(handle, TaskbarJumpList.CurrentAppId);
            ownsTaskbarWindowIdentity = true;
        }
        catch (Exception error) when (error is COMException or ArgumentException)
        {
            CrashLog.Write("Taskbar window identity unavailable", error);
        }

        taskbarWindowSource = HwndSource.FromHwnd(handle);
        if (taskbarWindowSource is null) return;
        taskbarButtonCreatedMessage = RegisterTaskbarWindowMessage("TaskbarButtonCreated");
        if (taskbarButtonCreatedMessage == 0)
            CrashLog.Write("Taskbar recreation notification unavailable", new Win32Exception(Marshal.GetLastWin32Error()));
        taskbarWindowSource.AddHook(TaskbarWindowMessage);
        taskbarWindowSource.Disposed += TaskbarWindowSourceDisposed;
        QueueTaskbarReconnect();
    }

    private nint TaskbarWindowMessage(nint handle, int message, nint wParam, nint lParam, ref bool handled)
    {
        // Restore/maximize starts (taskbar click, caption button, Win+Up): wake the shown page and lift memory
        // limits now, before Windows animates the window back, instead of after (StateChanged/Activated).
        if (message == 0x0112 && ((int)wParam & 0xFFF0) is 0xF120 or 0xF030)
        {
            coveredSince = null;
            ThawCovered();
            ElasticMemoryCap.WindowRestoring();
        }
        // Minimize: wake a page frozen while covered before it is hidden (frozen + hidden came back blank).
        if (message == 0x0112 && ((int)wParam & 0xFFF0) == 0xF020) { coveredSince = null; ThawCovered(); }
        if (taskbarButtonCreatedMessage != 0 && (uint)message == taskbarButtonCreatedMessage)
            QueueTaskbarReconnect();
        else if (message == TaskbarWindowDestroy && ownsTaskbarWindowIdentity)
        {
            ownsTaskbarWindowIdentity = false;
            try { ShortcutIdentity.ClearWindowAppId(handle); }
            catch (Exception error) when (error is COMException or ArgumentException)
            { CrashLog.Write("Taskbar window identity release unavailable", error); }
        }
        // WPF and other chrome hooks still need to receive these messages.
        return nint.Zero;
    }

    private void QueueTaskbarReconnect()
    {
        if (taskbarReconnectQueued || IsShellClosed || Dispatcher.HasShutdownStarted) return;
        taskbarReconnectQueued = true;
        // Initial SourceInitialized precedes App.Taskbar assignment. Defer to
        // the dispatcher; all windows then share the publisher's 500 ms debounce.
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            taskbarReconnectQueued = false;
            if (!IsShellClosed && !Dispatcher.HasShutdownStarted)
            {
                try
                {
                    var identity = ShortcutIdentity.ReadWindowAppId(new WindowInteropHelper(this).Handle);
                    CrashLog.Write("Taskbar window identity", details: "windowAppID=" + identity);
                }
                catch (COMException error) { CrashLog.Write("Taskbar window identity inspection unavailable", error); }
                application.Taskbar?.RefreshAfterTaskbarCreated();
            }
        }));
    }

    private void TaskbarWindowSourceDisposed(object? sender, EventArgs e)
    {
        if (taskbarWindowSource is not null) taskbarWindowSource.Disposed -= TaskbarWindowSourceDisposed;
        taskbarWindowSource = null;
    }

    [DllImport("user32.dll", EntryPoint = "RegisterWindowMessageW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern uint RegisterTaskbarWindowMessage(string message);

    // Windows 11 rounds the window like Brave's (and draws its shadow). Windows 10 ignores it.
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private static void RoundWindowCorners(IntPtr handle)
    {
        try { int round = 2; DwmSetWindowAttribute(handle, 33, ref round, sizeof(int)); } // DWMWA_WINDOW_CORNER_PREFERENCE = DWMWCP_ROUND
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException) { }
    }
}
