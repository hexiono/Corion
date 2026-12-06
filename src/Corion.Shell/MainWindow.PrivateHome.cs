using System.Text.Json;
using CefSharp;
using CefSharp.Wpf.HwndHost;

namespace Corion.Shell;

public partial class MainWindow
{
    private void ReceivePrivateHomepageSearch(BrowserTab tab, ChromiumWebBrowser browser, IDictionary<string, object> message)
    {
        if (!message.TryGetValue("documentId", out var idValue) || idValue is not string documentId || documentId.Length is 0 or > 80 ||
            !message.TryGetValue("text", out var textValue) || textValue is not string text || text.Length is 0 or > 2048 || text.Any(char.IsControl)) return;
        QueueUi(() =>
        {
            if (!tab.IsPrivate || !IsCurrentBrowser(tab, browser) || tab.IsBurning || tab.IsDormant || tab.IsTransferring || activeTab != tab ||
                !IsPrivateStartPage(browser.Address) || browser is not TabWebBrowser view || view.Presentation.IsWaiting ||
                view.Presentation.DocumentId != documentId) return;
            var target = ResolveNavigation(text);
            // The existing private RequestContext stays attached to this tab.
            // No history, suggestion provider, or normal dashboard is consulted.
            if (target is not null) Navigate(tab, target);
        });
    }

    private void ApplyPrivateHomepagePreferences(BrowserTab tab)
    {
        if (!tab.IsPrivate || !IsCurrentBrowser(tab, tab.Browser) || !IsPrivateStartPage(tab.Browser.Address) ||
            !tab.Browser.CorionCanRunScripts() || tab.Browser is not TabWebBrowser view) return;
        var expected = JsonSerializer.Serialize(privateStartAddress);
        var id = JsonSerializer.Serialize(view.Presentation.DocumentId);
        var values = JsonSerializer.Serialize(new { provider = NavigationRouter.SearchProviderName(settings.Current.SearchEndpoint), contrast = settings.Current.UiContrast });
        tab.Browser.ExecuteScriptAsync("(() => { const expected=new URL(" + expected + "); const current=new URL(location.href); " +
            "if(current.protocol===expected.protocol&&current.hostname===expected.hostname&&decodeURIComponent(current.pathname).toLowerCase()===decodeURIComponent(expected.pathname).toLowerCase()" +
            "&&window.corionPresentation?.documentId===" + id + ")window.corionPrivate?.applyPreferences(" + values + "); })();");
    }
}
