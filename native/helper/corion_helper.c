// Corion's native Chromium helper (GPU, page, utility processes).
//
// CefSharp's own helper (CefSharp.BrowserSubprocess.exe) is a .NET program, so every Chromium child
// process Corion started booted the whole .NET runtime (coreclr, clrjit, CoreLib): measured 26 Nov 2026,
// GPU 80 MB owned vs Chrome's 48, storage 37 vs 13, page processes 63-165 vs 15-46.
//
// This helper is what Chrome's helper is at its core: load libcef.dll and hand over to Chromium.
// Page processes (--type=renderer) run natively when Corion sets CORION_HELPER_RENDERER=native; otherwise they
// need CefSharp's .NET side (CefSharp.PostMessage, script
// results), so for those only it starts .NET in-process exactly the way CefSharp's own launcher does
// (nethost -> hostfxr -> CefSharp.BrowserSubprocess.dll). GPU, utility and every other process type
// run without .NET. Measured with all types native: Reddit owned 607 -> 474 MB.
//
// Pinned to CEF API version 15600 (CEF 156 stable API); libcef.dll is loaded from this exe's folder.
#include <windows.h>
#include <shellapi.h>
#include <wchar.h>
#define NETHOST_USE_AS_STATIC
#include "nethost.h"

typedef struct { HINSTANCE instance; } cef_main_args_t;
typedef const char* (*cef_api_hash_fn)(int version, int entry);
typedef int (*cef_execute_process_fn)(const cef_main_args_t* args, void* application, void* windows_sandbox_info);
typedef int (__cdecl *hostfxr_main_startupinfo_fn)(int argc, const wchar_t** argv, const wchar_t* host_path,
                                                   const wchar_t* dotnet_root, const wchar_t* app_path);

#define CORION_CEF_API_VERSION 15600

static int RunChromium(HINSTANCE instance)
{
    // libcef.dll's own Windows dependencies need System32, so both folders are allowed.
    HMODULE cef = LoadLibraryExW(L"libcef.dll", NULL, LOAD_LIBRARY_SEARCH_APPLICATION_DIR | LOAD_LIBRARY_SEARCH_SYSTEM32);
    if (!cef) return 1;
    cef_api_hash_fn api_hash = (cef_api_hash_fn)GetProcAddress(cef, "cef_api_hash");
    cef_execute_process_fn execute = (cef_execute_process_fn)GetProcAddress(cef, "cef_execute_process");
    if (!api_hash || !execute) return 2;
    // Configures the API version for this process; must come before any other CEF call.
    api_hash(CORION_CEF_API_VERSION, 0);
    cef_main_args_t args = { instance };
    return execute(&args, NULL, NULL);
}

// Page process: run CefSharp.BrowserSubprocess.dll on .NET, as CefSharp.BrowserSubprocess.exe would.
static int RunCefSharpRenderer(int argc, const wchar_t** argv)
{
    wchar_t folder[MAX_PATH], app[MAX_PATH], host[MAX_PATH], fxr[MAX_PATH], root[MAX_PATH];
    DWORD n = GetModuleFileNameW(NULL, folder, MAX_PATH);
    if (n == 0 || n >= MAX_PATH) return 10;
    wchar_t* slash = wcsrchr(folder, L'\\'); if (!slash) return 10; *slash = 0;
    if (swprintf(app, MAX_PATH, L"%s\\CefSharp.BrowserSubprocess.dll", folder) < 0) return 10;
    if (swprintf(host, MAX_PATH, L"%s\\CefSharp.BrowserSubprocess.exe", folder) < 0) return 10;
    // Same .NET lookup rules as any framework-dependent app (DOTNET_ROOT, then the installed runtime).
    struct get_hostfxr_parameters params = { sizeof(params), app, NULL };
    size_t size = MAX_PATH;
    if (get_hostfxr_path(fxr, &size, &params) != 0) return 11;
    HMODULE hostfxr = LoadLibraryExW(fxr, NULL, LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_SYSTEM32);
    if (!hostfxr) return 12;
    hostfxr_main_startupinfo_fn run = (hostfxr_main_startupinfo_fn)GetProcAddress(hostfxr, "hostfxr_main_startupinfo");
    if (!run) return 13;
    // hostfxr lives in <root>\host\fxr\<version>\hostfxr.dll.
    wcscpy_s(root, MAX_PATH, fxr);
    for (int up = 0; up < 4; up++) { wchar_t* cut = wcsrchr(root, L'\\'); if (!cut) return 14; *cut = 0; }
    return run(argc, argv, host, root, app);
}

int APIENTRY wWinMain(HINSTANCE instance, HINSTANCE previous, LPWSTR command_line, int show)
{
    (void)previous; (void)command_line; (void)show;
    // DLLs come only from this exe's folder and System32 (no current-directory or PATH search).
    SetDefaultDllDirectories(LOAD_LIBRARY_SEARCH_APPLICATION_DIR | LOAD_LIBRARY_SEARCH_SYSTEM32);
    int argc = 0;
    const wchar_t** argv = (const wchar_t**)CommandLineToArgvW(GetCommandLineW(), &argc);
    for (int i = 1; argv && i < argc; i++)
        if (wcscmp(argv[i], L"--type=renderer") == 0)
        {
            // CORION_HELPER_RENDERER=native (set by Corion, inherited): page processes run without .NET too;
            // PostMessage and script results go over DevTools instead (NativeRenderer.cs, 27 Nov 2026).
            wchar_t mode[16];
            DWORD got = GetEnvironmentVariableW(L"CORION_HELPER_RENDERER", mode, 16);
            if (got > 0 && got < 16 && wcscmp(mode, L"native") == 0) break;
            return RunCefSharpRenderer(argc, argv);
        }
    return RunChromium(instance);
}
