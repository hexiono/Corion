using System.Windows;
using System.Windows.Interop;
using System.Windows.Shell;

namespace Corion.Shell;

public partial class MainWindow
{
    private readonly WindowChrome normalChrome;
    private NativeWindowBounds.WindowPlacement savedPlacement;
    private WindowStyle savedWindowStyle;
    private ResizeMode savedResizeMode;
    private volatile bool isFullscreen;
    private volatile bool closed;
    private bool windowStateChanging;

    private void ChangeFullscreen(bool toggle)
    {
        if (closed || windowStateChanging || (!toggle && !isFullscreen)) return;
        // A video's own full screen ends with the window's (Escape, F11, opening another tab).
        if (EndPageFullscreen(tellPage: true)) return;
        windowStateChanging = true;
        try { ApplyFullscreenChange(); }
        finally { windowStateChanging = false; }
        // Remember the outcome (also when something like opening Downloads leaves fullscreen), so the
        // next launch matches how the browser was last left. Private windows never persist anything.
        if (!IsPrivateWindow) WindowStateStore.SaveFullscreen(isFullscreen);
    }

    /// <summary>
    /// Called once for the first normal window at launch: reopens fullscreen if the browser was left that way.
    /// Never changes the saved choice, and never applies to private windows.
    /// </summary>
    internal void RestoreRememberedFullscreen()
    {
        if (closed || isFullscreen || IsPrivateWindow || !WindowStateStore.LoadFullscreen()) return;
        windowStateChanging = true;
        try { ApplyFullscreenChange(); }
        catch (Exception error) { CrashLog.Write("Remembered fullscreen could not be applied", error); }
        finally { windowStateChanging = false; }
    }

    private void ApplyFullscreenChange()
    {
        var handle = new WindowInteropHelper(this).Handle;
        // Windows plays its restore/maximize animation for the in-between states (maximized -> normal -> monitor
        // and back), which looked broken next to Brave: the old picture zoomed, the desktop showed at the edges.
        // Browsers switch in one step, so the animations are off until the switch has been drawn.
        SuppressWindowAnimations(handle);
        if (isFullscreen)
        {
            RestoreShell(handle);
            return;
        }

        CloseAllPopups();
        CloseInspector();
        CloseWebsitePanel();
        CloseFind(false);
        // Keep native placement: this includes a maximized window's restore rectangle.
        savedPlacement = NativeWindowBounds.CapturePlacement(handle);
        var monitorBounds = NativeWindowBounds.GetMonitorBounds(handle);
        savedWindowStyle = WindowStyle;
        savedResizeMode = ResizeMode;
        isFullscreen = true;
        framelessRevealed = false;
        ApplyVerticalSidebarVisibility();
        RefreshWorkspaceViews();
        RefreshBookmarksBar();
        UpdateSidePeekWatch();
        try
        {
            WindowChrome.SetWindowChrome(this, null);
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            ShellFrame.BorderThickness = new Thickness(0);
            // Maximized: one step to the monitor (WindowState = Normal first drew the small window for a frame).
            if (WindowState == WindowState.Maximized) NativeWindowBounds.UnmaximizeOnto(handle, monitorBounds);
            else if (WindowState != WindowState.Normal) WindowState = WindowState.Normal;
            // Monitor coordinates are physical pixels; rcMonitor includes the taskbar area.
            NativeWindowBounds.FillMonitor(handle, monitorBounds);
            // Size the page to the new window now, not on the next layout pass (it showed at its old size first).
            UpdateLayout();
            SetWindowsFrameEdge(handle, fullscreen: true); // after the move: during it, it undid the switch
        }
        catch
        {
            RestoreShell(handle);
            throw;
        }
    }

