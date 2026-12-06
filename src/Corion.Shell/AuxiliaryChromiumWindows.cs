using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using CefSharp;

namespace Corion.Shell;

/// <summary>Closes extension-created native Chrome windows before purge/exit.</summary>
internal static class AuxiliaryChromiumWindows
{
    private const uint CloseMessage = 0x0010;
    private const long ChildStyle = 0x40000000, CaptionStyle = 0x00C00000;

    internal static async Task CloseAsync()
    {
        var elapsed = Stopwatch.StartNew();
        LogWindowInventory();
        while (elapsed.Elapsed < TimeSpan.FromSeconds(4))
        {
            foreach (var handle in FindWindows())
            {
                // Recheck identity because the window may disappear during enumeration.
                if (IsAuxiliary(handle) && !PostMessage(handle, CloseMessage, IntPtr.Zero, IntPtr.Zero) && IsWindow(handle))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "An extension window could not be closed.");
            }
            await Task.Delay(100).ConfigureAwait(false);
            if (FindWindows().Count != 0) continue;
            // Chrome native destruction is asynchronous on CEF's independent UI
            // thread. Do not infer profile release only from HWND disappearance.
            await Cef.UIThreadTaskFactory.StartNew(() => { }).WaitObservedAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            await Task.Delay(100).ConfigureAwait(false);
            await Cef.UIThreadTaskFactory.StartNew(() => { }).WaitObservedAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            if (FindWindows().Count == 0) return;
        }
        throw new InvalidOperationException("An extension window is still open. Close it and retry clearing data. Its profile has not been reset.");
    }

    private static List<IntPtr> FindWindows()
    {
        var result = new List<IntPtr>();
        EnumWindow callback = (handle, _) => { if (IsAuxiliary(handle)) result.Add(handle); return true; };
        if (!EnumWindows(callback, IntPtr.Zero)) throw new Win32Exception(Marshal.GetLastWin32Error());
        GC.KeepAlive(callback);
        return result;
    }

    private static bool IsAuxiliary(IntPtr handle)
    {
        GetWindowThreadProcessId(handle, out var processId);
        if (processId != (uint)Environment.ProcessId) return false;
        var name = new StringBuilder(128);
        if (GetClassName(handle, name, name.Capacity) == 0 ||
            !name.ToString().StartsWith("Chrome_WidgetWin_", StringComparison.Ordinal)) return false;
        var style = GetWindowLongPtr(handle, -16).ToInt64(); // GWL_STYLE
        if ((style & ChildStyle) != 0) return false;
        // Chromium also owns hidden infrastructure/message windows of this
        // class. A class name alone neither proves a browser nor profile use.
        // Retain closure checks for captioned, visible and renderer-owning
        // windows, including hidden/minimized extension browser windows.
        return (style & CaptionStyle) == CaptionStyle || IsWindowVisible(handle) || HasRendererChild(handle);
    }

    private static bool HasRendererChild(IntPtr window)
    {
        var found = false;
        EnumWindow callback = (child, _) =>
        {
            var name = new StringBuilder(128);
            if (GetClassName(child, name, name.Capacity) != 0 && name.ToString() == "Chrome_RenderWidgetHostHWND") found = true;
            return !found;
        };
        EnumChildWindows(window, callback, IntPtr.Zero);
        GC.KeepAlive(callback);
        return found;
    }

    private static void LogWindowInventory()
    {
        // HWND/class/style only; never titles, URLs or content. These distinguish
        // infrastructure survivors from browser windows in a failed shutdown.
        var descriptions = new List<string>();
        EnumWindow callback = (handle, _) =>
        {
            GetWindowThreadProcessId(handle, out var owner);
            var name = new StringBuilder(128);
            if (owner == (uint)Environment.ProcessId && GetClassName(handle, name, name.Capacity) != 0 &&
                name.ToString().StartsWith("Chrome_WidgetWin_", StringComparison.Ordinal))
                descriptions.Add($"hwnd={handle:X}; class={name}; style=0x{GetWindowLongPtr(handle, -16).ToInt64():X}; visible={IsWindowVisible(handle)}; browserCandidate={IsAuxiliary(handle)}");
            return true;
        };
        EnumWindows(callback, IntPtr.Zero); GC.KeepAlive(callback);
        if (descriptions.Count > 0) CrashLog.Write("Chromium native window inventory", details: string.Join(" | ", descriptions));
    }

    private delegate bool EnumWindow(IntPtr handle, IntPtr parameter);
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindow callback, IntPtr parameter);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetClassName(IntPtr handle, StringBuilder name, int maximum);
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr handle, out uint processId);
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(IntPtr handle, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr handle);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr handle, int index);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr handle);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumChildWindows(IntPtr handle, EnumWindow callback, IntPtr parameter);
}
