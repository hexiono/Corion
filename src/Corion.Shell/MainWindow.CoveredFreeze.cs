using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Corion.Shell;

// Covered-window freeze (27 Nov 2026). Chrome stops drawing and throttles pages whose window is minimized or
// completely covered by other windows; Corion's embedded Chromium never learns that, so a covered Corion kept a
// page like Reddit running at ~2% CPU (Chrome: ~0.1%). Now, once this window has been minimized or fully covered
// for a few seconds, the shown tab(s) are frozen with the same lifecycle freeze background tabs already use
// (state kept, no scripts or timers), and they resume the moment any part of the window is visible again.
// The same tabs are skipped as for background freezing: media/audio, downloads, pinned, Keep Awake, private,
// floating video, loading. CORION_COVERED_FREEZE=off disables it.
public partial class MainWindow
{
    private static readonly TimeSpan CoveredFreezeAfter = TimeSpan.FromSeconds(5);
    private static readonly bool CoveredFreezeEnabled =
        !string.Equals(Environment.GetEnvironmentVariable("CORION_COVERED_FREEZE"), "off", StringComparison.OrdinalIgnoreCase);
    private DispatcherTimer? coveredTimer;
    private DateTime? coveredSince;
    private readonly List<TabWebBrowser> coveredFrozen = [];

