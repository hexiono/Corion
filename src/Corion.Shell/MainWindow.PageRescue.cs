using CefSharp;
using CefSharp.Wpf.HwndHost;

namespace Corion.Shell;

// When Chromium ends a page's process ("Aw, Snap"). A page killed for a bad message (2 Dec 2026, YouTube signed in:
// "Incorrect url origin") is loaded again by itself, first without Shield's page scripts, then without Shield.
public partial class MainWindow
{
    private void PageEnded(ChromiumWebBrowser browser, CefTerminationStatus status, int code, string words)
    {
        QueueUi(() =>
        {
            if (closed || tabs.FirstOrDefault(entry => entry.Browser == browser) is not { } tab || tab.IsBurning || tab.BrowserClosing) return;
            var bad = code == 3 || words.Contains("BAD_MESSAGE", StringComparison.OrdinalIgnoreCase);
            var before = PageRescue.Level(tab.Address);
            // Host only: the full address never goes into the log.
            CrashLog.Write("Page process ended", details: status + ", code " + code + " " + words + "; " + (TrackerProtection.GetSiteKey(tab.Address) ?? "internal page") + "; rescue level " + before + "; Shield " + protection.GetSiteProtectionEnabled(tab.Address));
            if (!bad || before >= 2) return;
            var level = PageRescue.Worse(tab.Address);
            if (level > 2) return;
            Dispatcher.BeginInvoke(async () =>
            {
                await Task.Delay(400);
                if (closed || !tabs.Contains(tab) || tab.Browser != browser || browser.IsDisposed || !browser.IsBrowserInitialized) return;
                browser.Reload(ignoreCache: false);
                if (tab == activeTab) ShowTabNote(tab, "Loaded again", level == 1 ? "Chromium stopped this page. It now runs without Shield's page scripts; ads are still blocked." : "Chromium stopped this page again. Shield rests on this site until you restart Corion.");
            });
        });
    }
}
