using System.Text.Json;
using CefSharp.Wpf.HwndHost;

namespace Corion.Shell;

public partial class MainWindow
{
    private sealed record HomepageSuggestionRow(string Id, string Kind, string Text, string Description, string? Icon,
        string? DestinationAddress = null);
    private sealed class HomepageSuggestionRequest(ChromiumWebBrowser browser, string documentId,
        string requestId, string query, string endpoint)
    {
        internal ChromiumWebBrowser Browser { get; } = browser;
        internal string DocumentId { get; } = documentId;
        internal string RequestId { get; } = requestId;
        internal string Query { get; } = query;
        internal string Endpoint { get; } = endpoint;
        internal CancellationTokenSource Cancellation { get; } = new();
        internal IReadOnlyList<HomepageSuggestionRow> Rows { get; set; } = [];
    }

    private readonly Dictionary<BrowserTab, HomepageSuggestionRequest> homepageSuggestionRequests = [];

    private bool IsHomepageSuggestionDocument(BrowserTab tab, ChromiumWebBrowser browser, string documentId) =>
        IsShortcutIconDocument(tab, browser, documentId) && activeTab == tab && IsActive &&
        !tab.IsDormant && !tab.IsTransferring;

    private void HandleHomepageSuggestionMessage(BrowserTab tab, ChromiumWebBrowser browser,
        string type, IDictionary<string, object> message)
    {
        // The main-frame routing check lives in the CEF callback. Copy only
        // bounded scalar values here; never capture that callback's frame.
        if (!message.TryGetValue("documentId", out var documentValue) || documentValue is not string documentId ||
            documentId.Length is 0 or > 80 ||
            !message.TryGetValue("requestId", out var requestValue) || requestValue is not string requestId ||
            requestId.Length is 0 or > 80) return;
        if (type == "corion.home.suggestions.cancel")
        {
            QueueUi(() =>
            {
                if (IsCurrentBrowser(tab, browser) && homepageSuggestionRequests.TryGetValue(tab, out var request) &&
                    request.Browser == browser && request.DocumentId == documentId && request.RequestId == requestId)
                    CancelHomepageSuggestions(tab);
            });
            return;
        }
        if (type is not ("corion.home.suggestions.request" or "corion.home.suggestions.submit") ||
            !message.TryGetValue("query", out var queryValue) || queryValue is not string input ||
            input.Length is 0 or > 2048 || input.Any(char.IsControl)) return;
        var query = input.Trim();
        if (query.Length == 0) return;
        var selectedId = message.TryGetValue("selectedId", out var selectedValue) && selectedValue is string selected &&
            selected.Length <= 80 ? selected : string.Empty;
        QueueUi(() =>
        {
            if (!IsHomepageSuggestionDocument(tab, browser, documentId)) return;
            if (type == "corion.home.suggestions.submit")
            {
                if (!homepageSuggestionRequests.TryGetValue(tab, out var current) || current.Browser != browser ||
                    current.DocumentId != documentId || current.RequestId != requestId || current.Query != query ||
                    current.Endpoint != settings.Current.SearchEndpoint) return;
                string? target = null;
                var submittedQuery = query;
                if (selectedId.Length > 0)
                {
                    var row = current.Rows.FirstOrDefault(candidate => candidate.Id == selectedId);
                    if (row is null) return;
                    if (row.Kind == "website") target = row.DestinationAddress;
                    else submittedQuery = row.Text;
                }
                // Search rows always search, even when their text resembles a URL.
                var isWebsite = target is not null;
                target ??= settings.Current.SearchEndpoint.Replace("{query}", Uri.EscapeDataString(submittedQuery), StringComparison.Ordinal);
                CancelHomepageSuggestions(tab);
                RememberSubmittedSearch(tab, isWebsite ? target : submittedQuery, forceSearch: !isWebsite);
                Navigate(tab, target);
                return;
            }
            RemoveHomepageSuggestionRequest(tab);
            var request = new HomepageSuggestionRequest(browser, documentId, requestId, query, settings.Current.SearchEndpoint);
            homepageSuggestionRequests[tab] = request;
            request.Rows = BuildHomepageSuggestionRows(tab, request, []);
            SendHomepageSuggestions(tab, request);
            if (!tab.IsPrivate && OnlineSearchSuggestionsEnabled && SearchSuggestionService.CanRequest(query, request.Endpoint))
                _ = FetchHomepageSuggestionsAsync(tab, request);
        });
    }

