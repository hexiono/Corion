using System.Windows;
using System.Windows.Controls;

namespace Corion.Shell;

public partial class MainWindow
{
    private static bool IsTabPresented(BrowserTab tab) => tab.Container.IsVisible && tab.Browser.IsVisible &&
        (tab.Browser is not TabWebBrowser view || view.IsWorkspacePresented);

    private static void SetTabPresented(BrowserTab tab, bool presented)
    {
        // Keep each browser in its original visual/native parent with a real
        // layout size. CefSharp treats WPF Hidden like a minimized browser.
        if (tab.Browser is TabWebBrowser view) view.SetWorkspacePresented(presented);
        // Hidden tabs stay Visible (CefSharp needs the layout size), so software WPF re-drew every hidden tab's
        // wallpaper on each full repaint: with ~25 tabs, leaving F11 showed the old layout for ~380 ms.
        // A hidden tab draws nothing; the wallpaper behind all tabs (BrowserHost) is drawn once.
        if (!presented)
        {
            if (tab.Container.Background is { } background) { tab.ParkedBackground = background; tab.Container.Background = null; }
        }
        else if (tab.ParkedBackground is { } parked)
        {
            if (tab.Container.Background is null) tab.Container.Background = parked;
            tab.ParkedBackground = null;
        }
        tab.Container.IsHitTestVisible = presented;
        Panel.SetZIndex(tab.Container, presented ? 1 : 0);
        tab.Container.Visibility = Visibility.Visible;
    }
}
