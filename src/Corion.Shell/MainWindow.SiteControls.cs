using System.Windows;
using CefSharp;

namespace Corion.Shell;

public partial class MainWindow
{
    internal void OpenSiteControls()
    {
        if (IsShellClosed || clearingBrowsingData) return;
        CloseAllPopups();
        var tab = activeTab;
        var browser = tab?.Browser as TabWebBrowser;
        var scope = tab is null || browser is null ? null : SiteDataClearScope.Capture(browser.Address,
            tab.Session.Context, tab.IsPrivate ? tab.Session.SessionId : null, browser.NativeNavigationVersion);
        if (tab is null || browser is null || scope is null)
        {
            new SiteControlsWindow(this).Show(); return;
        }
        bool Current() => !IsShellClosed && !clearingBrowsingData && ReferenceEquals(activeTab, tab) &&
            IsCurrentBrowser(tab, browser) && !tab.Session.Context.IsDisposed &&
            scope.IsCurrent(browser.Address, tab.Session.Context, tab.IsPrivate ? tab.Session.SessionId : null, browser.NativeNavigationVersion);
        async Task ClearSiteData()
        {
            if (!Current()) throw new InvalidOperationException("The page changed. No clear request was sent.");
            var requestContext = browser.RequestContext;
            if (requestContext is null || !requestContext.IsSame(tab.Session.Context))
                throw new InvalidOperationException("The website's browsing context changed. No clear request was sent.");
            using var client = browser.GetDevToolsClient();
            // A page-scoped DevTools client operates on this browser's request context, including private sessions.
            // https://chromedevtools.github.io/devtools-protocol/tot/Storage/#method-clearDataForOrigin
            var response = await client.Storage.ClearDataForOriginAsync(scope.Origin,
                "cookies,local_storage,indexeddb,cache_storage,service_workers,websql,file_systems");
            if (!response.Success) throw new InvalidOperationException("Chromium could not confirm that site data was cleared.");
        }
        new SiteControlsWindow(this, scope.Origin, tab.Favicon, tab.IsPrivate, Current,
            reviewPermissions: OpenSitePermissions, clearSiteData: ClearSiteData, reload: () => browser.Reload()).Show();
    }
}
