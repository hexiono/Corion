using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Corion.Shell;

public partial class MainWindow
{
    private Popup? activeToolbarPopup;
    private ContextMenu? activeToolbarMenu;
    private FrameworkElement? activeFlyoutAnchor;
    private FrameworkElement? dismissedFlyoutAnchor;
    private volatile bool toolbarFlyoutOpen;
    private int toolbarMouseTimestamp = int.MinValue;
    private int toolbarGestureGeneration;

    private void InitializeToolbarPopups()
    {
        InputManager.Current.PreProcessInput += SnapshotToolbarMouseDown;
        InputManager.Current.PostProcessInput += FinishToolbarMouseGesture;
        Deactivated += ToolbarWindowDeactivated;
        ShieldPopup.Closed += ToolbarPopupClosed;
        NotesTray.Closed += ToolbarPopupClosed;
        TabSearchPopup.Closed += ToolbarPopupClosed;
        ShieldPopup.Opened += (_, _) => UpdateProtection(); // the stone wall is drawn once the popup is open
        ShieldPopup.Opened += ToolbarPopupOpened;
        NotesTray.Opened += ToolbarPopupOpened;
        TabSearchPopup.Opened += ToolbarPopupOpened;
    }

    private bool HasOpenToolbarFlyout => toolbarFlyoutOpen;

    private void SnapshotToolbarMouseDown(object sender, PreProcessInputEventArgs e)
    {
        if (closed || e.StagingItem.Input is not MouseButtonEventArgs mouse || !IsToolbarMouseInput(mouse)) return;
        if (mouse.ButtonState == MouseButtonState.Pressed)
            keyboardFocusTarget = null;
        if (mouse.ButtonState != MouseButtonState.Pressed ||
            (mouse.RoutedEvent != Mouse.PreviewMouseDownEvent &&
             mouse.RoutedEvent != Mouse.PreviewMouseDownOutsideCapturedElementEvent)) return;

        // Suggestions do not capture the pointer: the TextBox keeps caret and
        // drag selection, while its own surface and history rows remain open.
        if (ReferenceEquals(activeToolbarPopup, AddressSuggestionsPopup))
        {
            if (IsMouseWithin(mouse, AddressSurface) ||
                AddressSuggestionsPopup.Child is FrameworkElement surface && IsMouseWithin(mouse, surface)) return;
            CloseAddressSuggestions();
            return;
        }
        if (mouse.ChangedButton != MouseButton.Left) return;
        // The outside-capture event can be promoted recursively from this same
        // mouse-down. Keep its original snapshot instead of overwriting it.
        if (toolbarMouseTimestamp != mouse.Timestamp)
        {
            toolbarMouseTimestamp = mouse.Timestamp;
            toolbarGestureGeneration++;
            dismissedFlyoutAnchor = null;
        }
        if (dismissedFlyoutAnchor is not null || !HasOpenToolbarFlyout || activeFlyoutAnchor is not { } anchor ||
            !anchor.IsVisible || !anchor.IsEnabled) return;

        if (!IsMouseWithin(mouse, anchor)) return;
        // StaysOpen=false closes on captured mouse-down, before the anchor's
        // Click. Remember this gesture so Click cannot reopen the same flyout.
        dismissedFlyoutAnchor = anchor;
        CloseAllPopups();
    }

