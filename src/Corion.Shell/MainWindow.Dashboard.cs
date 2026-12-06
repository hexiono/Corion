using System.Text.Json;
using System.Windows;
using CefSharp;
using CefSharp.Wpf.HwndHost;

namespace Corion.Shell;

public partial class MainWindow
{
    private string? dashboardDocumentId;
    private string? dashboardPendingRequestId;
    private long dashboardRevision = -1;
    private readonly HashSet<BrowserTab> activeStartPageTabs = [];

    private void ResetDashboardContext()
    {
        dashboardDocumentId = dashboardPendingRequestId = null;
        dashboardRevision = -1;
        RetireInactiveShortcutMedia();
    }

    private bool ExecuteDashboardScript(BrowserTab tab, string script, string? documentId = null)
    {
        if (!IsCurrentBrowser(tab, tab.Browser) || tab.IsBurning || !tab.Browser.IsBrowserInitialized ||
            !IsNormalStartPage(tab.Browser.Address) || !tab.Browser.CorionCanRunScripts()) return false;
        try
        {
        // Navigation can race a script queued on CEF's renderer thread. Check
        // its document again when the script executes, not only when queued.
        var expectedAddress = JsonSerializer.Serialize(startPage.AbsoluteUri);
        var documentGuard = documentId is null ? string.Empty :
            " && window.corionPresentation?.documentId === " + JsonSerializer.Serialize(documentId);
        tab.Browser.ExecuteScriptAsync($"(() => {{ try {{ const current = new URL(window.location.href); " +
            $"const expected = new URL({expectedAddress}); " +
            "if (current.protocol === expected.protocol && current.hostname.toLowerCase() === expected.hostname.toLowerCase() && " +
            "decodeURIComponent(current.pathname).toLowerCase() === decodeURIComponent(expected.pathname).toLowerCase()" + documentGuard + ") " +
            $"{{ {script} }} }} catch (_) {{ }} }})();");
            return true;
        }
        catch (Exception error)
        {
            System.Diagnostics.Trace.TraceWarning("Dashboard command skipped: {0}", error.Message);
            return false;
        }
    }

    private void RefreshStartPageVisibility()
    {
        RefreshMusicWatchVisibility();
        RefreshModsVisibility();
        RetireInactiveShortcutMedia();
        var windowActive = !closed && IsVisible && IsActive && WindowState != WindowState.Minimized;
        var motion = MotionEnabled;
        // At most two retained panes are visible. A displayed homepage must
        // keep its clock current even while its split partner owns the toolbar.
        var visible = new[] { activeTab, splitLeft, splitRight }.OfType<BrowserTab>().Distinct()
            .Where(tab => windowActive && IsTabPresented(tab) && IsNormalStartPage(tab.Browser.Address)).ToArray();
        foreach (var previous in activeStartPageTabs.Where(tab => !visible.Contains(tab)).ToArray())
        {
            SetStartPageActivity(previous, false, motion);
            activeStartPageTabs.Remove(previous);
        }
        foreach (var tab in visible)
        {
            ExecuteDashboardScript(tab, "window.corionDashboard?.setShortcutOwner(" + (tab == activeTab ? "true" : "false") + ");",
                tab.Browser is TabWebBrowser ownerView ? ownerView.Presentation.DocumentId : null);
            ExecuteDashboardScript(tab, "window.corionDashboard?.setShortcutPower(" + (ShortcutOnBattery() ? "true" : "false") + ");",
                tab.Browser is TabWebBrowser powerView ? powerView.Presentation.DocumentId : null);
            if (SetStartPageActivity(tab, true, motion)) activeStartPageTabs.Add(tab);
            else activeStartPageTabs.Remove(tab);
        }
    }

    private bool SetStartPageActivity(BrowserTab tab, bool active, bool motion)
    {
        if (!IsCurrentBrowser(tab, tab.Browser) || tab.IsBurning || !tab.Browser.IsBrowserInitialized ||
            !tab.Browser.CorionCanRunScripts() || !IsNormalStartPage(tab.Browser.Address) ||
            tab.Browser is not TabWebBrowser view || view.Presentation.IsWaiting ||
            !SamePresentationAddress(tab.Browser.Address, view.Presentation.ExpectedAddress)) return false;
        var presentation = view.Presentation;
        var version = presentation.Version;
        if (presentation.TrySetHomepageActivity(version, active, motion) &&
            !ExecuteDashboardScript(tab, "window.corionDashboard?.setActive(" +
                (active ? "true" : "false") + ", " + (motion ? "true" : "false") + ");", presentation.DocumentId))
        {
            presentation.ResetHomepageActivity(version);
            return false;
        }
        return true;
    }

