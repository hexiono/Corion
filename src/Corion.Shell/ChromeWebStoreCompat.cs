using CefSharp;

namespace Corion.Shell;

/// <summary>
/// QA COR-033: the Chrome Web Store refused installs ("Switch to Chrome") although
/// Corion's engine has the store install API (chrome.webstorePrivate) and the store
/// reports extensions as installable. The store only checks for the "Google Chrome"
/// brand in navigator.userAgentData. Corion adds that brand on chromewebstore.google.com
/// pages only; every other site keeps seeing Corion's normal Chromium brands. Installs
/// still go through Chromium's own "Add extension?" confirmation (tested 28 Nov 2026:
/// Dark Reader installed and enabled).
/// </summary>
internal static class ChromeWebStoreCompat
{
    internal const string StoreHost = "chromewebstore.google.com";

    internal static bool IsStore(string? address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps &&
        string.Equals(uri.Host, StoreHost, StringComparison.OrdinalIgnoreCase);

    // Adds {brand: "Google Chrome"} with Chromium's version to brands and to the high-entropy
    // brand lists. Leaves everything else (version, platform, user agent string) as it is.
    internal const string Script =
        "(()=>{try{const u=navigator.userAgentData;if(!u||u.brands.some(b=>b.brand==='Google Chrome'))return;" +
        "const proto=Object.getPrototypeOf(u);const base=u.brands.map(b=>({brand:b.brand,version:b.version}));" +
        "const v=(base.find(b=>b.brand==='Chromium')||{version:'156'}).version;const brands=[...base,{brand:'Google Chrome',version:v}];" +
        "Object.defineProperty(proto,'brands',{get:()=>brands.map(b=>({...b})),configurable:true});" +
        "const ghev=proto.getHighEntropyValues;proto.getHighEntropyValues=function(h){return ghev.call(this,h).then(r=>{" +
        "if(r.brands)r.brands=brands.map(b=>({...b}));if(r.fullVersionList){const c=r.fullVersionList.find(b=>b.brand==='Chromium');" +
        "r.fullVersionList=[...r.fullVersionList,{brand:'Google Chrome',version:c?c.version:v}]}return r})}}catch(e){}})();";

    internal static void OnFrameLoadStart(object? sender, FrameLoadStartEventArgs e)
    {
        try
        {
            if (e.Frame is { IsValid: true } frame && IsStore(e.Url)) frame.ExecuteJavaScriptAsync(Script, "corion://store-compat", 1);
        }
        catch (ObjectDisposedException) { }
    }
}
