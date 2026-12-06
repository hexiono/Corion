namespace Corion.Shell;

/// <summary>Small offline website shortcuts; general completion comes from the selected search provider.</summary>
internal static class WebsiteSuggestions
{
    internal sealed record Website(string Name, string Address, params string[] Aliases)
    {
        internal string Host { get; } = new Uri(Address).Host;
        internal string BareHost => Host.StartsWith("www.", StringComparison.Ordinal) ? Host[4..] : Host;
    }
    private static readonly Website[] Sites =
    [
        new("YouTube", "https://www.youtube.com/", "you tube", "yt", "yotube"),
        new("Roblox", "https://www.roblox.com/"),
        new("Spotify", "https://open.spotify.com/"),
        new("Gmail", "https://mail.google.com/", "google mail"),
        new("GitHub", "https://github.com/", "git hub"),
        new("Discord", "https://discord.com/"),
        new("Reddit", "https://www.reddit.com/"),
        new("Wikipedia", "https://www.wikipedia.org/"),
        new("Amazon", "https://www.amazon.com/"),
        new("Netflix", "https://www.netflix.com/"),
        new("Twitch", "https://www.twitch.tv/"),
        new("Instagram", "https://www.instagram.com/"),
        new("Facebook", "https://www.facebook.com/"),
        new("TikTok", "https://www.tiktok.com/"),
        new("X", "https://x.com/", "twitter"),
        new("Google", "https://www.google.com/"),
        new("Google Maps", "https://maps.google.com/"),
        new("Google Drive", "https://drive.google.com/"),
        new("Google Docs", "https://docs.google.com/"),
        new("Microsoft", "https://www.microsoft.com/"),
        new("Outlook", "https://outlook.live.com/"),
        new("Proton Mail", "https://mail.proton.me/", "protonmail"),
        new("LinkedIn", "https://www.linkedin.com/"),
        new("Stack Overflow", "https://stackoverflow.com/", "stackoverflow"),
        new("Steam", "https://store.steampowered.com/"),
        new("Pinterest", "https://www.pinterest.com/"),
        new("eBay", "https://www.ebay.com/"),
        new("Zoom", "https://zoom.us/"),
        new("Canva", "https://www.canva.com/"),
        new("Notion", "https://www.notion.so/"),
        new("Duolingo", "https://www.duolingo.com/"),
        new("Coursera", "https://www.coursera.org/"),
        new("BBC", "https://www.bbc.com/"),
        new("CNN", "https://www.cnn.com/"),
        new("ChatGPT", "https://chatgpt.com/"),
        new("Brave Search", "https://search.brave.com/"),
        new("DuckDuckGo", "https://duckduckgo.com/", "duck duck go")
    ];

    internal static IEnumerable<Website> Match(string prefix)
    {
        var query = prefix.Trim();
        if (query.Length == 0 || query.Any(char.IsControl)) return [];
        return Sites.Select(site => (Site: site, Score: Rank(site, query)))
            .Where(candidate => candidate.Score >= 0)
            .OrderByDescending(candidate => candidate.Score)
            .Select(candidate => candidate.Site).Take(2);
    }

    private static int Rank(Website site, string query)
    {
        if (site.Name.Equals(query, StringComparison.OrdinalIgnoreCase)) return 600;
        if (site.Aliases.Any(alias => alias.Equals(query, StringComparison.OrdinalIgnoreCase))) return 500;
        if (site.BareHost.Equals(query, StringComparison.OrdinalIgnoreCase)) return 400;
        // A one-letter query only offers an exact brand such as X.
        if (query.Length < 2) return -1;
        if (site.Name.StartsWith(query, StringComparison.OrdinalIgnoreCase)) return 300;
        if (site.Aliases.Any(alias => alias.StartsWith(query, StringComparison.OrdinalIgnoreCase))) return 200;
        return site.BareHost.StartsWith(query, StringComparison.OrdinalIgnoreCase) ? 100 : -1;
    }
}