    private void RestoreShell(nint handle)
    {
        isFullscreen = false;
        // Rows, tab strip and toolbar come back in the chosen layout (classic, dynamic, compact, vertical, frameless).
        // Leaving a video's full screen (6 Dec 2026): rows before the window's place. Placed first, the page had already
        // moved down while WPF (drawing in software) still had to draw the rows: a grey, then black, band for ~0.5 s.
        ApplyBrowserLayout(force: true);
        ApplyVerticalSidebarVisibility();
        RefreshWorkspaceViews();
        RefreshBookmarksBar();
        UpdateSidePeekWatch();
        UpdateLayout();
        // Again right before the move: without it, Windows' own blue title bar showed over the rows for ~0.2 s.
        SuppressWindowAnimations(handle);
        // Position first, then the frame: restoring the style first made WPF size the window to its old
        // restored size for a frame before it maximized again (looked broken when leaving F11).
        NativeWindowBounds.RestorePlacement(handle, savedPlacement);
        // Corion's frame before the window style: style first drew Windows' own title bar for ~4 frames.
        WindowChrome.SetWindowChrome(this, normalChrome);
        WindowStyle = savedWindowStyle;
        ResizeMode = savedResizeMode;
        ShellFrame.BorderThickness = new Thickness(1);
        UpdateLayout(); // page sized to the restored window at once
        SetWindowsFrameEdge(handle, fullscreen: false);
    }

    private void SuppressWindowAnimations(nint handle)
    {
        if (handle == 0) return;
        var off = 1;
        if (DwmSetWindowAttribute(handle, DwmwaTransitionsForceDisabled, ref off, sizeof(int)) != 0) return;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ContextIdle, () =>
        {
            var on = 0;
            if (!closed) DwmSetWindowAttribute(handle, DwmwaTransitionsForceDisabled, ref on, sizeof(int));
        });
    }

    private const int DwmwaTransitionsForceDisabled = 3;

    // Windows 11 kept drawing the rounded window corners and their 1 px grey border over the top row in F11
    // (Corion asks for rounded corners at start). Full screen: square, no border. Leaving: back to rounded, default border.
    private static void SetWindowsFrameEdge(nint handle, bool fullscreen)
    {
        if (handle == 0) return;
        var corners = fullscreen ? 1 /* DWMWCP_DONOTROUND */ : 2 /* DWMWCP_ROUND */;
        var border = fullscreen ? unchecked((int)0xFFFFFFFE) /* DWMWA_COLOR_NONE */ : unchecked((int)0xFFFFFFFF) /* DWMWA_COLOR_DEFAULT */;
        try
        {
            DwmSetWindowAttribute(handle, 33 /* DWMWA_WINDOW_CORNER_PREFERENCE */, ref corners, sizeof(int));
            DwmSetWindowAttribute(handle, 34 /* DWMWA_BORDER_COLOR */, ref border, sizeof(int));
        }
        catch (Exception error) { CrashLog.Write("Fullscreen window edge", error); }
    }

    private void MinimizeWindow(object sender, RoutedEventArgs e)
    {
        if (closed || windowStateChanging) return;
        SystemCommands.MinimizeWindow(this);
    }

    private void ToggleMaximizeWindow(object sender, RoutedEventArgs e)
    {
        if (closed || windowStateChanging) return;
        // The toolbar shows in F11 now; there the maximize button leaves full screen.
        if (isFullscreen) { ChangeFullscreen(false); return; }
        windowStateChanging = true;
        try
        {
            CloseAllPopups();
            if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
            else SystemCommands.MaximizeWindow(this);
        }
        finally { windowStateChanging = false; }
    }

    private void CloseWindow(object sender, RoutedEventArgs e) => SystemCommands.CloseWindow(this);

    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);
        if (closed || MaximizeButton is null) return;
        CloseAllPopups();
        var maximized = WindowState == WindowState.Maximized;
        MaximizeButton.Content = maximized ? "\uE923" : "\uE922";
        MaximizeButton.ToolTip = maximized ? "Restore" : "Maximize";
        System.Windows.Automation.AutomationProperties.SetName(MaximizeButton, maximized ? "Restore" : "Maximize");
    }
}
