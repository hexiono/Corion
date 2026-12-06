using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace Corion.Shell;

public static class NavigationRouter
{
    public const string DefaultSearchEndpoint = "https://search.brave.com/search?q={0}";
    internal const string LegacySearchTemplate = "https://search.corion.network/?q={query}";
    public static readonly string DefaultSearchTemplate = DefaultSearchEndpoint.Replace("{0}", "{query}", StringComparison.Ordinal);
    public const string DuckDuckGoSearchTemplate = "https://duckduckgo.com/?q={query}";
    public const string BingSearchTemplate = "https://www.bing.com/search?q={query}";
    public const string GoogleSearchTemplate = "https://www.google.com/search?q={query}";

    public static string SearchProviderName(string template) => template switch
    {
        var value when value == DefaultSearchTemplate => "Brave",
        DuckDuckGoSearchTemplate => "DuckDuckGo",
        GoogleSearchTemplate => "Google",
        BingSearchTemplate => "Bing",
        _ => "your search provider"
    };

    public static bool IsSearch(string input, string? searchEndpoint = null)
    {
        var value = input?.Trim();
        if (string.IsNullOrEmpty(value)) return false;
        var destination = Resolve(value, searchEndpoint);
        return destination is not null && string.Equals(destination,
            (searchEndpoint ?? DefaultSearchTemplate).Replace("{query}", Uri.EscapeDataString(value), StringComparison.Ordinal),
            StringComparison.Ordinal);
    }

    public static string? Resolve(string input, string? searchEndpoint = null)
    {
        var value = input?.Trim();
        if (string.IsNullOrEmpty(value)) return null;

        // Corion !notes: "!yt cats" or "cats !yt" goes straight to that site's search.
        if (SearchNotes.Resolve(value) is { } noted) return noted;

        // A host with a port can also look like a URI scheme (localhost:8080).
        if (TryResolveBareAddress(value, out var address)) return address;

        if (TryGetScheme(value, out var scheme))
        {
            switch (scheme.ToLowerInvariant())
            {
                case "http":
                case "https":
                    return Uri.TryCreate(value, UriKind.Absolute, out var webUri) &&
                        webUri.Host.Length > 0 &&
                        (webUri.Scheme == Uri.UriSchemeHttp || webUri.Scheme == Uri.UriSchemeHttps)
                        ? webUri.AbsoluteUri : null;
                case "about":
                case "file":
                    return Uri.TryCreate(value, UriKind.Absolute, out var browserUri) &&
                        string.Equals(browserUri.Scheme, scheme, StringComparison.OrdinalIgnoreCase)
                        ? browserUri.AbsoluteUri : null;
                case "javascript":
                case "data":
                case "vbscript":
                case "mailto":
                case "tel":
                case "sms":
                case "ftp":
                case "ftps":
                case "sftp":
                case "ssh":
                case "ws":
                case "wss":
                case "blob":
                case "intent":
                case "chrome":
                case "chrome-extension":
                case "edge":
                    return null;
                case "view-source":
                    // Page source of a web page, e.g. view-source:https://example.com (QA COR-021).
                    // Only http/https targets; the inner address goes through the same checks.
                    var inner = value[(value.IndexOf(':') + 1)..].Trim();
                    return Uri.TryCreate(inner, UriKind.Absolute, out var sourceUri) && sourceUri.Host.Length > 0 &&
                        (sourceUri.Scheme == Uri.UriSchemeHttp || sourceUri.Scheme == Uri.UriSchemeHttps)
                        ? "view-source:" + sourceUri.AbsoluteUri : null;
            }

            // Unknown protocol URLs are rejected; query operators such as site: remain text.
            var remainder = value[(scheme.Length + 1)..];
            if (remainder.StartsWith("//", StringComparison.Ordinal) ||
                remainder.StartsWith(@"\\", StringComparison.Ordinal)) return null;
        }

        return (searchEndpoint ?? DefaultSearchTemplate)
            .Replace("{query}", Uri.EscapeDataString(value), StringComparison.Ordinal);
    }

