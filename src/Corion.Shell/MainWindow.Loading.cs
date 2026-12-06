using System.IO;
using System.Text.Json;
using System.Windows;
using CefSharp;
using CefSharp.Handler;
using CefSharp.Wpf.HwndHost;

namespace Corion.Shell;

public partial class MainWindow
{
    private string ErrorPageAddress => new Uri(Path.Combine(AppContext.BaseDirectory, "Pages", "error.html")).AbsoluteUri;
    private bool IsErrorPage(string? address) => SameLocalPage(address, ErrorPageAddress);

    private void ShowNavigationError(BrowserTab tab, ChromiumWebBrowser browser, string address, CefErrorCode code)
    {
        if (!IsCurrentBrowser(tab, browser) || tab.IsBurning || IsErrorPage(address) ||
            !Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return;
        tab.FailedAddress = address;
        tab.ErrorDocumentId = Guid.NewGuid().ToString("N");
        tab.IsLoading = false;
        var parameters = "token=" + tab.ErrorDocumentId + "&url=" + Uri.EscapeDataString(address) +
            "&code=" + Uri.EscapeDataString(code.ToString());
        Navigate(tab, ErrorPageAddress + "#" + parameters);
    }

    private void ReceiveErrorRetry(BrowserTab tab, ChromiumWebBrowser browser, string address,
        IDictionary<string, object> message)
    {
        if (!IsErrorPage(address) || !message.TryGetValue("token", out var value) || value is not string token) return;
        QueueUi(() =>
        {
            if (!IsCurrentBrowser(tab, browser) || !IsErrorPage(browser.Address) ||
                tab.ErrorDocumentId != token || tab.IsBurning || clearingBrowsingData) return;
            RetryNavigation(tab);
        });
    }

    private bool IsHomepageTab(BrowserTab tab) => IsStartPage(tab.PendingAddress ??
        (IsBootstrapAddress(tab.Browser.Address) ? tab.Address : tab.Browser.Address));

    // CEF invokes this on its own UI thread. Only immutable URI data is read;
    // do not inspect WPF controls or the managed tab collection here.
    private bool CancelHomepageReload(string address, TransitionType transition) =>
        (transition & TransitionType.SourceMask) == TransitionType.Reload &&
        !transition.HasFlag(TransitionType.ForwardBack) && IsStartPage(address);

    private void RefreshReloadAvailability()
    {
        var tab = activeTab;
        var available = tab is not null && !closed && !clearingBrowsingData &&
            !tab.BrowserClosing && !tab.Browser.IsDisposed && !tab.IsBurning && !tab.IsTransferring;
        var homepage = available && IsHomepageTab(tab!);
        ReloadButton.IsEnabled = available && tab!.InitializationComplete && !homepage;
        ReloadButton.ToolTip = homepage ? "Refresh is disabled on the homepage" : "Reload (F5 / Ctrl+R)";
    }

    private void RetryNavigation(BrowserTab tab, bool ignoreCache = false)
    {
        if (closed || clearingBrowsingData || !tabs.Contains(tab) || tab.BrowserClosing || tab.Browser.IsDisposed || tab.IsBurning || tab.IsTransferring) return;
        if (IsHomepageTab(tab)) return;
        if (tab.FailedAddress is { } address && IsErrorPage(tab.Browser.Address)) Navigate(tab, address);
        else if (tab.InitializationComplete && !tab.BrowserClosing && !tab.IsBurning) tab.Browser.Reload(ignoreCache);
    }

    private void ReloadCurrent(object sender, RoutedEventArgs e)
    {
        if (activeTab is { } tab && !clearingBrowsingData) RetryNavigation(tab);
    }

    private sealed class HomepageMenuHandler(Func<string?, bool> isHomepage) : ContextMenuHandler
    {
        protected override void OnBeforeContextMenu(IWebBrowser chromiumWebBrowser, IBrowser browser,
            IFrame frame, IContextMenuParams parameters, IMenuModel model)
        {
            if (!isHomepage(parameters.PageUrl)) return;
            model.Remove(CefMenuCommand.Reload);
            model.Remove(CefMenuCommand.ReloadNoCache);
        }

        protected override bool OnContextMenuCommand(IWebBrowser chromiumWebBrowser, IBrowser browser,
            IFrame frame, IContextMenuParams parameters, CefMenuCommand commandId, CefEventFlags eventFlags) =>
            commandId is CefMenuCommand.Reload or CefMenuCommand.ReloadNoCache && isHomepage(parameters.PageUrl);
    }

    private void RefreshPrivateIndicator()
    {
        // 5.0 The new age: a private window says so next to the window buttons (private tabs keep their badge).
        PrivateContextLabel.Visibility = IsPrivateWindow ? Visibility.Visible : Visibility.Collapsed;
        PrivateContextLabel.Text = IsPrivateWindow ? "Private window" : "Private tab";
        PrivateContextLabel.FontWeight = FontWeights.SemiBold;
        PrivateContextLabel.ToolTip = "Private browsing: history, saved logins and tab thumbnails are not recorded.";
    }
}
