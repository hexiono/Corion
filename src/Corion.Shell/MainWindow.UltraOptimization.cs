using System.Globalization;
using CefSharp;

namespace Corion.Shell;

// Ultra Optimisation: shorter tab sleep plus a per-tab page-memory limit.
public partial class MainWindow
{
    // A tab must be in the background at least this long before the memory limit can put it to sleep.
    private static readonly TimeSpan MemoryLimitIdle = TimeSpan.FromMinutes(1);
    private DateTime lastPanelMeasureUtc;
    private bool panelMeasureRunning;

    private bool SleepSweepEnabled => settings.Current.HibernationMinutes > 0 || settings.Current.TabMemoryLimitMb > 0;

    private bool IdleLongEnough(DateTime lastActive) => settings.Current.HibernationMinutes > 0 &&
        DateTime.UtcNow - lastActive >= TimeSpan.FromMinutes(settings.Current.HibernationMinutes);

    /// <summary>Reads the page's JavaScript heap (Chromium's performance.memory). Memory only.</summary>
    private async Task<long?> MeasureTabHeapAsync(BrowserTab tab)
    {
        if (!CanUsePageTools(tab) || !tab.Browser.CorionCanRunScripts()) return null;
        var browser = tab.Browser;
        try
        {
            var response = await browser.CorionEvaluateAsync("(() => { const m = performance.memory; return m ? m.usedJSHeapSize : -1; })()",
                timeout: TimeSpan.FromSeconds(1));
            if (!ReferenceEquals(tab.Browser, browser) || !response.Success || response.Result is null) return null;
            var bytes = Convert.ToInt64(response.Result, CultureInfo.InvariantCulture);
            if (bytes < 0) return null;
            tab.JsHeapBytes = bytes;
            return bytes;
        }
        catch (Exception error) when (IsPageScriptFailure(error) || error is FormatException or InvalidCastException or OverflowException) { return null; }
    }

    /// <summary>The performance panel shows page memory per tab; refresh it at most every 5 seconds.</summary>
    private async void MeasureAwakeTabsSoon()
    {
        if (panelMeasureRunning || DateTime.UtcNow - lastPanelMeasureUtc < TimeSpan.FromSeconds(5)) return;
        panelMeasureRunning = true; lastPanelMeasureUtc = DateTime.UtcNow;
        try { foreach (var tab in tabs.ToArray()) if (!tab.IsDormant) await MeasureTabHeapAsync(tab); }
        finally { panelMeasureRunning = false; }
    }
}