    private static bool TryResolveBareAddress(string value, out string? address)
    {
        address = null;
        var suffixIndex = value.IndexOfAny(new[] { '/', '?', '#' });
        var authority = suffixIndex < 0 ? value : value[..suffixIndex];
        var suffix = suffixIndex < 0 ? string.Empty : value[suffixIndex..];
        if (authority.Length == 0) return false;

        string host;
        string port;
        if (authority[0] == '[')
        {
            var closingBracket = authority.IndexOf(']');
            if (closingBracket < 0 ||
                !TryNormalizeIpv6(authority[1..closingBracket], out host)) return false;
            port = authority[(closingBracket + 1)..];
        }
        else
        {
            var colon = authority.IndexOf(':');
            if (colon >= 0 && colon != authority.LastIndexOf(':'))
            {
                // IPv6 ports require brackets; an unbracketed literal is the entire host.
                if (!TryNormalizeIpv6(authority, out host)) return false;
                port = string.Empty;
            }
            else
            {
                var candidateHost = colon < 0 ? authority : authority[..colon];
                port = colon < 0 ? string.Empty : authority[colon..];
                if (!TryNormalizeHost(candidateHost, out host)) return false;
            }
        }

        // localhost and IP addresses (dev servers, routers) open over http, as in other browsers:
        // they rarely have a certificate, and https:// failed there with a certificate error.
        var scheme = host == "localhost" || IPAddress.TryParse(host.Trim('[', ']'), out _)
            ? Uri.UriSchemeHttp : Uri.UriSchemeHttps;
        if (!IsValidPort(port) ||
            !Uri.TryCreate(scheme + "://" + host + port + suffix, UriKind.Absolute, out var uri) ||
            uri.Scheme != scheme || uri.Host.Length == 0) return false;

        address = uri.AbsoluteUri;
        return true;
    }

    private static bool TryNormalizeHost(string value, out string host)
    {
        host = string.Empty;
        if (string.Equals(value, "localhost", StringComparison.OrdinalIgnoreCase))
        {
            host = "localhost";
            return true;
        }

        if (IPAddress.TryParse(value, out var ip))
        {
            // Avoid interpreting short numeric search terms as legacy IPv4 shorthand.
            if (ip.AddressFamily != AddressFamily.InterNetwork || value.Split('.').Length != 4)
                return false;
            host = ip.ToString();
            return true;
        }

        var trailingDot = value.EndsWith(".", StringComparison.Ordinal);
        var domain = trailingDot ? value[..^1] : value;
        try
        {
            domain = new IdnMapping { UseStd3AsciiRules = true }.GetAscii(domain);
        }
        catch (ArgumentException)
        {
            return false;
        }

        if (domain.Length == 0 || domain.Length > 253) return false;
        var labels = domain.Split('.');
        if (labels.Length < 2) return false;
        foreach (var label in labels)
        {
            if (label.Length == 0 || label.Length > 63 || label[0] == '-' || label[^1] == '-')
                return false;
            foreach (var character in label)
            {
                if (!IsAsciiLetter(character) && character is not (>= '0' and <= '9') &&
                    character != '-') return false;
            }
        }

        // An all-numeric final label is an invalid IPv4 candidate, not a domain.
        if (!labels[^1].Any(IsAsciiLetter)) return false;
        host = domain.ToLowerInvariant() + (trailingDot ? "." : string.Empty);
        return true;
    }

    private static bool TryNormalizeIpv6(string value, out string host)
    {
        host = string.Empty;
        if (!IPAddress.TryParse(value, out var ip) || ip.AddressFamily != AddressFamily.InterNetworkV6)
            return false;
        host = "[" + ip + "]";
        return true;
    }

    private static bool IsValidPort(string value) => value.Length == 0 ||
        (value[0] == ':' && int.TryParse(value.AsSpan(1), NumberStyles.None,
            CultureInfo.InvariantCulture, out var port) && port <= 65535);

    private static bool TryGetScheme(string value, out string scheme)
    {
        scheme = string.Empty;
        var colon = value.IndexOf(':');
        if (colon < 1 || !IsAsciiLetter(value[0])) return false;
        for (var index = 1; index < colon; index++)
        {
            var character = value[index];
            if (!IsAsciiLetter(character) && character is not (>= '0' and <= '9') &&
                character is not ('+' or '-' or '.')) return false;
        }
        scheme = value[..colon];
        return true;
    }

    private static bool IsAsciiLetter(char value) => value is >= 'A' and <= 'Z' or >= 'a' and <= 'z';
}
