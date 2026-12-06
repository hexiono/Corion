using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Interop;
using CefSharp;
using CefSharp.Wpf.HwndHost;

namespace Corion.Shell;

public partial class MainWindow
{
    private Border? inspectorSurface;
    private InspectorNativeHost? inspectorNativeHost;
    private BrowserTab? inspectorTab;
    private ChromiumWebBrowser? inspectorBrowser;
    private bool inspectorDevToolsRequested;
    private void InitializeInspector()
    {
        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition());
        var header = new DockPanel { Margin = new Thickness(8, 5, 8, 5) };
        var close = ToolsButton("×", (_, _) => CloseInspector());
        close.ToolTip = "Close inspector";
        AutomationProperties.SetName(close, "Close inspector");
        DockPanel.SetDock(close, Dock.Right); header.Children.Add(close);
        var label = new TextBlock { Text = "Chromium inspector", VerticalAlignment = VerticalAlignment.Center };
        label.SetResourceReference(TextBlock.ForegroundProperty, "ChromeText"); header.Children.Add(label);
        layout.Children.Add(header);
        inspectorNativeHost = new InspectorNativeHost(RetireInspectorBrowser);
        inspectorNativeHost.Loaded += (_, _) => ShowEmbeddedDevTools();
        Grid.SetRow(inspectorNativeHost, 1); layout.Children.Add(inspectorNativeHost);
        inspectorSurface = new Border { Child = layout, BorderThickness = new Thickness(0, 0, 1, 0), Visibility = Visibility.Collapsed };
        inspectorSurface.SetResourceReference(Border.BackgroundProperty, "ChromePanel");
        inspectorSurface.SetResourceReference(Border.BorderBrushProperty, "ChromeDivider");
        Grid.SetColumn(inspectorSurface, 0); BrowserToolsGrid.Children.Add(inspectorSurface);
    }
    private void OpenInspector(BrowserTab tab)
    {
        if (!Dispatcher.CheckAccess()) { QueueUi(() => OpenInspector(tab)); return; }
        if (closed || clearingBrowsingData || !CanUseWorkspaceTab(tab) || tab.IsDormant || !tab.Browser.IsBrowserInitialized) return;
        if (inspectorTab == tab && inspectorDevToolsRequested) return;
        if (isFullscreen) ChangeFullscreen(false);
        if (!ReserveSideToolSpace(true)) return;
        CloseInspector(); SelectTab(tab);
        inspectorTab = tab;
        inspectorBrowser = tab.Browser;
        if (inspectorSurface is null) return;
        inspectorSurface.Visibility = Visibility.Visible;
        BrowserToolsGrid.ColumnDefinitions[0].Width = new GridLength(360);
        RefreshSideToolWidths();
        inspectorNativeHost?.UpdateLayout();
        ShowEmbeddedDevTools();
    }
    private void ShowEmbeddedDevTools()
    {
        if (inspectorDevToolsRequested || inspectorTab is not { } tab || inspectorBrowser is not { } browser ||
            tab.Browser != browser || inspectorNativeHost is not { NativeHandle: var parent } || parent == IntPtr.Zero ||
            browser.IsDisposed || !browser.IsBrowserInitialized) return;
        try
        {
            using var info = new WindowInfo();
            var scale = System.Windows.Media.VisualTreeHelper.GetDpi(inspectorNativeHost);
            info.SetAsChild(parent, 0, 0, Math.Max(1, (int)(inspectorNativeHost.ActualWidth * scale.DpiScaleX)),
                Math.Max(1, (int)(inspectorNativeHost.ActualHeight * scale.DpiScaleY)));
            inspectorDevToolsRequested = true;
            browser.ShowDevTools(info);
        }
        catch (Exception error)
        { CloseInspector(); CorionMessageBox.Show(this, "The inspector could not be opened. " + error.Message, "Chromium inspector"); }
    }
    private void CloseInspectorForTab(BrowserTab? tab)
    { if (tab is not null && inspectorTab == tab) CloseInspector(); }
    private void RetireInspectorBrowser()
    {
        var browser = inspectorBrowser; inspectorBrowser = null; inspectorTab = null; inspectorDevToolsRequested = false;
        // Close the genuine DevTools child before Chromium's source browser or
        // WPF's native parent can be disposed. Keep the parent HWND retained.
        if (browser is not null && !browser.IsDisposed && browser.IsBrowserInitialized)
            try { browser.CloseDevTools(); }
            catch (Exception error) { System.Diagnostics.Trace.TraceWarning("Inspector closure skipped: {0}", error.Message); }
    }
    private void CloseInspector()
    {
        RetireInspectorBrowser();
        if (inspectorSurface is not null) inspectorSurface.Visibility = Visibility.Collapsed;
        if (BrowserToolsGrid.ColumnDefinitions.Count > 0) BrowserToolsGrid.ColumnDefinitions[0].Width = new GridLength(0);
    }
}

/// <summary>Dedicated native parent for CEF DevTools; never hosts a tab browser.</summary>
internal sealed class InspectorNativeHost(Action beforeDestroy) : HwndHost
{
    internal IntPtr NativeHandle { get; private set; }
    protected override HandleRef BuildWindowCore(HandleRef hwndParent)
    {
        NativeHandle = CreateWindowEx(0, "static", string.Empty, 0x40000000 | 0x10000000 | 0x02000000 | 0x04000000,
            0, 0, Math.Max(1, (int)ActualWidth), Math.Max(1, (int)ActualHeight), hwndParent.Handle,
            IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        if (NativeHandle == IntPtr.Zero) throw new InvalidOperationException("The native inspector parent could not be created.");
        return new HandleRef(this, NativeHandle);
    }
    protected override void DestroyWindowCore(HandleRef hwnd)
    {
        // Source teardown may destroy this host. Retire only the native tools
        // here; mutating WPF layout during HwndHost destruction can recurse.
        try { beforeDestroy(); }
        finally { DestroyWindow(hwnd.Handle); NativeHandle = IntPtr.Zero; }
    }
    protected override void OnWindowPositionChanged(Rect rcBoundingBox)
    {
        base.OnWindowPositionChanged(rcBoundingBox);
        if (NativeHandle == IntPtr.Zero || !GetClientRect(NativeHandle, out var bounds)) return;
        for (var child = GetWindow(NativeHandle, 5); child != IntPtr.Zero; child = GetWindow(child, 2))
            SetWindowPos(child, IntPtr.Zero, 0, 0, Math.Max(1, bounds.Right), Math.Max(1, bounds.Bottom), 0x0004 | 0x0010);
    }
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowEx(int extendedStyle, string className, string windowName, int style,
        int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr parameter);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DestroyWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window, uint command);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetClientRect(IntPtr window, out NativeRect bounds);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
}
