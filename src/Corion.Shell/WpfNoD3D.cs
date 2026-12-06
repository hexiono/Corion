using System.IO;
using System.Runtime.InteropServices;

namespace Corion.Shell;

/// <summary>
/// Keeps WPF's Direct3D 9 probe out of Corion's main process.
///
/// 5.0-Chromium draws its WPF window in software (App.OnStartup, ProcessRenderMode = SoftwareOnly), yet WPF's
/// graphics core (wpfgfx_cor3.dll) still loads d3d9.dll at start to list the graphics adapters, and d3d9 pulls
/// the Nvidia/Intel user-mode drivers (nvgpucomp64, nvd3dumx, igd9dxva64 ...) into the process, 1-3 s after
/// launch (seen 27 Nov 2026). They draw nothing. Chromium's own GPU process is untouched.
///
/// Before any WPF code runs, this patches wpfgfx's import table so its LoadLibrary calls report d3d9.dll as
/// missing. WPF then takes the path it takes on machines without Direct3D (Remote Desktop, server core):
/// software rendering, which Corion already uses, so nothing on screen changes.
///
///   CORION_WPF_RENDER=gpu   WPF draws on the GPU again; the patch is skipped too.
///   CORION_WPF_D3D=on       keep software drawing but let WPF load d3d9 (A/B benchmarks).
/// </summary>
internal static unsafe class WpfNoD3D
{
    private static nint realLoadLibraryW, realLoadLibraryExW, realLoadLibraryA, realLoadLibraryExA;
    internal static int Blocked;

    internal static void TryApply()
    {
        try
        {
            if (string.Equals(Environment.GetEnvironmentVariable("CORION_WPF_RENDER"), "gpu", StringComparison.OrdinalIgnoreCase)) return;
            if (string.Equals(Environment.GetEnvironmentVariable("CORION_WPF_D3D"), "on", StringComparison.OrdinalIgnoreCase)) return;
            // PresentationCore's folder holds wpfgfx_cor3.dll. Reading an assembly's location does not start WPF.
            var directory = Path.GetDirectoryName(typeof(System.Windows.Media.Visual).Assembly.Location);
            var path = directory is null ? null : Path.Combine(directory, "wpfgfx_cor3.dll");
            if (path is null || !File.Exists(path)) return;
            var module = NativeLibrary.Load(path);
            var patched = 0;
            patched += Patch(module, "LoadLibraryW", (nint)(delegate* unmanaged<char*, nint>)&HookW, ref realLoadLibraryW);
            patched += Patch(module, "LoadLibraryExW", (nint)(delegate* unmanaged<char*, nint, uint, nint>)&HookExW, ref realLoadLibraryExW);
            patched += Patch(module, "LoadLibraryA", (nint)(delegate* unmanaged<byte*, nint>)&HookA, ref realLoadLibraryA);
            patched += Patch(module, "LoadLibraryExA", (nint)(delegate* unmanaged<byte*, nint, uint, nint>)&HookExA, ref realLoadLibraryExA);
            StartupTrace.Mark($"WPF d3d9 block: {patched} imports patched");
        }
        catch (Exception error)
        {
            // Never stop Corion from starting over this; WPF just loads d3d9 as before.
            CrashLog.Write("WPF d3d9 block skipped", error);
        }
    }

    private static bool IsD3D9(string? name)
    {
        if (string.IsNullOrEmpty(name)) return false;
        var file = Path.GetFileName(name.TrimEnd());
        return string.Equals(file, "d3d9.dll", StringComparison.OrdinalIgnoreCase) || string.Equals(file, "d3d9", StringComparison.OrdinalIgnoreCase);
    }

    private const int ErrorModNotFound = 126;

    [UnmanagedCallersOnly]
    private static nint HookW(char* name)
    {
        if (IsD3D9(name == null ? null : new string(name))) { Interlocked.Increment(ref Blocked); SetLastError(ErrorModNotFound); return 0; }
        return ((delegate* unmanaged<char*, nint>)realLoadLibraryW)(name);
    }

    [UnmanagedCallersOnly]
    private static nint HookExW(char* name, nint file, uint flags)
    {
        if (IsD3D9(name == null ? null : new string(name))) { Interlocked.Increment(ref Blocked); SetLastError(ErrorModNotFound); return 0; }
        return ((delegate* unmanaged<char*, nint, uint, nint>)realLoadLibraryExW)(name, file, flags);
    }

    [UnmanagedCallersOnly]
    private static nint HookA(byte* name)
    {
        if (IsD3D9(name == null ? null : Marshal.PtrToStringAnsi((nint)name))) { Interlocked.Increment(ref Blocked); SetLastError(ErrorModNotFound); return 0; }
        return ((delegate* unmanaged<byte*, nint>)realLoadLibraryA)(name);
    }

    [UnmanagedCallersOnly]
    private static nint HookExA(byte* name, nint file, uint flags)
    {
        if (IsD3D9(name == null ? null : Marshal.PtrToStringAnsi((nint)name))) { Interlocked.Increment(ref Blocked); SetLastError(ErrorModNotFound); return 0; }
        return ((delegate* unmanaged<byte*, nint, uint, nint>)realLoadLibraryExA)(name, file, flags);
    }

    /// <summary>Points one named import of <paramref name="module"/> (from any DLL) at <paramref name="hook"/>.</summary>
    private static int Patch(nint module, string function, nint hook, ref nint original)
    {
        var count = 0;
        var b = (byte*)module;
        var peOffset = *(int*)(b + 0x3C);
        var optional = b + peOffset + 24;
        if (*(ushort*)optional != 0x20B) return 0; // PE32+ only (Corion is x64)
        var importRva = *(uint*)(optional + 120);   // DataDirectory[1].VirtualAddress
        if (importRva == 0) return 0;
        for (var desc = b + importRva; *(uint*)(desc + 12) != 0; desc += 20)
        {
            var names = *(uint*)desc;              // OriginalFirstThunk
            var thunks = *(uint*)(desc + 16);      // FirstThunk (the IAT)
            if (names == 0) names = thunks;
            for (var i = 0; ; i++)
            {
                var entry = *(ulong*)(b + names + i * 8);
                if (entry == 0) break;
                if ((entry & 0x8000000000000000UL) != 0) continue; // by ordinal
                var importName = Marshal.PtrToStringAnsi((nint)(b + (uint)entry + 2));
                if (!string.Equals(importName, function, StringComparison.Ordinal)) continue;
                var slot = (nint*)(b + thunks + i * 8);
                if (!VirtualProtect((nint)slot, (nuint)sizeof(nint), 0x04, out var old)) continue;
                if (original == 0) original = *slot;
                *slot = hook;
                VirtualProtect((nint)slot, (nuint)sizeof(nint), old, out _);
                count++;
            }
        }
        return count;
    }

    [DllImport("kernel32.dll")] private static extern bool VirtualProtect(nint address, nuint size, uint protect, out uint old);
    [DllImport("kernel32.dll")] private static extern void SetLastError(int error);
}
