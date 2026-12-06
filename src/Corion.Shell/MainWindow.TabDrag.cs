using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using CefSharp;

namespace Corion.Shell;

public partial class MainWindow
{
    private BrowserTab? draggedTab;
    private FrameworkElement? dragCapture;
    private Point dragStart;
    private double dragGripX;
    private double dragScrollOffset;
    private FrameworkElement? dragVisual;
    private TranslateTransform? dragTranslation;
    private bool tabDragStarted;
    private bool receivingTab;

    internal void BeginReceivingTab(bool value) => receivingTab = value;

    private void BeginTabDrag(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: BrowserTab tab } header ||
            closed || clearingBrowsingData || tab.IsBurning || tab.IsTransferring || tab.BurnError is not null) return;
        SelectTabFromPointer(tab);
        if (activeTab != tab) return;
        if ((Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != 0) { e.Handled = true; return; }
        header.Focus();
        if (e.ClickCount == 2)
        {
            CancelTabDrag();
            ToggleMaximizeWindow(sender, e);
            e.Handled = true;
            return;
        }
        draggedTab = tab;
        dragStart = e.GetPosition(TabStrip);
        dragScrollOffset = TabScroll.HorizontalOffset;
        dragGripX = e.GetPosition(header).X + 3;
        dragCapture = header;
        tabDragStarted = false;
        if (!header.CaptureMouse()) CancelTabDrag();
        e.Handled = true;
    }

    private async void ContinueTabDrag(object sender, MouseEventArgs e)
    {
        if (draggedTab is not { } tab) return;
        if (e.LeftButton != MouseButtonState.Pressed || closed || clearingBrowsingData || !tabs.Contains(tab))
        {
            CancelTabDrag();
            return;
        }
        var position = e.GetPosition(TabStrip);
        if (Math.Abs(position.X - dragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(position.Y - dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        // With the sidebar open, retain a diagonal drag inside the shell until
        if(!GuardModsIntent(()=>{})){CancelTabDrag();e.Handled=true;return;}
        // release. A tab farther right must cross the toolbar/viewport to reach
        // it. Leaving the window still uses the existing native tear-out flow.
        if (IsInsideWorkspaceDragArea(TabStrip.PointToScreen(position)))
        {
            tabDragStarted = true;
            e.Handled = true;
            return;
        }
        if (tabs.Count == 1)
        {
            var screenPoint = TabStrip.PointToScreen(position);
            var grip = dragGripX;
            using var input = new TabDragInput();
            CancelTabDrag();
            var drop = MoveWindowFromTab(screenPoint, grip, tab, input);
            input.Dispose();
            e.Handled = true;
            if (drop.Target is not null) await TransferTabSelectionAsync(tab, drop.Target);
            return;
        }
        // A small vertical/horizontal gutter prevents an ordinary tab click or
        // title movement inside the strip from accidentally creating a window.
        if (position.Y >= -18 && position.Y <= TabStrip.ActualHeight + 18 &&
            position.X >= -24 && position.X <= TabStripLayout.ActualWidth + 24)
        {
            if (dragVisual is null && TabHeaders.ItemContainerGenerator.ContainerFromItem(tab) is FrameworkElement visual)
            {
                dragVisual = visual;
                dragTranslation = new TranslateTransform();
                visual.SetCurrentValue(UIElement.RenderTransformProperty, dragTranslation);
                Panel.SetZIndex(visual, 1);
                CloseAllPopups();
            }
            tabDragStarted = true;
            // Pointer tracking is direct, without easing or queued frames.
            // Only the managed header moves; its CEF HWND stays attached.
            if (dragTranslation is not null) dragTranslation.X = position.X - dragStart.X + TabScroll.HorizontalOffset - dragScrollOffset;
            var dropPreview = DescribeTabDrop(tab, TabStrip.PointToScreen(position));
            if (dropPreview is not null) ShowTabDropMarker(dropPreview);
            else HideTabDropMarker();
            var scrollPoint = e.GetPosition(TabScroll);
            if (scrollPoint.X < 28) TabScroll.ScrollToHorizontalOffset(Math.Max(0, TabScroll.HorizontalOffset - 12));
            else if (scrollPoint.X > TabScroll.ViewportWidth - 28) TabScroll.ScrollToHorizontalOffset(TabScroll.HorizontalOffset + 12);
            e.Handled = true;
            return;
        }
        var dropPoint = TabStrip.PointToScreen(position);
        var dropGrip = dragGripX;
        using var transferInput = new TabDragInput();
        CancelTabDrag();
        e.Handled = true;
        // Keep mouse-up on this UI thread while scroll capture is pending,
        // including a release above a foreign HWND or another app's viewport.
        CaptureMouse();
        try { await TransferTabSelectionAsync(tab, screenPoint: dropPoint, gripX: dropGrip, input: transferInput); }
        finally { if (IsMouseCaptured) ReleaseMouseCapture(); }
    }

    private void EndTabDrag(object sender, MouseButtonEventArgs e)
    {
        if (draggedTab is not { } tab) return;
        if (!tabDragStarted) SetSingleTabSelection(tab);
        if (tabDragStarted && IsOverVerticalSidebar(TabStrip.PointToScreen(e.GetPosition(TabStrip))))
        {
            CancelTabDrag();
            foreach (var entry in TabActionTargets(tab)) MoveToVertical(entry);
            e.Handled = true;
            return;
        }
        if (tabDragStarted && IsInsideWorkspaceDragArea(TabStrip.PointToScreen(e.GetPosition(TabStrip))))
        {
            CancelTabDrag();
            e.Handled = true;
            return;
        }
        var positions = new Dictionary<BrowserTab, double>();
        var targetIndex = tabs.IndexOf(tab);
        if (tabDragStarted && !closed && !clearingBrowsingData && !tab.IsBurning && targetIndex >= 0)
        {
            var pointerX = e.GetPosition(TabStrip).X;
            foreach (var candidate in tabs)
                if (TabHeaders.ItemContainerGenerator.ContainerFromItem(candidate) is FrameworkElement header)
                    positions[candidate] = header.TranslatePoint(new Point(), TabStrip).X;
            var predecessors = 0;
            var emitted = new HashSet<TabGroup>();
            foreach (var candidate in tabs.Where(candidate => candidate != tab && !candidate.IsVertical && candidate.IsPinned == tab.IsPinned))
            {
                if (tab.Group is { } ownGroup && selectedTabs.Count < 2)
                {
                    if (candidate.Group == ownGroup && HeaderMidpoint(candidate) < pointerX) predecessors++;
                }
                else if (candidate.Group is { } group)
                {
                    if (!emitted.Add(group)) continue;
                    var members = tabs.Where(member => member.Group == group).ToArray();
                    if (TabHeaders.ItemContainerGenerator.ContainerFromItem(group) is not FrameworkElement groupHeader) continue;
                    var left = groupHeader.TranslatePoint(new Point(), TabStrip).X;
                    var right = left + groupHeader.ActualWidth;
                    foreach (var member in members)
                        if (TabHeaders.ItemContainerGenerator.ContainerFromItem(member) is FrameworkElement memberHeader)
                            right = Math.Max(right, memberHeader.TranslatePoint(new Point(), TabStrip).X + memberHeader.ActualWidth);
                    // An ungrouped tab moves around a whole group, never into it.
                    if ((left + right) / 2 < pointerX) predecessors += members.Count(member => member != tab);
                }
                else if (HeaderMidpoint(candidate) < pointerX) predecessors++;
            }
            var first = tab.Group is { } currentGroup && selectedTabs.Count < 2 ? tabs.IndexOf(tabs.First(member => member.Group == currentGroup)) :
                tab.IsPinned ? 0 : tabs.Count(member => member.IsPinned && !member.IsVertical);
            var last = tab.Group is { } restrictedGroup && selectedTabs.Count < 2 ? first + tabs.Count(member => member.Group == restrictedGroup) - 1 :
                tab.IsPinned ? tabs.Count(member => member.IsPinned && !member.IsVertical) - 1 : tabs.Count(member => !member.IsVertical) - 1;
            targetIndex = Math.Clamp(first + predecessors, first, last);

        }
        CancelTabDrag();
        if (positions.Count != 0)
        {
            var previousIndex = tabs.IndexOf(tab);
            if (previousIndex >= 0 && (previousIndex != targetIndex || selectedTabs.Count > 1))
            {
                ReorderSelectedTabs(tab, targetIndex);
                SaveSessionSnapshot();
            }
            TabHeaders.UpdateLayout();
            foreach (var candidate in tabs)
                if (!candidate.IsBurning && positions.TryGetValue(candidate, out var oldLeft) &&
                    TabHeaders.ItemContainerGenerator.ContainerFromItem(candidate) is FrameworkElement header)
                    ShellMotion.SettleHeader(header, oldLeft - header.TranslatePoint(new Point(), TabStrip).X);
        }
        e.Handled = true;
    }

    private double HeaderMidpoint(object entry) =>
        TabHeaders.ItemContainerGenerator.ContainerFromItem(entry) is FrameworkElement header
            ? header.TranslatePoint(new Point(), TabStrip).X + header.ActualWidth / 2 : double.PositiveInfinity;

    private void TabDragCaptureLost(object sender, MouseEventArgs e)
    {
        CancelTabDrag();
    }

    private void CancelTabDrag()
    {
        HideTabDropMarker();
        var capture = dragCapture;
        draggedTab = null;
        dragCapture = null;
        tabDragStarted = false;
        if (dragVisual is { } visual)
        {
            visual.SetCurrentValue(UIElement.RenderTransformProperty, Transform.Identity);
            Panel.SetZIndex(visual, 0);
        }
        dragVisual = null;
        dragTranslation = null;
        if (capture?.IsMouseCaptured == true) capture.ReleaseMouseCapture();
    }

    private sealed record TabWindowDrop(bool Cancelled, TabDropTarget? Target);

    private TabWindowDrop MoveWindowFromTab(Point screenPoint, double gripX, BrowserTab tab, TabDragInput input, bool allowPrivateReceiver = true)
    {
        if (closed || windowStateChanging || input.IsCancelled) return new(true, null);
        CloseAllPopups();
        if (isFullscreen) ChangeFullscreen(false);
        NativeWindowBounds.WindowPlacement originalPlacement;
        windowStateChanging = true;
        try
        {
            originalPlacement = NativeWindowBounds.CapturePlacement(new WindowInteropHelper(this).Handle);
            if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
            var handle = new WindowInteropHelper(this).Handle;
            var dpi = VisualTreeHelper.GetDpi(this);
            NativeWindowBounds.PositionUnderPointer(handle, screenPoint,
                Math.Max(12, gripX) * dpi.DpiScaleX, 18 * dpi.DpiScaleY);
        }
        catch (Exception failure)
        {
            CrashLog.Write("Tab window positioning failed", failure);
            return new(true, null);
        }
        finally { windowStateChanging = false; }
        TabDropTarget? preview = null;
        var handleForDrag = new WindowInteropHelper(this).Handle;
        var source = HwndSource.FromHwnd(handleForDrag);
        nint TrackMove(nint handle, int message, nint wParam, nint lParam, ref bool handled)
        {
            if (message == 0x0216) // WM_MOVING: native caption movement pumps its own messages.
            {
                try
                {
                    preview?.Window.HideTabDropMarker();
                    preview = FindTabDropTarget(tab, NativeWindowBounds.CurrentPointer(screenPoint), allowPrivateReceiver);
                    preview?.Window.ShowTabDropMarker(preview);
                }
                catch (Exception failure)
                {
                    preview?.Window.HideTabDropMarker(); preview = null;
                    CrashLog.Write("Tab merge preview unavailable", failure);
                }
            }
            return 0; // Leave native movement/chrome message processing intact.
        }
        try
        {
            source?.AddHook(TrackMove);
            if (input.ReleasedAt is null && NativeWindowBounds.IsLeftButtonDown)
                NativeWindowBounds.BeginCaptionDrag(handleForDrag, screenPoint);
            if (input.IsCancelled || closed || (input.ReleasedAt is null && NativeWindowBounds.IsLeftButtonDown))
            {
                if (!closed) NativeWindowBounds.RestorePlacement(handleForDrag, originalPlacement);
                return new(true, null);
            }
            return new(false, input.CanMerge && input.ReleasedAt is { } releasedAt
                ? FindTabDropTarget(tab, releasedAt, allowPrivateReceiver) : null);
        }
        catch (Exception failure)
        {
            CrashLog.Write("Tab window drag failed", failure);
            return new(true, null);
        }
        finally
        {
            preview?.Window.HideTabDropMarker();
            if (source is { IsDisposed: false }) source.RemoveHook(TrackMove);
        }
    }

    private async Task TransferTabToWindowAsync(BrowserTab tab, TabDropTarget? mergeTarget = null,
        Point screenPoint = default, double gripX = 0, TabDragInput? input = null, bool? detachedWindowPrivate = null)
    {
        if (closed || clearingBrowsingData || application.IsClearingBrowsingData || !tabs.Contains(tab) ||
            (mergeTarget is null && tabs.Count < 2) || receivingTab || closeAfterPurge ||
            tab.IsBurning || tab.IsTransferring || tab.BurnError is not null || tab.BrowserClosing ||
            (mergeTarget is not null && !mergeTarget.Window.CanReceiveTab(tab))) return;
        var activity = tab.Activity;
        if (activity is null || !activity.TryBeginTransfer())
        {
            CorionMessageBox.Show(this, "Wait for this tab's download to finish before moving it to another window.",
                "Corion", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        tab.IsTransferring = true;
        RemoveTabFromWorkspace(tab);
        MainWindow? destination = mergeTarget?.Window;
        MainWindow? temporaryWindow = null;
        if (destination is not null) destination.receivingTab = true;
        var moved = false;
        var originalGroup = tab.Group;
        var originalIndex = tabs.IndexOf(tab);
        var wasSelected = activeTab == tab;
        try
        {
            CloseAllPopups();
            RelockSettingsHistory(tab, send: false);
            // Capture concurrently with the native drag. The caption loop can
            // start immediately; a slow renderer must not delay the tear-out.
            var captureState = CaptureTransferStateAsync(tab);
            if (destination is not null) await captureState;
            if (closed || clearingBrowsingData || closeAfterPurge || !tabs.Contains(tab) ||
                input is { IsCancelled: true } || destination is { closed: true } or { closeAfterPurge: true }) return;
            if (tab.Activity != activity || activity.HasActiveDownloads)
                throw new InvalidOperationException("A download started while the tab was being prepared. Wait for it to finish.");
            var successor = tabs.FirstOrDefault(entry => entry != tab && !entry.IsBurning &&
                !entry.IsTransferring && entry.BurnError is null && (!entry.BrowserClosing || entry.IsDormant));
            if (tabs.Count > 1 && successor is null) return;
            if (successor is not null) SelectTab(successor);
            if (destination is null)
            {
                temporaryWindow = application.CreateDetachedBrowserWindow(detachedWindowPrivate ?? tab.IsPrivate);
                if (temporaryWindow is null) return;
                destination = temporaryWindow;
                destination.Width = Math.Clamp(RestoreBounds.IsEmpty ? Width : RestoreBounds.Width, 720, 1100);
                destination.Height = Math.Clamp(RestoreBounds.IsEmpty ? Height : RestoreBounds.Height, 480, 760);
                // This is a managed header preview only. The browser HWND and
                // session still belong to the source until native close ends.
                destination.tabStripEntries.Add(tab);
                destination.Title = WindowTitle(tab);
                destination.AddressBar.Text = IsStartPage(tab.Address) ? string.Empty : tab.Address;
            }
            if (activity.HasActiveDownloads)
                throw new InvalidOperationException("Wait for this tab's download to finish before moving it.");
            if (temporaryWindow is not null)
            {
                if (IsMouseCaptured) ReleaseMouseCapture();
                // The small tear-out window still follows Windows' caption drag.
                // A drop on another strip redirects the same transfer before adoption.
                var drop = temporaryWindow.MoveWindowFromTab(input?.ReleasedAt ?? NativeWindowBounds.CurrentPointer(screenPoint),
                    gripX, tab, input!, allowPrivateReceiver: detachedWindowPrivate != false);
                input?.Dispose();
                if (drop.Cancelled) return;
                mergeTarget = drop.Target;
                if (mergeTarget is not null)
                {
                    destination = mergeTarget.Window;
                    if (destination != this) destination.receivingTab = true;
                }
            }
            await captureState;
            if (closed || destination.closed || !tabs.Contains(tab)) return;
            DisposeTabBrowser(tab, defer: false);
            await tab.AllBrowsersClosed.WaitAsync(TimeSpan.FromSeconds(20));
            if (closed || destination.closed || closeAfterPurge || destination.closeAfterPurge)
                throw new InvalidOperationException("A browser window was closed during the move.");
            // Dragging a freshly torn-out tab back onto its original strip cancels
            // the tear-out. Rebuild there without transferring/releasing its session.
            if (destination == this)
            {
                await RecoverTabAfterTransferAsync(tab, tab.Browser);
                return;
            }
            BrowserHost.Children.Remove(tab.Container);
            tabs.Remove(tab);
            if (activeTab == tab) activeTab = null;
            tab.Container.Visibility = Visibility.Collapsed;
            // Groups belong to one window; retain its name without sharing collapse/count state.
            if (originalGroup is not null) tab.Group = new TabGroup(Guid.NewGuid().ToString("N"), originalGroup.Name, tab.IsPrivate);
            try { destination.AdoptTransferredTab(tab, mergeTarget?.BeforeTab); }
            catch
            {
                tab.Group = originalGroup;
                if (!tabs.Contains(tab)) tabs.Insert(Math.Min(originalIndex, tabs.Count), tab);
                if (!BrowserHost.Children.Contains(tab.Container)) BrowserHost.Children.Add(tab.Container);
                throw;
            }
            ownedSessions.Remove(tab.Session);
            moved = true;
        }
        catch (Exception failure)
        {
            CrashLog.Write("Tab transfer failed", failure);
            if (!moved && tabs.Contains(tab))
            {
                // Keep a continuation even after timeout: an eventual native
                // close must make the retained tab usable again.
                _ = RecoverTabAfterTransferAsync(tab, tab.Browser);
            }
            CorionMessageBox.Show(this, "This tab could not be moved. Its session has been kept. " + failure.Message,
                "Corion", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            tab.IsTransferring = false;
            activity.EndTransfer();
            if (destination is not null && destination != this)
            {
                destination.receivingTab = false;
                if (moved)
                {
                    destination.SelectTab(tab);
                    destination.Activate();
                    destination.SaveSessionSnapshot();
                }
                if (destination.closeAfterPurge) destination.Close();
            }
            if (temporaryWindow is not null && (!moved || temporaryWindow != destination))
            { temporaryWindow.receivingTab = false; temporaryWindow.Close(); }
            if (!moved && wasSelected && tabs.Contains(tab)) SelectTab(tab);
            SaveSessionSnapshot();
            // The session/context has already passed to the receiver. Closing an
            // empty source must not add it to Undo/Recently Closed or dispose it.
            if (moved && tabs.Count == 0) Close();
            if (closeAfterPurge && !HasBurningTabs && !clearingBrowsingData) Close();
        }
    }

    private async Task RecoverTabAfterTransferAsync(BrowserTab tab, CefSharp.Wpf.HwndHost.ChromiumWebBrowser retiredBrowser)
    {
        try
        {
            if (!retiredBrowser.IsDisposed) return;
            await tab.AllBrowsersClosed;
            if (closed || !tabs.Contains(tab) || tab.Session.IsDisposed || tab.Browser != retiredBrowser || tab.IsBurning) return;
            tab.PendingAddress = tab.Address;
            tab.ReplaceBrowser(CreateBrowser(tab.Session));
            AttachBrowser(tab, tab.Browser);
            if (activeTab == tab && !tab.IsTransferring) SelectTab(tab);
        }
        catch (Exception recovery) { CrashLog.Write("Tab transfer recovery failed", recovery); }
    }

    private void AdoptTransferredTab(BrowserTab tab, BrowserTab? beforeTab = null)
    {
        Dispatcher.VerifyAccess();
        if (closed || !receivingTab || !tab.AllBrowsersClosed.IsCompletedSuccessfully)
            throw new InvalidOperationException("The receiving window is not ready.");
        var browser = CreateBrowser(tab.Session);
        try
        {
            tab.IsSelected = false;
            tab.SettingsDocumentId = null;
            tab.HistoryUnlockedDocumentId = null;
            tab.PendingAddress = tab.Address;
            tab.HistorySuppressedAddress = tab.Address;
            tab.IsDormant = false;
            tab.ReplaceBrowser(browser);
            AttachBrowser(tab, browser);
            ownedSessions.Add(tab.Session);
            tabs.Insert(TransferredTabIndex(tab, beforeTab), tab);
            BrowserHost.Children.Add(tab.Container);
        }
        catch
        {
            DisposeTabBrowser(tab, defer: false);
            tabs.Remove(tab);
            BrowserHost.Children.Remove(tab.Container);
            ownedSessions.Remove(tab.Session);
            throw;
        }
    }

    private static async Task CaptureTransferStateAsync(BrowserTab tab)
    {
        var browser = tab.Browser;
        if (!browser.IsBrowserInitialized || browser.IsDisposed || !browser.CorionCanRunScripts()) return;
        var address = tab.Address;
        try
        {
            var result = await browser.CorionEvaluateAsync(
                "JSON.stringify({href:location.href,x:window.scrollX,y:window.scrollY})",
                timeout: TimeSpan.FromMilliseconds(350));
            if (!result.Success || result.Result is not string json || tab.Browser != browser || tab.Address != address) return;
            using var snapshot = JsonDocument.Parse(json);
            var root = snapshot.RootElement;
            if (root.GetProperty("href").GetString() != address) return;
            tab.ScrollX = root.GetProperty("x").GetDouble();
            tab.ScrollY = root.GetProperty("y").GetDouble();
            tab.RestoreScroll = double.IsFinite(tab.ScrollX) && double.IsFinite(tab.ScrollY);
        }
        catch (Exception failure) { Trace.TraceWarning("Tab transfer scroll capture unavailable: {0}", failure.GetType().Name); }
    }
}
