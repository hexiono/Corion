using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CefSharp;

namespace Corion.Shell;

public partial class MainWindow
{
    private string? shieldDisplayedSite;
    private string? shieldDisplayedPrivateSessionId;
    private string? shieldSaveError;
    private string? ActivePrivateSessionId => activeTab is { IsPrivate: true } tab ? tab.Session.SessionId : null;
    private bool IsHunting => TrackerProtection.GetSiteKey(activeTab?.Browser.Address) is null
        ? protection.IsEnabled : protection.GetSiteProtectionEnabled(activeTab?.Browser.Address, ActivePrivateSessionId);

    private void QueueShieldEngineStatus() => QueueUi(() =>
    {
        UpdateProtection();
        foreach (var tab in tabs.Where(tab => IsSettingsPage(tab.Address)).ToArray()) SendSettingsSnapshot(tab);
    });

    private void OpenProtectionPopover(object sender, RoutedEventArgs e)
    {
        ToggleToolbarPopup(ShieldPopup, ProtectionButton, UpdateProtection);
        if (ShieldPopup.IsOpen) ShieldSiteToggle.Focus();
    }

    private static readonly Brush ClubOutline = CorionStyledWindow.Frozen("#3A2416");

    /// <summary>The start page's Shield bar: the same dropdown, right below the bar (or above it when there is no room).</summary>
    private void OpenShieldFromPage(BrowserTab tab, double left, double top, double width, double height)
    {
        if (closed || activeTab != tab || !tab.Browser.IsVisible) return;
        if (ShieldPopup.IsOpen) { CloseAllPopups(); return; }
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var (x, y) = (left / scale, top / scale);
        var below = y + height / scale + 8;
        var room = tab.Browser.ActualHeight - below;
        var target = ShieldPopup.PlacementTarget; var placement = ShieldPopup.Placement; var across = ShieldPopup.HorizontalOffset; var down = ShieldPopup.VerticalOffset;
        ShieldPopup.PlacementTarget = tab.Browser; ShieldPopup.Placement = System.Windows.Controls.Primitives.PlacementMode.Relative;
        ShieldPopup.HorizontalOffset = Math.Max(0, x + width / scale / 2 - 172 - 6);
        // Measure the dropdown, then open it below the bar if it fits, above if that fits, else on the roomier side
        // kept inside the page, so it never runs past the window (Windows would push it up over the search box).
        ShieldPopup.Child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var need = ShieldPopup.Child.DesiredSize.Height + 6;
        ShieldPopup.VerticalOffset = room >= need ? below
            : y - 8 >= need ? y - 8 - need
            : Math.Max(0, Math.Min(room >= y ? below : y - 8 - need, tab.Browser.ActualHeight - need));
        void Restore(object? sender, EventArgs e)
        {
            ShieldPopup.Closed -= Restore;
            ShieldPopup.PlacementTarget = target; ShieldPopup.Placement = placement; ShieldPopup.HorizontalOffset = across; ShieldPopup.VerticalOffset = down;
        }
        ShieldPopup.Closed += Restore;
        ToggleToolbarPopup(ShieldPopup, ProtectionButton, UpdateProtection);
        if (ShieldPopup.IsOpen) ShieldSiteToggle.Focus(); else Restore(null, EventArgs.Empty);
    }

    private void ToggleSiteProtection(object sender, RoutedEventArgs e)
    {
        var tab = activeTab;
        var address = tab?.Browser.Address;
        var site = TrackerProtection.GetSiteKey(address);
        var privateSessionId = tab is { IsPrivate: true } ? tab.Session.SessionId : null;
        if (site != shieldDisplayedSite || privateSessionId != shieldDisplayedPrivateSessionId || tab is null) return;
        try
        {
            var next = !IsHunting;
            if (!next && ProfileRules.Refuses("shield")) return;
            if (site is null) protection.IsEnabled = next;
            else protection.SetSiteProtectionEnabled(address, next, privateSessionId);
            shieldSaveError = null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            shieldSaveError = "Could not save the protection setting. " + error.Message;
        }
        UpdateProtection();
        if (shieldSaveError is null && site is not null && tab.InitializationComplete && !tab.BrowserClosing && !tab.IsBurning)
        {
            try { tab.Browser.Reload(ignoreCache: true); }
            catch (Exception error) { System.Diagnostics.Trace.TraceWarning("Shield reload unavailable: {0}", error.Message); }
        }
    }

