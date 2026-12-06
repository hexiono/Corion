using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace Corion.Shell;

internal sealed record SearchCompletion(string Query, string Description = "");

/// <summary>Bounded, cookie-free provider autocomplete; no browsing history or disk writes.</summary>
internal sealed class SearchSuggestionService : IDisposable
{
    private readonly HttpClient client = new(new HttpClientHandler
    {
        UseCookies = false, AllowAutoRedirect = false,
        AutomaticDecompression = DecompressionMethods.All, MaxConnectionsPerServer = 2
    }) { Timeout = TimeSpan.FromSeconds(2), MaxResponseContentBufferSize = 64 * 1024 };
    private readonly object cacheLock = new();
    private readonly Dictionary<(string Provider, string Query), CacheEntry> cache = [];
    private int cacheGeneration;
    private sealed record CacheEntry(DateTimeOffset Created, SearchCompletion[] Results);

    internal static bool CanRequest(string query, string endpoint) =>
        query.Length is >= 2 and <= 160 && !query.Any(char.IsControl) &&
        query.IndexOfAny(['@', '\\', ':', '=']) < 0 && !query.StartsWith('/') &&
        NavigationRouter.IsSearch(query, endpoint) && SuggestionEndpoint(endpoint) is not null;

    private static string? SuggestionEndpoint(string endpoint) => endpoint switch
    {
        var value when value == NavigationRouter.DefaultSearchTemplate => "https://search.brave.com/api/suggest?rich=true&q=",
        NavigationRouter.DuckDuckGoSearchTemplate => "https://duckduckgo.com/ac/?type=list&q=",
        NavigationRouter.GoogleSearchTemplate => "https://suggestqueries.google.com/complete/search?client=chrome&q=",
        _ => null
    };

    public async Task<IReadOnlyList<SearchCompletion>> GetAsync(string query, string endpoint, CancellationToken cancellation)
    {
        if (!CanRequest(query, endpoint)) return [];
        cancellation.ThrowIfCancellationRequested();
        var key = (endpoint, query.ToUpperInvariant());
        int generation;
        lock (cacheLock)
        {
            generation = cacheGeneration;
            if (cache.TryGetValue(key, out var entry) && DateTimeOffset.UtcNow - entry.Created < TimeSpan.FromMinutes(5))
                return entry.Results;
        }
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, SuggestionEndpoint(endpoint) + Uri.EscapeDataString(query));
            request.Headers.Accept.ParseAdd("application/json");
            request.Headers.UserAgent.ParseAdd("Corion/" + ReleaseInfo.Number);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellation).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return [];
            var json = await response.Content.ReadAsStringAsync(cancellation).ConfigureAwait(false);
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 12 });
            var root = document.RootElement;
            // OpenSearch arrays (Brave/Google/DDG type=list) and DDG object arrays.
            var values = root.ValueKind == JsonValueKind.Array && root.GetArrayLength() > 1 &&
                root[1].ValueKind == JsonValueKind.Array ? root[1] : root;
            if (values.ValueKind != JsonValueKind.Array) return [];
            var results = new List<SearchCompletion>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var value in values.EnumerateArray())
            {
                var text = value.ValueKind == JsonValueKind.String ? value.GetString() :
                    StringProperty(value, "q") ?? StringProperty(value, "phrase") ?? StringProperty(value, "query");
                if (text is null) continue;
                text = text.Trim();
                // These are text suggestions, never scripts or provider-supplied navigation URLs.
                if (text.Length is 0 or > 200 || text.Any(char.IsControl) || !seen.Add(text)) continue;
                var target = NavigationRouter.Resolve(text, endpoint);
                if (target is null || !NavigationRouter.IsSearch(text, endpoint) &&
                    (!Uri.TryCreate(target, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http") ||
                     uri.UserInfo.Length > 0)) continue;
                var description = StringProperty(value, "desc") ?? string.Empty;
                if (description.Length > 160 || description.Any(char.IsControl)) description = string.Empty;
                results.Add(new SearchCompletion(text, description));
                if (results.Count == 12) break;
            }
            cancellation.ThrowIfCancellationRequested();
            var snapshot = results.ToArray();
            lock (cacheLock)
            {
                if (generation != cacheGeneration || cancellation.IsCancellationRequested) return snapshot;
                if (cache.Count >= 64 && !cache.ContainsKey(key)) cache.Remove(cache.MinBy(item => item.Value.Created).Key);
                cache[key] = new(DateTimeOffset.UtcNow, snapshot);
            }
            return snapshot;
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or JsonException or
            System.IO.IOException or ObjectDisposedException or InvalidOperationException or ArgumentException)
        {
            // A provider failure leaves local choices available. Never log typed queries or response bodies.
            return [];
        }
    }

    private static string? StringProperty(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var property) &&
        property.ValueKind == JsonValueKind.String ? property.GetString() : null;

    public void Clear() { lock (cacheLock) { cacheGeneration++; cache.Clear(); } }
    public void Dispose() { client.Dispose(); Clear(); }
}
