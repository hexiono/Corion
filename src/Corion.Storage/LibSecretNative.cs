using System.Reflection;
using System.Runtime.InteropServices;

namespace Corion.Storage;

internal static class LibSecretNative
{
    internal const string LibraryName = "libsecret-1.so.0";
    private const string GLibLibraryName = "libglib-2.0.so.0";

    private static nint _secretLibrary;
    private static nint _glibLibrary;
    private static bool _available;

    internal static IntPtr StringHash { get; private set; }
    internal static IntPtr StringEqual { get; private set; }
    internal static IntPtr Free { get; private set; }

    static LibSecretNative()
    {
        if (!OperatingSystem.IsLinux()) return;
        try
        {
            if (!TryLoadSecretLibrary(out _secretLibrary) || !TryLoadGLibLibrary(out _glibLibrary)) return;
            if (!HasRequiredExports()) return;

            NativeLibrary.SetDllImportResolver(typeof(LibSecretNative).Assembly, Resolve);
            StringHash = Export(_glibLibrary, "g_str_hash");
            StringEqual = Export(_glibLibrary, "g_str_equal");
            Free = Export(_glibLibrary, "g_free");
            _available = true;
        }
        catch (Exception error) when (error is DllNotFoundException or BadImageFormatException or
            InvalidOperationException or EntryPointNotFoundException)
        {
            _available = false;
        }
    }

    internal static bool IsAvailable => _available;

    private static bool TryLoadSecretLibrary(out nint handle)
    {
        foreach (var candidate in new[] { "libsecret-1.so.0", "libsecret-1.so.0.0.0", "libsecret-1.so" })
            if (NativeLibrary.TryLoad(candidate, out handle)) return true;
        handle = IntPtr.Zero;
        return false;
    }

    private static bool TryLoadGLibLibrary(out nint handle)
    {
        foreach (var candidate in new[] { "libglib-2.0.so.0", "libglib-2.0.so" })
            if (NativeLibrary.TryLoad(candidate, out handle)) return true;
        handle = IntPtr.Zero;
        return false;
    }

    private static bool HasRequiredExports()
    {
        string[] secretExports =
        [
            "secret_schema_newv", "secret_schema_unref",
            "secret_password_storev_binary_sync", "secret_password_lookupv_binary_sync",
            "secret_password_clearv_sync", "secret_value_new", "secret_value_get", "secret_value_unref"
        ];
        foreach (var name in secretExports)
            if (!NativeLibrary.TryGetExport(_secretLibrary, name, out _)) return false;

        string[] glibExports =
        [
            "g_str_hash", "g_str_equal", "g_strdup", "g_free", "g_error_free",
            "g_hash_table_new_full", "g_hash_table_insert", "g_hash_table_unref"
        ];
        foreach (var name in glibExports)
            if (!NativeLibrary.TryGetExport(_glibLibrary, name, out _)) return false;
        return true;
    }

    private static IntPtr Export(nint library, string name)
    {
        if (!NativeLibrary.TryGetExport(library, name, out var address))
            throw new EntryPointNotFoundException(name);
        return address;
    }

    private static nint Resolve(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (libraryName == LibraryName || libraryName == "libsecret-1.so" || libraryName == "libsecret-1.so.0.0.0")
            return _secretLibrary;
        if (libraryName == GLibLibraryName || libraryName == "libglib-2.0.so") return _glibLibrary;
        return IntPtr.Zero;
    }

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern IntPtr secret_schema_newv(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int flags, IntPtr attributes);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void secret_schema_unref(IntPtr schema);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int secret_password_storev_binary_sync(
        IntPtr schema, IntPtr attributes,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string? collection,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string label,
        IntPtr value, IntPtr cancellable, out IntPtr error);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern IntPtr secret_password_lookupv_binary_sync(
        IntPtr schema, IntPtr attributes, IntPtr cancellable, out IntPtr error);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int secret_password_clearv_sync(
        IntPtr schema, IntPtr attributes, IntPtr cancellable, out IntPtr error);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern IntPtr secret_value_new(
        IntPtr secret, IntPtr length, [MarshalAs(UnmanagedType.LPUTF8Str)] string contentType);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern IntPtr secret_value_get(IntPtr value, out UIntPtr length);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void secret_value_unref(IntPtr value);

    [DllImport(GLibLibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern IntPtr g_strdup([MarshalAs(UnmanagedType.LPUTF8Str)] string value);

    [DllImport(GLibLibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void g_free(IntPtr memory);

    [DllImport(GLibLibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void g_error_free(IntPtr error);

    [DllImport(GLibLibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern IntPtr g_hash_table_new_full(
        IntPtr hashFunction, IntPtr keyEqualFunction, IntPtr keyDestroyFunction, IntPtr valueDestroyFunction);

    [DllImport(GLibLibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int g_hash_table_insert(IntPtr table, IntPtr key, IntPtr value);

    [DllImport(GLibLibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void g_hash_table_unref(IntPtr table);
}