    private void SendDashboardCommand(BrowserTab tab, string method, string? argument = null)
    {
        var requestId = Guid.NewGuid().ToString("N");
        dashboardPendingRequestId = requestId;
        var arguments = argument is null ? string.Empty : argument + ", ";
        if (!ExecuteDashboardScript(tab, $"window.corionDashboard?.{method}({arguments}{JsonSerializer.Serialize(requestId)});"))
            dashboardPendingRequestId = null;
    }

    private void PublishDashboardPreferences(BrowserTab tab)
    {
        SendDashboardCommand(tab, "publishPreferences");
        ExecuteDashboardScript(tab, "window.corionDashboard?.requestNativeShortcuts();");
    }

    private void DismissDashboardPanels()
    {
        if (activeTab is { } tab) ExecuteDashboardScript(tab, "window.corionDashboard?.dismissPanels();");
    }

    private void UpdateDashboardAvailability()
    {
        var available = activeTab is { } tab && IsCurrentBrowser(tab, tab.Browser) &&
            !tab.IsBurning && tab.Browser.IsBrowserInitialized && IsNormalStartPage(tab.Browser.Address) &&
            tab.Browser is TabWebBrowser view && !view.Presentation.IsWaiting &&
            SamePresentationAddress(tab.Browser.Address, view.Presentation.ExpectedAddress) &&
            tab.Browser.CorionCanRunScripts();
        RefreshStartPageVisibility();
        if (available) return;
        ResetDashboardContext();
    }

    private void ReceiveDashboardPreferences(BrowserTab tab, ChromiumWebBrowser browser, IDictionary<string, object> message)
    {
        // Copy validated managed values inside the CEF callback; never retain its frame.
        if (!message.TryGetValue("documentId", out var documentValue) || documentValue is not string documentId ||
            documentId.Length is 0 or > 80 ||
            !message.TryGetValue("requestId", out var requestValue) || requestValue is not string requestId || requestId.Length > 64 ||
            !message.TryGetValue("revision", out var revisionValue) || !TryReadDashboardRevision(revisionValue, out var revision) ||
            !message.TryGetValue("wallpaper", out var wallpaperValue) || wallpaperValue is not string wallpaper ||
            wallpaper is not ("hunt" or "horse" or "boar") ||
            !message.TryGetValue("clockFont", out var fontValue) || fontValue is not string font ||
            font is not ("modern" or "mono" or "serif") ||
            !message.TryGetValue("quickbarPosition", out var positionValue) || positionValue is not string position ||
            position is not ("pos-center" or "pos-top-left" or "pos-bottom-left" or "pos-right")) return;
        QueueUi(() =>
        {
            if (activeTab != tab || !IsCurrentBrowser(tab, browser) || !IsNormalStartPage(browser.Address)) return;
            if (dashboardPendingRequestId is not null && requestId == dashboardPendingRequestId)
            {
                dashboardDocumentId = documentId;
                dashboardPendingRequestId = null;
            }
            else if (dashboardPendingRequestId is not null || requestId.Length != 0 ||
                documentId != dashboardDocumentId || revision <= dashboardRevision) return;
            dashboardRevision = revision;
            try
            {
                if (!tab.IsPrivate && !settings.HasSavedPreferences)
                {
                    double? dim = message.TryGetValue("backgroundDim", out var dimValue) ? dimValue switch
                    {
                        int number when number == 0 => 0,
                        long number when number == 0 => 0,
                        double number when double.IsFinite(number) && number is >= 0 and <= 0.85 => number,
                        _ => null
                    } : null;
                    settings.AdoptDashboardAppearance(font, position, dim);
                }
            }
            catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException or ArgumentException)
            {
                System.Diagnostics.Trace.TraceWarning("Dashboard appearance could not be migrated: {0}", error.Message);
            }
            UpdateDashboardAvailability();
        });
    }

    private static bool TryReadDashboardRevision(object value, out long revision)
    {
        revision = value switch
        {
            int number when number >= 0 => number,
            long number when number >= 0 && number <= 9007199254740991 => number,
            double number when double.IsFinite(number) && number >= 0 && number <= 9007199254740991 &&
                number == Math.Truncate(number) => (long)number,
            _ => -1
        };
        return revision >= 0;
    }
}