    private void UpdateProtection()
    {
        var address = activeTab?.Browser.Address;
        var site = TrackerProtection.GetSiteKey(address);
        var privateSessionId = ActivePrivateSessionId;
        if (shieldDisplayedSite != site || shieldDisplayedPrivateSessionId != privateSessionId)
        {
            // A redirect must cancel a gesture begun for the previous host.
            CloseAllPopups();
            shieldSaveError = null;
            shieldDisplayedSite = site;
            shieldDisplayedPrivateSessionId = privateSessionId;
        }
        var enabled = IsHunting;
        var brush = new SolidColorBrush(enabled
            ? Color.FromRgb(0xA7, 0x73, 0x48) : Color.FromRgb(0x66, 0x66, 0x66));
        var count = protection.GetSiteBlockedCount(address);
        ProtectionGlyph.Fill = brush; ProtectionGlyph.Stroke = ClubOutline;
        ProtectionArt.Opacity = ShieldHeroArt.Opacity = enabled ? 1 : .55; // relaxing: the club rests
        UpdateShieldCountBadge(enabled && site is not null ? count : 0);
        ProtectionButton.ToolTip = $"Corion Shield • {(enabled ? "Hunting" : "Relaxing")}\n" +
            (site is null ? "Corion Internal" : $"{site} • {count} requests blocked this session");
        ShieldHostLabel.Text = site ?? "Corion Internal";
        ShieldHostLabel.ToolTip = ShieldHostLabel.Text;
        ShieldHeroGlyph.Fill = brush; ShieldHeroGlyph.Stroke = ClubOutline;
        ShieldSiteToggle.Background = enabled ? brush : new SolidColorBrush(Color.FromRgb(0x55, 0x55, 0x55));
        ShieldSiteToggle.Foreground = enabled ? new SolidColorBrush(Color.FromRgb(16, 16, 16)) : Brushes.White;
        ShieldSiteToggle.ToolTip = enabled ? "Turn Shield off for this site" : "Turn Shield on for this site";
        ShieldSiteToggle.IsChecked = enabled;
        ShieldSiteToggle.IsEnabled = activeTab is not null;
        ShieldStateLabel.Text = enabled ? "Hunting" : "Relaxing";
        ShieldStateRun.Text = enabled ? "Hunting." : "Relaxing.";
        ShieldStateRunDetail.Text = enabled ? "Ads and trackers are blocked here." : "Nothing is blocked on this site.";
        ShieldStateDescription.Text = site is null
            ? "Default protection for sites without a saved choice. Saved site choices override this default."
            : enabled ? (protection.Engine.IsReady ? (activeTab?.PageFilter?.IsReady == true
                ? (activeTab.PageFilter.HasCurrentDocumentFilters
                    ? "Brave engine: network rules, cosmetic filters and page scripts."
                    : "Brave network filters active. Reload this page to apply page filters.")
                : "Brave network filters active; page filters are starting or unavailable.")
                : "Limited host protection; Brave engine is unavailable.")
            : "Shields paused for this exact site.";
        ShieldBlockedLabel.Text = site is null ? "Nothing to hunt on Corion's own pages" : count.ToString("N0", CultureInfo.CurrentCulture) +
            (count == 1 ? " stone smashed on this page" : " stones smashed on this page");
        UpdateShieldWall(site, privateSessionId, enabled, count);
        ShieldSaveStatus.Text = shieldSaveError ??
            (site is not null && privateSessionId is not null
                ? "This private tab’s site choice is kept only until the tab closes."
                : protection.SitePreferencesLoadError is Exception loadError
                ? "Saved site settings could not be loaded. " + loadError.Message
                : site is null ? "The default is saved on this computer. Reload web pages to update loaded resources."
                : "Site choices are saved on this computer. Changing this mode reloads the site.");
        ShieldSaveStatus.Text += "\n" + protection.Engine.StatusText;
    }

    private void ShieldPopupKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        CloseAllPopups();
        ProtectionButton.Focus();
        e.Handled = true;
    }

    private void ScrollTabs(object sender, MouseWheelEventArgs e)
    {
        if (TabScroll.ScrollableWidth <= 0) return;
        TabScroll.ScrollToHorizontalOffset(TabScroll.HorizontalOffset - e.Delta);
        e.Handled = true;
    }


    private long shieldBadgeShown = -1;

    /// <summary>Brave-style number on the club: blocked requests on this site, "99+" above 99, hidden at 0. Pops when it changes.</summary>
    private void UpdateShieldCountBadge(long count)
    {
        if (count == shieldBadgeShown) return;
        var grew = count > shieldBadgeShown && shieldBadgeShown >= 0;
        shieldBadgeShown = count;
        if (count <= 0) { ShieldCountBadge.Visibility = Visibility.Collapsed; return; }
        ShieldCountText.Text = count > 99 ? "99+" : count.ToString(System.Globalization.CultureInfo.CurrentCulture);
        ShieldCountBadge.Visibility = Visibility.Visible;
        if (grew && MotionEnabled)
        {
            var pop = new System.Windows.Media.Animation.DoubleAnimation(1.25, 1, TimeSpan.FromMilliseconds(220))
            { EasingFunction = new System.Windows.Media.Animation.QuadraticEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut } };
            ShieldCountScale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
            ShieldCountScale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
        }
    }
}
