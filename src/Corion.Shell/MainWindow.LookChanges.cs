using System.Windows.Media;
using Microsoft.Win32;

namespace Corion.Shell;

// Theme and window-shape changes made smooth (ChromeSweep), and the options from Settings that go with them.
public partial class MainWindow
{
    private (string Theme, string Contrast, string Tint)? shownTheme;
    private (string Layout, bool Rounded, bool Narrow, bool Minimal, string TabSize, string Bookmarks)? shownShape;
    private static bool watchingWindowsTheme;

    /// <summary>Call before new preferences are applied; run the result once they are.</summary>
    private Action BeginLookChange()
    {
        var current = settings.Current;
        var theme = (current.ThemePreset, current.UiContrast, current.ChromeTint);
        var shape = (current.BrowserLayout, current.RoundedWebFrame, current.CenteredAddressBar, current.MinimalUrl, current.TabSize, current.BookmarksBarMode);
        var themeChanged = shownTheme is { } oldTheme && oldTheme != theme;
        var shapeChanged = shownShape is { } oldShape && oldShape != shape;
        shownTheme = theme; shownShape = shape;
        WatchWindowsTheme();
        if (!themeChanged && !shapeChanged) return static () => { };
        var cover = ChromeSweep.Cover(this, MotionEnabled);
        return () => { if (themeChanged) cover?.Sweep(); else cover?.Fade(); };
    }

    private void ApplyTabOptions()
    {
        if (FindStripPanel(TabHeaders) is not { } strip)
        {
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded,
                () => { if (!closed && FindStripPanel(TabHeaders) is not null) ApplyTabOptions(); });
            return;
        }
        var widest = settings.Current.TabSize switch { "long" => 300d, "short" => 150d, _ => 220d };
        strip.MaximumTabWidth = widest;
        TabStripLayout.MaximumTabWidth = widest;
        strip.MinimumTabWidth = settings.Current.ScrollingTabs ? 100d : 40d;
    }

    private static BrowserTabStripPanel? FindStripPanel(System.Windows.DependencyObject root)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is BrowserTabStripPanel strip) return strip;
            if (FindStripPanel(child) is { } found) return found;
        }
        return null;
    }

    // One listener for the app: Windows switched between light and dark.
    private void WatchWindowsTheme()
    {
        if (watchingWindowsTheme) return;
        watchingWindowsTheme = true;
        var store = settings;
        void Follow()
        {
            if (!store.Current.FollowWindowsTheme || store.Current.ThemePreset == WindowsTheme.Preset(store.Current.DarkTheme)) return;
            try { store.Update("windowsTheme", true); }
            catch (Exception error) { CrashLog.Write("Windows theme could not be followed", error); }
        }
        SystemEvents.UserPreferenceChanged += (_, change) =>
        { if (change.Category == UserPreferenceCategory.General) System.Windows.Application.Current?.Dispatcher.BeginInvoke(Follow); };
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, Follow);
    }
}