    private IReadOnlyList<HomepageSuggestionRow> BuildHomepageSuggestionRows(BrowserTab tab,
        HomepageSuggestionRequest request, IReadOnlyList<SearchCompletion> completions)
    {
        var rows = new List<HomepageSuggestionRow>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? Icon(string text)
        {
            if (!tab.IsPrivate) return EncodeShortcutIcon(SuggestionIcons.ForQuery(text, services.Favicons));
            var address = SuggestionIcons.SiteAddress(text);
            return address is null ? null : EncodeShortcutIcon(SuggestionIcons.BundledWebsiteIcon(address) ??
                services.Favicons.GetCached(address, true, tab.Session.SessionId));
        }
        foreach (var site in WebsiteSuggestions.Match(request.Query))
        {
            var id = "website-" + site.BareHost;
            rows.Add(new(id, "website", site.Name, site.BareHost + " · Website", Icon(site.Address), site.Address));
        }
        rows.Add(new("query", "search", request.Query, "Search with " + NavigationRouter.SearchProviderName(request.Endpoint), Icon(request.Query)));
        seen.Add(request.Query);
        foreach (var completion in completions)
        {
            if (rows.Count >= 8) break;
            if (!seen.Add(completion.Query)) continue;
            // Stable IDs let a late provider response preserve a highlighted row.
            var id = "search-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(completion.Query)))[..24];
            rows.Add(new(id, "search", completion.Query, completion.Description, Icon(completion.Query)));
        }
        return rows;
    }

    private async Task FetchHomepageSuggestionsAsync(BrowserTab tab, HomepageSuggestionRequest request)
    {
        var token = request.Cancellation.Token;
        try
        {
            await Task.Delay(200, token);
            if (!IsCurrentHomepageSuggestionRequest(tab, request) || tab.IsPrivate || !OnlineSearchSuggestionsEnabled) return;
            var results = await searchSuggestions.GetAsync(request.Query, request.Endpoint, token);
            if (token.IsCancellationRequested || !IsCurrentHomepageSuggestionRequest(tab, request) ||
                tab.IsPrivate || !OnlineSearchSuggestionsEnabled) return;
            request.Rows = BuildHomepageSuggestionRows(tab, request, results);
            SendHomepageSuggestions(tab, request);
        }
        catch (OperationCanceledException) { }
    }

    private bool IsCurrentHomepageSuggestionRequest(BrowserTab tab, HomepageSuggestionRequest request) =>
        !request.Cancellation.IsCancellationRequested && IsHomepageSuggestionDocument(tab, request.Browser, request.DocumentId) &&
        settings.Current.SearchEndpoint == request.Endpoint &&
        homepageSuggestionRequests.TryGetValue(tab, out var current) && ReferenceEquals(current, request);

    private void SendHomepageSuggestions(BrowserTab tab, HomepageSuggestionRequest request)
    {
        if (!IsCurrentHomepageSuggestionRequest(tab, request)) return;
        var payload = JsonSerializer.Serialize(new
        {
            documentId = request.DocumentId, requestId = request.RequestId, query = request.Query,
            rows = request.Rows.Select(row => new { id = row.Id, kind = row.Kind, text = row.Text,
                description = row.Description, icon = row.Icon })
        });
        ExecuteDashboardScript(tab, "window.corionDashboard?.receiveHomeSuggestions(" + payload + ");", request.DocumentId);
    }

    private void RemoveHomepageSuggestionRequest(BrowserTab tab)
    {
        if (!homepageSuggestionRequests.Remove(tab, out var request)) return;
        request.Cancellation.Cancel();
        request.Cancellation.Dispose();
    }

    private void CancelHomepageSuggestions(BrowserTab? tab = null, bool clearCache = false)
    {
        foreach (var item in homepageSuggestionRequests.Where(item => tab is null || item.Key == tab).ToArray())
        {
            var payload = JsonSerializer.Serialize(new { documentId = item.Value.DocumentId, requestId = item.Value.RequestId });
            ExecuteDashboardScript(item.Key, "window.corionDashboard?.dismissHomeSuggestions(" + payload + ");", item.Value.DocumentId);
            RemoveHomepageSuggestionRequest(item.Key);
        }
        if (clearCache) searchSuggestions.Clear();
    }
}