    private void StartCoveredFreeze()
    {
        if (!CoveredFreezeEnabled || coveredTimer is not null) return;
        // Event-driven (27 Nov 2026): checked when Windows reports a foreground change, a move/resize or a
        // minimize/restore (InputWatch), plus one follow-up when the freeze delay ends. A slow 30 s check stays
        // as a fallback for windows that appear on top without any of those. Before: a check every second.
        coveredTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromSeconds(30) };
        coveredTimer.Tick += (_, _) => CheckCoveredAndPlan();
        coveredTimer.Start();
        coveredFollowUp = new DispatcherTimer(DispatcherPriority.Background, Dispatcher);
        coveredFollowUp.Tick += (_, _) => { coveredFollowUp.Stop(); CheckCoveredAndPlan(); };
        // Bursts of window events (a window opening fires several) cost one check.
        Action changed = () =>
        {
            if (Interlocked.Exchange(ref coveredCheckQueued, 1) == 0)
                Dispatcher.BeginInvoke(DispatcherPriority.Background, () => { Interlocked.Exchange(ref coveredCheckQueued, 0); CheckCoveredAndPlan(); });
        };
        Action<IntPtr> foreground = _ => changed();
        InputWatch.WindowsChanged += changed;
        InputWatch.ForegroundChanged += foreground;
        InputWatch.Start();
        // Thaw at once when the window comes back.
        Activated += (_, _) => ThawCovered();
        StateChanged += (_, _) => CheckCoveredAndPlan();
        Closed += (_, _) => { coveredTimer?.Stop(); coveredFollowUp?.Stop(); InputWatch.WindowsChanged -= changed; InputWatch.ForegroundChanged -= foreground; };
    }

    private static readonly bool CoverTrace = Environment.GetEnvironmentVariable("CORION_COVER_TRACE") == "1";
    private DispatcherTimer? coveredFollowUp;
    private int coveredCheckQueued;

    private void CheckCoveredAndPlan()
    {
        CheckCovered();
        if (closed || coveredFollowUp is null) return;
        // Covered but not frozen yet: look again when the delay is over (or a little later if a tab was loading).
        if (coveredSince is { } since && coveredFrozen.Count == 0)
        {
            var left = CoveredFreezeAfter - (DateTime.UtcNow - since);
            coveredFollowUp.Interval = left > TimeSpan.Zero ? left + TimeSpan.FromMilliseconds(200) : TimeSpan.FromSeconds(5);
            coveredFollowUp.Stop(); coveredFollowUp.Start();
        }
        else coveredFollowUp.Stop();
    }

    private void CheckCovered()
    {
        if (closed) return;
        // Minimized: Chromium already treats the page as hidden and pauses it. Freezing it on top of that left the
        // page blank after a restore (29 Nov 2026, seen in a screen recording): Chromium kept it "hidden" once it ran again. So a
        // minimized window is never frozen, and a page frozen while covered is woken before the window goes down.
        if (WindowState == System.Windows.WindowState.Minimized) { coveredSince = null; ThawCovered(); return; }
        bool covered;
        try { covered = IsFullyCovered(new WindowInteropHelper(this).Handle); }
        catch (Exception) { covered = false; }
        if (CoverTrace) System.IO.File.AppendAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "corion-cover-trace.txt"), $"{DateTime.Now:HH:mm:ss.fff} check covered={covered} state={WindowState} frozen={coveredFrozen.Count} since={coveredSince:HH:mm:ss}\n");
        if (!covered) { coveredSince = null; ThawCovered(); return; }
        coveredSince ??= DateTime.UtcNow;
        if (DateTime.UtcNow - coveredSince < CoveredFreezeAfter || clearingBrowsingData) return;
        foreach (var tab in tabs.ToArray())
        {
            if (tab.Browser is not TabWebBrowser view || view.IsFrozen || !view.IsBrowserInitialized || view.IsDisposed || view.IsLoading) continue;
            if (!(tab == activeTab || IsSplitTab(tab) && IsTabPresented(tab))) continue; // background tabs: TabFreeze
            if (tab.IsDormant || tab.BrowserClosing || tab.IsBurning || tab.IsTransferring || tab.IsPinned || tab.KeepAwake ||
                tab.IsFloatingMedia || tab.IsPrivate || tab.IsAudioPlaying || tab.Activity is null || tab.Activity.HasActiveDownloads ||
                tab.Activity.HasAudioOrMediaActivity) continue;
            view.SetFrozen(true);
            coveredFrozen.Add(view);
        }
    }

    private void ThawCovered()
    {
        if (coveredFrozen.Count == 0) return;
        // Woken pages stayed blank until Chromium's own window was hidden and shown (see TabWebBrowser.ReshowNativeView),
        // so do that once Chromium has the page active again.
        foreach (var view in coveredFrozen) if (!view.IsDisposed && view.IsFrozen) view.SetFrozen(false, view.ReshowNativeView);
        coveredFrozen.Clear();
    }

    /// <summary>True when every pixel of the window is under other (opaque, visible, uncloaked) windows above it.</summary>
    private static bool IsFullyCovered(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !IsWindowVisible(hwnd) || !GetWindowRect(hwnd, out var own)) return false;
        var remaining = CreateRectRgn(own.Left, own.Top, own.Right, own.Bottom);
        var piece = CreateRectRgn(0, 0, 0, 0);
        try
        {
            for (var above = GetWindow(hwnd, GwHwndPrev); above != IntPtr.Zero; above = GetWindow(above, GwHwndPrev))
            {
                if (!IsWindowVisible(above) || IsIconic(above)) continue;
                var exStyle = GetWindowLongPtr(above, GwlExStyle).ToInt64();
                // Layered or click-through windows may be see-through (overlays, the launch picture): not covering.
                if ((exStyle & (WsExLayered | WsExTransparent)) != 0) continue;
                if (DwmGetWindowAttribute(above, DwmwaCloaked, out var cloaked, sizeof(int)) == 0 && cloaked != 0) continue;
                if (!GetWindowRect(above, out var r) || r.Right <= r.Left || r.Bottom <= r.Top) continue;
                SetRectRgn(piece, r.Left, r.Top, r.Right, r.Bottom);
                if (CombineRgn(remaining, remaining, piece, RgnDiff) == NullRegion) return true;
            }
            return false;
        }
        finally { DeleteObject(piece); DeleteObject(remaining); }
    }

    [StructLayout(LayoutKind.Sequential)] private struct CoverRect { public int Left, Top, Right, Bottom; }
    private const uint GwHwndPrev = 3;
    private const int GwlExStyle = -20, DwmwaCloaked = 14, RgnDiff = 4, NullRegion = 1;
    private const long WsExLayered = 0x00080000, WsExTransparent = 0x00000020;
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, uint command);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out CoverRect rect);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateRectRgn(int left, int top, int right, int bottom);
    [DllImport("gdi32.dll")] private static extern bool SetRectRgn(IntPtr region, int left, int top, int right, int bottom);
    [DllImport("gdi32.dll")] private static extern int CombineRgn(IntPtr destination, IntPtr a, IntPtr b, int mode);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr handle);
}
