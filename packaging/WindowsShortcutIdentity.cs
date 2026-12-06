// Shared by the .NET 8 browser and Windows PowerShell 5.1 Add-Type during setup.
// Keep this file compatible with the Windows PowerShell C# compiler.
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace Corion.WindowsIntegration
{
    public static class ShortcutIdentity
    {
        private static readonly PropertyKey AppIdKey = new PropertyKey(new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), 5);
        private static readonly PropertyKey TitleKey = new PropertyKey(new Guid("F29F85E0-4FF9-1068-AB91-08002B27B3D9"), 2);

        // Returns false for an unrelated shortcut. Never change its executable target.
        public static bool SetAppId(string shortcutPath, string expectedExecutable, string appId)
        {
            if (!Path.IsPathRooted(shortcutPath) || !Path.IsPathRooted(expectedExecutable))
                throw new ArgumentException("Shortcut and executable paths must be absolute.");
            ValidateAppId(appId);
            object linkObject = new ShellLink();
            try
            {
                IPersistFile file = (IPersistFile)linkObject;
                file.Load(shortcutPath, 2); // STGM_READWRITE
                StringBuilder target = new StringBuilder(32768);
                ((IShellLinkW)linkObject).GetPath(target, target.Capacity, IntPtr.Zero, 4); // SLGP_RAWPATH
                string expanded = Environment.ExpandEnvironmentVariables(target.ToString());
                if (!Path.IsPathRooted(expanded) || !string.Equals(Path.GetFullPath(expanded), Path.GetFullPath(expectedExecutable), StringComparison.OrdinalIgnoreCase))
                    return false;
                IPropertyStore store = (IPropertyStore)linkObject;
                PropertyKey key = AppIdKey;
                PropVariant current;
                store.GetValue(ref key, out current);
                try
                {
                    if (current.Type == 31 && Marshal.PtrToStringUni(current.Pointer) == appId)
                    {
                        NotifyShortcutChanged(shortcutPath);
                        return true;
                    }
                }
                finally { PropVariantClear(ref current); }
                PropVariant value = new PropVariant();
                value.Type = 31; // VT_LPWSTR
                value.Pointer = Marshal.StringToCoTaskMemUni(appId);
                try { store.SetValue(ref key, ref value); store.Commit(); file.Save(shortcutPath, true); }
                finally { PropVariantClear(ref value); }
                NotifyShortcutChanged(shortcutPath);
                return true;
            }
            finally { Marshal.FinalReleaseComObject(linkObject); }
        }

        // Saving a .lnk alone does not notify Explorer about a changed target.
        // Refresh only this owned item, preserving the user's pins and layout.
        public static void NotifyShortcutChanged(string shortcutPath)
        {
            if (!Path.IsPathRooted(shortcutPath)) throw new ArgumentException("Shortcut path must be absolute.");
            SHChangeNotify(0x00002000, 0x0005 | 0x2000, shortcutPath, IntPtr.Zero); // UPDATEITEM, PATHW, FLUSHNOWAIT
        }

        // The caller owns/release this ShellLink. Every jump-list action has
        // explicit identity, independently of Explorer's cached executable path.
        public static object CreateTaskLink(string executable, string arguments, string title,
            string description, string workingDirectory, string appId)
        {
            ValidateAppId(appId);
            object linkObject = new ShellLink();
            try
            {
                IShellLinkW link = (IShellLinkW)linkObject;
                link.SetPath(executable);
                link.SetArguments(arguments);
                link.SetDescription(description);
                link.SetWorkingDirectory(workingDirectory);
                link.SetIconLocation(executable, 0);
                IPropertyStore store = (IPropertyStore)linkObject;
                SetStringProperty(store, TitleKey, title);
                SetStringProperty(store, AppIdKey, appId);
                store.Commit();
                return linkObject;
            }
            catch { Marshal.FinalReleaseComObject(linkObject); throw; }
        }

        public static bool TryReadTaskArguments(object linkObject, string executable, out string arguments)
        {
            arguments = string.Empty;
            var link = linkObject as IShellLinkW;
            if (link == null) return false;
            StringBuilder path = new StringBuilder(32768);
            link.GetPath(path, path.Capacity, IntPtr.Zero, 4);
            // Retained removal records can target an earlier Corion build.
            if (!string.Equals(path.ToString(), executable, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(Path.GetFileName(path.ToString()), "Corion.exe", StringComparison.OrdinalIgnoreCase)) return false;
            StringBuilder value = new StringBuilder(32768);
            link.GetArguments(value, value.Capacity);
            arguments = value.ToString();
            return true;
        }

        private static void SetStringProperty(IPropertyStore store, PropertyKey key, string text)
        {
            PropVariant value = new PropVariant();
            value.Type = 31;
            value.Pointer = Marshal.StringToCoTaskMemUni(text);
            try { store.SetValue(ref key, ref value); }
            finally { PropVariantClear(ref value); }
        }

        // Window identity overrides process identity. Stamp before displaying the
        // window so every Corion window belongs to the same taskbar Jump List.
        public static void SetWindowAppId(IntPtr window, string appId)
        {
            ValidateAppId(appId);
            WriteWindowAppId(window, appId, false);
        }

        public static string ReadWindowAppId(IntPtr window)
        {
            Guid interfaceId = typeof(IPropertyStore).GUID;
            IPropertyStore store;
            Marshal.ThrowExceptionForHR(SHGetPropertyStoreForWindow(window, ref interfaceId, out store));
            try
            {
                PropertyKey key = AppIdKey;
                PropVariant value;
                store.GetValue(ref key, out value);
                try { return value.Type == 31 ? Marshal.PtrToStringUni(value.Pointer) ?? string.Empty : string.Empty; }
                finally { PropVariantClear(ref value); }
            }
            finally { Marshal.FinalReleaseComObject(store); }
        }

        // SHGetPropertyStoreForWindow requires owned properties to be removed
        // before destroying the HWND. VT_EMPTY releases the native property.
        public static void ClearWindowAppId(IntPtr window)
        {
            WriteWindowAppId(window, string.Empty, true);
        }

        private static void ValidateAppId(string appId)
        {
            if (string.IsNullOrWhiteSpace(appId) || appId.Length > 128 || appId.IndexOf(' ') >= 0)
                throw new ArgumentException("Invalid application identity.");
        }

        private static void WriteWindowAppId(IntPtr window, string appId, bool clear)
        {
            if (window == IntPtr.Zero) throw new ArgumentException("A valid window handle is required.");
            Guid interfaceId = typeof(IPropertyStore).GUID;
            IPropertyStore store;
            Marshal.ThrowExceptionForHR(SHGetPropertyStoreForWindow(window, ref interfaceId, out store));
            try
            {
                PropertyKey key = AppIdKey;
                PropVariant value = new PropVariant();
                if (!clear)
                {
                    value.Type = 31; // VT_LPWSTR; zero-initialized otherwise means VT_EMPTY.
                    value.Pointer = Marshal.StringToCoTaskMemUni(appId);
                }
                try { store.SetValue(ref key, ref value); }
                finally { PropVariantClear(ref value); }
                // Window stores apply SetValue immediately; Commit has no effect.
            }
            finally { Marshal.FinalReleaseComObject(store); }
        }

        [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
        private class ShellLink { }

        [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellLinkW
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int maximum, IntPtr findData, uint flags);
            void GetIDList(out IntPtr idList);
            void SetIDList(IntPtr idList);
            void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder description, int maximum);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string description);
            void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder directory, int maximum);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string directory);
            void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder arguments, int maximum);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string arguments);
            void GetHotkey(out short hotkey);
            void SetHotkey(short hotkey);
            void GetShowCmd(out int show);
            void SetShowCmd(int show);
            void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder icon, int maximum, out int index);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string icon, int index);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
            void Resolve(IntPtr window, uint flags);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string path);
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

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        private struct PropertyKey
        {
            public Guid Format;
            public uint Id;
            public PropertyKey(Guid format, uint id) { Format = format; Id = id; }
        }
        // Native PROPVARIANT is 24 bytes on x64, used by both supported callers.
        [StructLayout(LayoutKind.Explicit, Size = 24)]
        private struct PropVariant
        {
            [FieldOffset(0)] public ushort Type;
            [FieldOffset(8)] public IntPtr Pointer;
        }
        [DllImport("ole32.dll")]
        private static extern int PropVariantClear(ref PropVariant value);

        [DllImport("shell32.dll", ExactSpelling = true)]
        private static extern int SHGetPropertyStoreForWindow(IntPtr window, ref Guid interfaceId,
            [MarshalAs(UnmanagedType.Interface)] out IPropertyStore store);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern void SHChangeNotify(uint eventId, uint flags,
            [MarshalAs(UnmanagedType.LPWStr)] string item, IntPtr secondItem);
    }
}