    private void FinishToolbarMouseGesture(object sender, ProcessInputEventArgs e)
    {
        if (e.StagingItem.Input is not MouseButtonEventArgs mouse ||
            mouse.ChangedButton != MouseButton.Left || mouse.ButtonState != MouseButtonState.Released) return;
        // Mouse-up can be outside the address surface after drag selection.
        // Only a gesture that started in this window can need this completion.
        FinishAddressMouseGesture();
        if (dismissedFlyoutAnchor is null) return;
        var generation = toolbarGestureGeneration;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            // ButtonBase raises Click during mouse-up dispatch. Clear only after
            // that dispatch, and never erase a newer gesture's snapshot.
            if (toolbarGestureGeneration == generation) dismissedFlyoutAnchor = null;
        }));
    }

    private bool IsToolbarMouseInput(MouseButtonEventArgs mouse) =>
        IsToolbarPresentationSource(mouse.MouseDevice.ActiveSource) ||
        Mouse.Captured is Visual captured && IsToolbarPresentationSource(PresentationSource.FromVisual(captured));

    private bool IsToolbarPresentationSource(PresentationSource? source)
    {
        if (source is null) return false;
        return ReferenceEquals(source, PresentationSource.FromVisual(this)) ||
            activeToolbarPopup?.Child is Visual popupChild && ReferenceEquals(source, PresentationSource.FromVisual(popupChild)) ||
            activeToolbarMenu is { } menu && ReferenceEquals(source, PresentationSource.FromVisual(menu));
    }

    private static bool IsMouseWithin(MouseEventArgs mouse, FrameworkElement element) =>
        element.IsVisible && new Rect(new Point(), element.RenderSize).Contains(mouse.GetPosition(element));

    private void ToolbarWindowDeactivated(object? sender, EventArgs e)
    {
        keyboardFocusTarget = null;
        // WPF can retain the TextBox's logical focus across activation. Leave
        // that editing state intact so returning to the window can keep typing.
        addressMouseGestureActive = false;
        dismissedFlyoutAnchor = null;
        CloseAllPopups();
    }

    private void ToolbarPopupOpened(object? sender, EventArgs e)
    {
        if (sender is Popup { Child: FrameworkElement surface }) ShellMotion.OpenFlyout(surface, MotionEnabled);
    }

    private bool BeginToolbarFlyout(FrameworkElement anchor)
    {
        keyboardFocusTarget = null;
        if (ReferenceEquals(dismissedFlyoutAnchor, anchor))
        {
            dismissedFlyoutAnchor = null;
            return false;
        }
        var closeOnly = ReferenceEquals(activeFlyoutAnchor, anchor) && HasOpenToolbarFlyout;
        CloseAllPopups();
        if (closeOnly) return false;
        DismissDashboardPanels();
        return true;
    }

    private void ToggleToolbarPopup(Popup popup, FrameworkElement anchor, Action? prepare = null)
    {
        if (!BeginToolbarFlyout(anchor)) return;
        prepare?.Invoke();
        activeToolbarPopup = popup;
        activeFlyoutAnchor = anchor;
        popup.IsOpen = true;
        toolbarFlyoutOpen = popup.IsOpen;
    }

    private void OpenMenu(FrameworkElement target, ContextMenu menu, CustomPopupPlacementCallback? placement = null)
    {
        if (!BeginToolbarFlyout(target)) return;
        menu.PlacementTarget = target;
        menu.Placement = PlacementMode.Custom;
        menu.CustomPopupPlacementCallback = placement ?? FlyoutInsideWindow(target);
        menu.StaysOpen = false;
        menu.Opened += (_, _) => ShellMotion.OpenFlyout(menu, MotionEnabled);
        activeToolbarMenu = menu;
        activeFlyoutAnchor = target;
        menu.Closed += (_, _) =>
        {
            if (!ReferenceEquals(activeToolbarMenu, menu) || menu.IsOpen) return;
            activeToolbarMenu = null;
            activeFlyoutAnchor = null;
            toolbarFlyoutOpen = false;
        };
        menu.IsOpen = true;
        toolbarFlyoutOpen = menu.IsOpen;
    }

    private void ToolbarPopupClosed(object? sender, EventArgs e)
    {
        if (sender is not Popup popup || !ReferenceEquals(activeToolbarPopup, popup) || popup.IsOpen) return;
        activeToolbarPopup = null;
        activeFlyoutAnchor = null;
        toolbarFlyoutOpen = false;
    }

    private void CloseAllPopups()
    {
        var menu = activeToolbarMenu;
        var popup = activeToolbarPopup;
        activeToolbarMenu = null;
        activeToolbarPopup = null;
        activeFlyoutAnchor = null;
        toolbarFlyoutOpen = false;
        if (menu is not null) menu.IsOpen = false;
        if (popup is not null) popup.IsOpen = false;
        ShieldPopup.IsOpen = NotesTray.IsOpen = TabSearchPopup.IsOpen = false;
        CloseDownloadsPopup();
        CloseAddressSuggestions();
    }

    private void ToolbarPopupKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape)
        {
            var shortcut = ResolveWpfShortcut(e);
            if (shortcut.Action == ShellAction.None) return;
            e.Handled = true;
            if (!e.IsRepeat || shortcut.AllowsRepeat) HandleShellShortcut(shortcut);
            return;
        }
        var anchor = activeFlyoutAnchor;
        CloseAllPopups();
        anchor?.Focus();
        e.Handled = true;
    }

    private void FocusAddressOnClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || IsAddressAction(e.OriginalSource as DependencyObject)) return;
        var alreadyEditing = addressEditing && HasNativeAddressFocus;
        addressMouseGestureActive = true;
        TakeAddressFocus(selectAll: !alreadyEditing);
        // Preserve ordinary caret placement and drag selection on later clicks.
        e.Handled = !alreadyEditing;
    }

    private void FocusAddressBar()
    {
        TakeAddressFocus(selectAll: true);
    }

    private void DisposeToolbarPopups()
    {
        InputManager.Current.PreProcessInput -= SnapshotToolbarMouseDown;
        InputManager.Current.PostProcessInput -= FinishToolbarMouseGesture;
        Deactivated -= ToolbarWindowDeactivated;
        historySettingsRefresh?.Abort();
        historySettingsRefresh = null;
        addressMouseGestureActive = false;
        dismissedFlyoutAnchor = null;
        CloseAllPopups();
    }
}
