using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace Corion.Shell;

/// <summary>Preserves named profile selection when Windows creates a taskbar pin.</summary>
internal static class ProfileWindowIdentity
{
    internal static void Configure(MainWindow window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        try
        {
            Write(handle, clear: false);
            // Window property strings must be cleared before its HWND disappears.
            HwndSource.FromHwnd(handle)?.AddHook(WindowMessage);
        }
        catch (Exception error) when (error is COMException or ArgumentException)
        { CrashLog.Write("Profile taskbar relaunch identity unavailable", error); }
    }

    private static nint WindowMessage(nint handle, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == 0x0002) // WM_DESTROY; property store is still available.
        {
            try { Write(handle, clear: true); }
            catch (COMException error) { CrashLog.Write("Profile taskbar relaunch identity cleanup failed", error); }
        }
        return nint.Zero;
    }

    private static void Write(nint handle, bool clear)
    {
        var interfaceId = typeof(IPropertyStore).GUID;
        Marshal.ThrowExceptionForHR(SHGetPropertyStoreForWindow(handle, ref interfaceId, out var store));
        try
        {
            var executable = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "Corion.exe");
            Set(store, 2, clear ? null : "\"" + executable + "\" " + ProfilePaths.LaunchArgument);
            Set(store, 4, clear ? null : "Corion - " + ProfilePaths.CurrentDisplayName);
            store.Commit();
        }
        finally { Marshal.FinalReleaseComObject(store); }
    }

    private static void Set(IPropertyStore store, uint id, string? text)
    {
        var key = new PropertyKey { FormatId = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), Id = id };
        var value = new PropVariant();
        if (text is not null) { value.Type = 31; value.Pointer = Marshal.StringToCoTaskMemUni(text); }
        try { store.SetValue(ref key, ref value); }
        finally { if (value.Pointer != nint.Zero) Marshal.FreeCoTaskMem(value.Pointer); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey { internal Guid FormatId; internal uint Id; }
    [StructLayout(LayoutKind.Explicit, Size = 16)]
    private struct PropVariant
    {
        [FieldOffset(0)] internal ushort Type;
        [FieldOffset(8)] internal nint Pointer;
    }
    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        void GetCount(out uint count);
        void GetAt(uint index, out PropertyKey key);
        void GetValue(ref PropertyKey key, out PropVariant value);
        void SetValue(ref PropertyKey key, ref PropVariant value);
        void Commit();
    }
    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHGetPropertyStoreForWindow(nint window, ref Guid interfaceId, out IPropertyStore store);
}
