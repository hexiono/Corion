using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using CefSharp;
using CefSharp.Wpf.HwndHost;

namespace Corion.Shell;

/// <summary>Distinguishes an unused view from native creation still in flight.</summary>
internal sealed class TabWebBrowser : ChromiumWebBrowser
{
    internal TabWebBrowser()
    {
        // CefSharp's IsVisibleChanged handler shrinks a hidden view to 0x0.
        // Workspace tabs stay in WPF layout; hide their retained native host
        // instead, so switching never discards the Chromium viewport/surface.
        IsVisibleChanged += (_, _) => ApplyWorkspaceVisibility();
        IsBrowserInitializedChanged += (_, _) => { ApplyWorkspaceVisibility(); if (IsBrowserInitialized) PinNativeView(null, false); };
    }

    internal bool IsWorkspacePresented { get; private set; } = true;

    /// <summary>Set when the page is frozen; cleared once ReshowNativeView has run for it.</summary>
    private bool reshowWhenPresented;

    internal void SetWorkspacePresented(bool presented)
    {
        IsWorkspacePresented = presented;
        // A tab frozen in the background (MainWindow.TabFreeze) came back blank: Chromium never drew it again until its
        // window was hidden and shown. The covered-window thaw already does that; do the same here. A tab woken while
        // hidden (AI Hunting reads a frozen tab) is no longer frozen when it is shown, so it is reshown then.
        if (presented && IsFrozen) SetFrozen(false, ReshowNativeView);
        else if (presented && reshowWhenPresented) Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(ReshowNativeView));
        ApplyWorkspaceVisibility();
    }

    /// <summary>5.0-Chromium lean (phase 5): a frozen page keeps its state but runs no scripts or timers.</summary>
    internal bool IsFrozen { get; private set; }

    /// <param name="afterwards">Runs on the UI thread once Chromium has applied the new state.</param>
    internal void SetFrozen(bool frozen, Action? afterwards = null)
    {
        if (IsFrozen == frozen || IsDisposed || !IsBrowserInitialized) return;
        if (Environment.GetEnvironmentVariable("CORION_COVER_TRACE") == "1")
            System.IO.File.AppendAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "corion-cover-trace.txt"), $"{DateTime.Now:HH:mm:ss.fff} SetFrozen({frozen}) by {new StackTrace(1, false).GetFrame(0)?.GetMethod()?.Name}\n");
        try
        {
            var native = GetBrowser();
            if (native is null || !native.IsValid) return;
            // Through a DevTools client, not message id 0 (see MainWindow.RequestMemoryPurge).
            _ = SendLifecycleStateAsync(native, frozen, afterwards is null ? null : () => Dispatcher.BeginInvoke(afterwards));
            IsFrozen = frozen;
            if (frozen) reshowWhenPresented = true;
        }
        catch (Exception error) when (error is ObjectDisposedException or InvalidOperationException) { IsFrozen = false; }
    }

    private static async Task SendLifecycleStateAsync(IBrowser native, bool frozen, Action? applied)
    {
        try
        {
            using var client = native.GetDevToolsClient();
            await client.Page.SetWebLifecycleStateAsync(frozen
                ? CefSharp.DevTools.Page.SetWebLifecycleStateState.Frozen
                : CefSharp.DevTools.Page.SetWebLifecycleStateState.Active).WaitAsync(TimeSpan.FromSeconds(5));
            applied?.Invoke();
        }
        catch (Exception) { /* a closed tab or failed send leaves the page as it was */ }
    }

    /// <summary>
    /// A page frozen while its window was fully covered stayed blank after it was woken (30 Nov 2026): Chromium never
    /// drew it again, even after a reload or a resize, until its own window was hidden and shown. Do exactly that,
    /// for a view that is on screen. SW_SHOWNA keeps the keyboard focus where it is.
    /// </summary>
    internal void ReshowNativeView()
    {
        if (IsDisposed || Handle == IntPtr.Zero || !IsWorkspacePresented || !IsVisible) return;
        var chromium = GetWindow(Handle, 5 /* GW_CHILD */);
        if (chromium == IntPtr.Zero || !IsWindowVisible(chromium)) return;
        reshowWhenPresented = false;
        ShowWindow(chromium, 0 /* SW_HIDE */);
        ShowWindow(chromium, 8 /* SW_SHOWNA */);
    }

    /// <summary>Puts Chromium's own window back over its place (see MainWindow.PageFullscreen.cs). Does nothing if it is right.</summary>
    internal void FitNativeView()
    {
        if (IsDisposed || Handle == IntPtr.Zero) return;
        var chromium = GetWindow(Handle, 5 /* GW_CHILD */);
        if (chromium == IntPtr.Zero || !GetWindowRect(Handle, out var place) || !GetWindowRect(chromium, out var page)) return;
        if (place.Right - place.Left <= 1 || place.Bottom - place.Top <= 1 || place.Equals(page)) return;
        SetWindowPos(chromium, IntPtr.Zero, 0, 0, place.Right - place.Left, place.Bottom - place.Top, 0x0004 | 0x0010 /* no z-order, no activate */);
    }

    // Page full screen (MainWindow.PageFullscreen.cs), 6 Dec 2026. Chromium sizes its own window to the monitor the moment
    // a video asks for full screen, while it is still at its place inside the normal window. The video then showed cut off
    // under the toolbar, then shifted with a black band, for up to a second (each correction made Chromium draw at yet
    // another size). While pinned, every move or resize of Chromium's window is turned into "fill the host", so Chromium
    // only ever draws at the size Corion gives it. Chromium resizes its window before it reports full screen, so the
    // window procedure is replaced when the browser is created, and a resize to exactly the monitor's size is held in
    // place even before the report arrives. Its window runs on Chromium's thread, so this replaces its window procedure
    // (SetWindowSubclass only works on the calling thread's windows); it is put back when the window is destroyed.
    private sealed class PinnedView(IntPtr host)
    {
        internal readonly IntPtr Host = host;
        internal IntPtr Original;
        internal volatile bool Active;
    }

    private delegate IntPtr WindowProcedure(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
    private static readonly WindowProcedure PinnedProcedure = PinnedWindowProcedure;
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<IntPtr, PinnedView> pinnedViews = new();
    private IntPtr nativeHost;

    /// <summary>Any thread. Chromium's window keeps filling its host until unpinned. Unpinning also hooks a new view.</summary>
    internal void PinNativeView(IBrowser? browser, bool pin)
    {
        try
        {
            var host = nativeHost;
            var chromium = browser is { IsDisposed: false } ? browser.GetHost().GetWindowHandle() : host == IntPtr.Zero ? IntPtr.Zero : GetWindow(host, 5 /* GW_CHILD */);
            if (host == IntPtr.Zero || chromium == IntPtr.Zero || GetParent(chromium) != host) return;
            if (!pinnedViews.TryGetValue(chromium, out var view))
            {
                view = new PinnedView(host) { Original = GetWindowLongPtr(chromium, -4 /* GWLP_WNDPROC */) };
                if (view.Original == IntPtr.Zero || !pinnedViews.TryAdd(chromium, view)) return;
                var previous = SetWindowLongPtr(chromium, -4, Marshal.GetFunctionPointerForDelegate(PinnedProcedure));
                if (previous == IntPtr.Zero) { pinnedViews.TryRemove(chromium, out _); return; }
                view.Original = previous;
            }
            view.Active = pin;
            if (pin && GetClientRect(host, out var place) && place.Right > 1 && place.Bottom > 1)
                SetWindowPos(chromium, IntPtr.Zero, 0, 0, place.Right, place.Bottom, 0x0004 | 0x0010 /* no z-order, no activate */);
        }
        catch (Exception error) when (error is ObjectDisposedException or InvalidOperationException) { }
    }

    private static IntPtr PinnedWindowProcedure(IntPtr window, uint message, IntPtr wParam, IntPtr lParam)
    {
        if (!pinnedViews.TryGetValue(window, out var view)) return DefWindowProc(window, message, wParam, lParam);
        var original = view.Original;
        if (message == 0x0082 /* WM_NCDESTROY */)
        {
            SetWindowLongPtr(window, -4, original);
            pinnedViews.TryRemove(window, out _);
            return CallWindowProc(original, window, message, wParam, lParam);
        }
        var result = CallWindowProc(original, window, message, wParam, lParam);
        // After Chromium's own handling, so its answer can't undo the correction.
        if (message == 0x0046 /* WM_WINDOWPOSCHANGING */ && lParam != IntPtr.Zero &&
            GetClientRect(view.Host, out var place) && place.Right > 1 && place.Bottom > 1)
        {
            var position = Marshal.PtrToStructure<WindowPosition>(lParam);
            var sizing = (position.Flags & 0x0001 /* SWP_NOSIZE */) == 0;
            if (view.Active || (sizing && (position.Width != place.Right || position.Height != place.Bottom) &&
                IsWindowVisible(view.Host) && IsMonitorSize(view.Host, position.Width, position.Height)))
            {
                if ((position.Flags & 0x0002 /* SWP_NOMOVE */) == 0) { position.X = 0; position.Y = 0; }
                if (sizing) { position.Width = place.Right; position.Height = place.Bottom; }
                Marshal.StructureToPtr(position, lParam, false);
            }
        }
        return result;
    }

    private static bool IsMonitorSize(IntPtr window, int width, int height)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        return GetMonitorInfo(MonitorFromWindow(window, 2 /* MONITOR_DEFAULTTONEAREST */), ref info) &&
            info.Monitor.Right - info.Monitor.Left == width && info.Monitor.Bottom - info.Monitor.Top == height;
    }

    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { internal int Size; internal NativeRect Monitor, Work; internal uint Flags; }
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] private static extern IntPtr GetParent(IntPtr window);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetClientRect(IntPtr window, out NativeRect rect);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr window, int index, IntPtr value);
    [DllImport("user32.dll", EntryPoint = "CallWindowProcW")] private static extern IntPtr CallWindowProc(IntPtr previous, IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", EntryPoint = "DefWindowProcW")] private static extern IntPtr DefWindowProc(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)] private record struct NativeRect(int Left, int Top, int Right, int Bottom);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetWindowRect(IntPtr window, out NativeRect rect);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr window, uint command);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr window);

    protected override void OnWindowPositionChanged(Rect bounds)
    {
        base.OnWindowPositionChanged(bounds);
        // HwndHost may show its HWND while applying a new layout rectangle.
        ApplyWorkspaceVisibility();
        // CefSharp sizes Chromium's window by truncating the scaled size, so at 125% it can come out one pixel short of its host.
        // The host then shows a 1px line of Windows grey (#F0F0F0) at the page's right and bottom edge, seen beside Tabs right.
        FitNativeView();
    }

    protected override IntPtr WndProc(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == 0x0046 /* WM_WINDOWPOSCHANGING */ && !IsWorkspacePresented && lParam != IntPtr.Zero)
        {
            var position = Marshal.PtrToStructure<WindowPosition>(lParam);
            if ((position.Flags & 0x0040 /* SWP_SHOWWINDOW */) != 0)
            {
                // WPF can show an HwndHost after its position override returns.
                // Reject that native show while retaining its layout rectangle.
                position.Flags = (position.Flags & ~0x0040u) | 0x0080u /* SWP_HIDEWINDOW */;
                Marshal.StructureToPtr(position, lParam, false);
            }
        }
        return base.WndProc(hwnd, message, wParam, lParam, ref handled);
    }

    private void ApplyWorkspaceVisibility()
    {
        if (IsDisposed || Handle == IntPtr.Zero) return;
        var show = IsWorkspacePresented && IsVisible;
        if (!show) ShowWindow(Handle, 0 /* SW_HIDE */);
        if (show) ShowWindow(Handle, 8 /* SW_SHOWNA */);
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr window, int command);

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowPosition
    {
        internal IntPtr Window, InsertAfter;
        internal int X, Y, Width, Height;
        internal uint Flags;
    }

    private readonly long startupTimestamp = Stopwatch.GetTimestamp();
    private bool presentationReadyRecorded;
    private long nativeNavigationVersion;
    internal long NativeNavigationVersion => System.Threading.Interlocked.Read(ref nativeNavigationVersion);
    internal void RecordNavigationStarting() => System.Threading.Interlocked.Increment(ref nativeNavigationVersion);
    internal bool SupportsExtensions { get; init; }
    internal Func<string, Task>? PrepareShieldDocument { get; set; }
    internal bool NativeCreationRequested { get; private set; }
    /// <summary>The web address Chromium got at creation; the first Navigate() doesn't load it again.</summary>
    internal string? CreationAddress { get; set; }
    internal async Task WaitForNativeCreationAsync(CancellationToken cancellationToken)
    {
        Dispatcher.VerifyAccess();
        if (!NativeCreationRequested || IsBrowserInitialized) return;
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        EventHandler initialized = (_, _) => { if (IsBrowserInitialized) ready.TrySetResult(); };
        IsBrowserInitializedChanged += initialized;
        try
        {
            if (IsBrowserInitialized) ready.TrySetResult();
            await ready.Task.WaitAsync(cancellationToken);
        }
        finally { IsBrowserInitializedChanged -= initialized; }
    }
    internal TabPresentationState Presentation { get; } = new();

    internal void RecordStartupPhase(string phase, bool ready)
    {
        StartupTrace.Mark("tab: " + phase);
        // Local timings contain no URLs, queries, page titles or session IDs.
        CrashLog.Write("Tab startup timing", details:
            $"phase={phase}; elapsedMs={Stopwatch.GetElapsedTime(startupTimestamp).TotalMilliseconds:F0}; ready={ready}");
    }

    internal void RecordPresentationReady()
    {
        if (presentationReadyRecorded) return;
        presentationReadyRecorded = true;
        RecordStartupPhase("presentation-ready", ready: true);
    }

    protected override IWindowInfo CreateBrowserWindowInfo(IntPtr handle)
    {
        var info = base.CreateBrowserWindowInfo(handle);
        // CEF's Windows child Chrome view keeps its native toolbar hidden.
        // Private contexts retain the previous Alloy hosting path.
        info.RuntimeStyle = SupportsExtensions ? CefRuntimeStyle.Chrome : CefRuntimeStyle.Alloy;
        return info;
    }

    protected override HandleRef BuildWindowCore(HandleRef hwndParent)
    {
        // Loaded/IsBrowserInitialized are too late to detect asynchronous creation.
        NativeCreationRequested = true;
        StartupTrace.Mark("tab: BuildWindowCore");
        var built = base.BuildWindowCore(hwndParent);
        nativeHost = built.Handle;
        StartupTrace.Mark("tab: BuildWindowCore done");
        return built;
    }
}
