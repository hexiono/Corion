using CefSharp;

namespace Corion.Shell;

/// <summary>
/// Shield on every search engine (28 Nov 2026). Brave Search and DuckDuckGo were
/// already clean, but Google and Bing put their sponsored results into the page from
/// their own domains, which the filter lists didn't hide (measured: "buy laptop" showed
/// 12 ad blocks on Google, 8 on Bing). This adds one small stylesheet with each engine's
/// sponsored-result containers, only on that engine's result pages and only while Shield
/// is on for the site. Organic results and the rest of the web are untouched.
/// </summary>
internal static class SearchAdShield
{
    private sealed record Engine(Func<Uri, bool> Matches, string Selectors);

    private static readonly Engine[] Engines =
    [
        // Google (any country domain): top/bottom text ads, shopping units, ad slots.
        new(uri => IsGoogle(uri.Host) && uri.AbsolutePath.StartsWith("/search", StringComparison.Ordinal),
            "#tads,#tadsb,#bottomads,#tvcap,div[data-text-ad],div[data-ta-slot],.commercial-unit-desktop-top," +
            ".commercial-unit-desktop-rhs,.cu-container,.pla-unit,[aria-label=\"Ads\"]"),
        // Bing: ad blocks in the main list and the sidebar.
        new(uri => HostIs(uri.Host, "bing.com") && uri.AbsolutePath.StartsWith("/search", StringComparison.OrdinalIgnoreCase),
            "li.b_ad,.b_ad,.b_adTop,.b_adBottom,.b_adLastChild,.pa_sb,.b_spa_adblock,.ad_sc"),
        // DuckDuckGo (already clean through the lists; kept so a list change can't bring them back).
        new(uri => HostIs(uri.Host, "duckduckgo.com"),
            "[data-testid=\"ad\"],li[data-layout=\"ad\"],.result--ad,.module--carousel-products"),
        // Brave Search (no ads today).
        new(uri => HostIs(uri.Host, "search.brave.com"), "[data-type=\"ad\"],.ad-snippet"),
        // Engines reachable through !notes.
        new(uri => HostIs(uri.Host, "search.yahoo.com"), ".searchCenterTopAds,.searchCenterBottomAds,.searchRightTopAds,.searchRightBottomAds"),
        new(uri => HostIs(uri.Host, "ecosia.org"), "[data-test-id=\"ad-result\"],.ad-result,.result--ad"),
        new(uri => HostIs(uri.Host, "startpage.com"), ".sponsored-results,#gcsa-top,#gcsa-bottom,.gcsa"),
    ];

    private static bool HostIs(string host, string domain) =>
        host.Equals(domain, StringComparison.OrdinalIgnoreCase) || host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase);

    private static bool IsGoogle(string host)
    {
        var labels = host.ToLowerInvariant().Split('.');
        // google.com, www.google.ba, google.co.uk ... but not mail.google.com or docs.google.com
        var index = Array.IndexOf(labels, "google");
        return index >= 0 && (index == 0 || index == 1 && labels[0] == "www") && labels.Length - index is 2 or 3;
    }

    /// <summary>The hide rules for this address, or null when it isn't a search results page.</summary>
    internal static string? SelectorsFor(string? address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
            ? Engines.FirstOrDefault(engine => engine.Matches(uri))?.Selectors : null;

    internal static string Script(string selectors) =>
        "(()=>{const css=" + System.Text.Json.JsonSerializer.Serialize(selectors + "{display:none!important}") + ";" +
        "const add=()=>{if(document.getElementById('corion-search-ads'))return true;const root=document.head||document.documentElement;if(!root)return false;" +
        "const s=document.createElement('style');s.id='corion-search-ads';s.textContent=css;root.appendChild(s);return true};" +
        "if(!add()){const o=new MutationObserver(()=>{if(add())o.disconnect()});o.observe(document,{childList:true,subtree:true})}})();";

    internal static void Apply(FrameLoadStartEventArgs e, TrackerProtection protection, string? privateSessionId)
    {
        try
        {
            if (e.Frame is not { IsValid: true, IsMain: true } frame) return;
            if (SelectorsFor(e.Url) is not { } selectors) return;
            if (!protection.GetSiteProtectionEnabled(e.Url, privateSessionId)) return; // Shield off here: show the page as it is
            frame.ExecuteJavaScriptAsync(Script(selectors), "corion://shield-search", 1);
        }
        catch (ObjectDisposedException) { }
    }
}
