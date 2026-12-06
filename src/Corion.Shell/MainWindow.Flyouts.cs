using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace Corion.Shell;

public partial class MainWindow
{
    private Popup CreateShellFlyout(FrameworkElement anchor, UIElement content, double width)
    {
        var surface = new Border { Child = content, Width = width, Resources = Resources,
            Style = (Style)FindResource("FlyoutSurfaceStyle") };
        KeyboardNavigation.SetTabNavigation(surface, KeyboardNavigationMode.Cycle);
        var popup = new Popup { Child = surface, PlacementTarget = anchor, Placement = PlacementMode.Custom, CustomPopupPlacementCallback = FlyoutInsideWindow(anchor, surface.Margin),
            VerticalOffset = 2, StaysOpen = false, AllowsTransparency = true, Resources = Resources };
        popup.Opened += ToolbarPopupOpened;
        popup.Closed += ToolbarPopupClosed;
        popup.PreviewKeyDown += ToolbarPopupKeyDown;
        return popup;
    }

    // Under the button, left edges lined up; near the window's right side it moves left so it never hangs outside the window.
    private CustomPopupPlacementCallback FlyoutInsideWindow(FrameworkElement anchor, Thickness margin = default) => (popup, target, offset) =>
    {
        var scale = anchor.ActualWidth > 0 ? target.Width / anchor.ActualWidth : 1; // the callback works in device pixels
        var x = offset.X - margin.Left * scale; // the popup size leaves the surface's shadow margin out
        if (anchor.ActualWidth > 0 && IsAncestorOf(anchor))
        {
            var room = (ActualWidth - anchor.TranslatePoint(new Point(), this).X - 6) * scale;
            x = Math.Min(x, room - popup.Width - margin.Right * scale);
        }
        return [new CustomPopupPlacement(new Point(x, target.Height - margin.Top * scale), PopupPrimaryAxis.Horizontal),
                new CustomPopupPlacement(new Point(x, -popup.Height), PopupPrimaryAxis.Horizontal)];
    };

    private TextBlock FlyoutText(string text, bool heading = false)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap,
            FontSize = heading ? 17 : 12, FontWeight = heading ? FontWeights.SemiBold : FontWeights.Normal,
            Margin = new Thickness(0, 0, 0, heading ? 8 : 10) };
        if (heading) block.FontFamily = new System.Windows.Media.FontFamily("Segoe UI Variable Display, Segoe UI");
        block.SetResourceReference(TextBlock.ForegroundProperty, heading ? "ChromeText" : "ChromeSecondaryText");
        return block;
    }

    private Button FlyoutButton(string text, Action action)
    {
        var button = new Button { Content = text, Style = (Style)FindResource("FlyoutRowButton"), Width = double.NaN,
            HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(button, text);
        button.Click += (_, _) => action();
        return button;
    }
}
