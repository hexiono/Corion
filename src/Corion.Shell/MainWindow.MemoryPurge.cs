using CefSharp;

namespace Corion.Shell;

public partial class MainWindow
{
    private bool memoryPurgeBusy;

    /// <summary>
    /// Idle purge (see ElasticMemoryCap): DevTools' simulated memory pressure reaches the browser process and every
    /// page and GPU process, whichever tab sends it, so one live tab is enough.
    /// </summary>
    internal async void RequestMemoryPurge()
    {
        if (Environment.GetEnvironmentVariable("CORION_PURGE_TRACE") == "1") CrashLog.Write("Idle purge requested", details: $"closed={closed} busy={memoryPurgeBusy} tabs={tabs.Count}");
        if (closed || memoryPurgeBusy) return;
        var browser = activeTab?.Browser ?? tabs.Select(tab => tab.Browser).FirstOrDefault(candidate => candidate.IsBrowserInitialized);
        if (browser is null || !browser.IsBrowserInitialized || browser.IsDisposed) return;
        memoryPurgeBusy = true;
        try
        {
            // Sent through a DevTools client, never with message id 0: CEF numbers id-0 messages itself, which puts
            // the tab's shared counter ahead of CefSharp's, and every later DevToolsClient command on that tab
            // (page bridge, script results, Shield) then fails with "MessageId doesn't match" (found 27 Nov).
            using var client = browser.GetDevToolsClient();
            await client.Memory.SimulatePressureNotificationAsync(CefSharp.DevTools.Memory.PressureLevel.Critical).WaitAsync(TimeSpan.FromSeconds(5));
            if (Environment.GetEnvironmentVariable("CORION_PURGE_TRACE") == "1") CrashLog.Write("Idle purge sent");
        }
        catch (Exception error) when (error is TimeoutException or ObjectDisposedException or InvalidOperationException or CefSharp.DevTools.DevToolsClientException)
        {
            if (Environment.GetEnvironmentVariable("CORION_PURGE_TRACE") == "1") CrashLog.Write("Idle purge failed", error);
        }
        finally { memoryPurgeBusy = false; }
    }
}
