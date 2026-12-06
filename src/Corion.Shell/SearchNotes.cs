namespace Corion.Shell;

/// <summary>
/// Corion !notes: type a short "!note" with your search in the address bar to search that site directly,
/// for example "!yt lofi" or "lofi !yt". A !note on its own ("!yt") opens the site's home page.
/// The list ships with Corion and works offline; nothing is sent anywhere except the site you asked for.
/// </summary>
public static class SearchNotes
{
    public sealed record Note(string Trigger, string Name, string Template, string Home)
    {
        public string Address(string query) => query.Length == 0 ? Home
            : Template.Replace("{query}", Uri.EscapeDataString(query), StringComparison.Ordinal);
    }

    private static readonly Note[] All =
    [
        // Search engines
        new("g", "Google", "https://www.google.com/search?q={query}", "https://www.google.com/"),
        new("b", "Brave Search", "https://search.brave.com/search?q={query}", "https://search.brave.com/"),
        new("brave", "Brave Search", "https://search.brave.com/search?q={query}", "https://search.brave.com/"),
        new("d", "DuckDuckGo", "https://duckduckgo.com/?q={query}", "https://duckduckgo.com/"),
        new("ddg", "DuckDuckGo", "https://duckduckgo.com/?q={query}", "https://duckduckgo.com/"),
        new("bing", "Bing", "https://www.bing.com/search?q={query}", "https://www.bing.com/"),
        new("sp", "Startpage", "https://www.startpage.com/do/search?q={query}", "https://www.startpage.com/"),
        new("ecosia", "Ecosia", "https://www.ecosia.org/search?q={query}", "https://www.ecosia.org/"),
        new("qw", "Qwant", "https://www.qwant.com/?q={query}", "https://www.qwant.com/"),
        new("mojeek", "Mojeek", "https://www.mojeek.com/search?q={query}", "https://www.mojeek.com/"),
        new("yandex", "Yandex", "https://yandex.com/search/?text={query}", "https://yandex.com/"),
        new("gi", "Google Images", "https://www.google.com/search?tbm=isch&q={query}", "https://images.google.com/"),
        new("gn", "Google News", "https://news.google.com/search?q={query}", "https://news.google.com/"),
        new("gs", "Google Scholar", "https://scholar.google.com/scholar?q={query}", "https://scholar.google.com/"),
        new("bi", "Brave Images", "https://search.brave.com/images?q={query}", "https://search.brave.com/images"),
        new("bn", "Brave News", "https://search.brave.com/news?q={query}", "https://search.brave.com/news"),
        new("bv", "Brave Videos", "https://search.brave.com/videos?q={query}", "https://search.brave.com/videos"),
        // AI and answers
        new("chatgpt", "ChatGPT", "https://chatgpt.com/?q={query}", "https://chatgpt.com/"),
        new("gpt", "ChatGPT", "https://chatgpt.com/?q={query}", "https://chatgpt.com/"),
        new("claude", "Claude", "https://claude.ai/new?q={query}", "https://claude.ai/"),
        new("perplexity", "Perplexity", "https://www.perplexity.ai/search?q={query}", "https://www.perplexity.ai/"),
        new("ppx", "Perplexity", "https://www.perplexity.ai/search?q={query}", "https://www.perplexity.ai/"),
        new("wa", "WolframAlpha", "https://www.wolframalpha.com/input?i={query}", "https://www.wolframalpha.com/"),
        // Video, music, streaming
        new("yt", "YouTube", "https://www.youtube.com/results?search_query={query}", "https://www.youtube.com/"),
        new("youtube", "YouTube", "https://www.youtube.com/results?search_query={query}", "https://www.youtube.com/"),
        new("ytm", "YouTube Music", "https://music.youtube.com/search?q={query}", "https://music.youtube.com/"),
        new("tw", "Twitch", "https://www.twitch.tv/search?term={query}", "https://www.twitch.tv/"),
        new("twitch", "Twitch", "https://www.twitch.tv/search?term={query}", "https://www.twitch.tv/"),
        new("kick", "Kick", "https://kick.com/search?query={query}", "https://kick.com/"),
        new("vimeo", "Vimeo", "https://vimeo.com/search?q={query}", "https://vimeo.com/"),
        new("nf", "Netflix", "https://www.netflix.com/search?q={query}", "https://www.netflix.com/"),
        new("netflix", "Netflix", "https://www.netflix.com/search?q={query}", "https://www.netflix.com/"),
        new("spotify", "Spotify", "https://open.spotify.com/search/{query}", "https://open.spotify.com/"),
        new("sc", "SoundCloud", "https://soundcloud.com/search?q={query}", "https://soundcloud.com/"),
        new("genius", "Genius", "https://genius.com/search?q={query}", "https://genius.com/"),
        new("bc", "Bandcamp", "https://bandcamp.com/search?q={query}", "https://bandcamp.com/"),
        new("imdb", "IMDb", "https://www.imdb.com/find/?q={query}", "https://www.imdb.com/"),
        new("lb", "Letterboxd", "https://letterboxd.com/search/{query}/", "https://letterboxd.com/"),
        new("mal", "MyAnimeList", "https://myanimelist.net/search/all?q={query}", "https://myanimelist.net/"),
        new("anilist", "AniList", "https://anilist.co/search/anime?search={query}", "https://anilist.co/"),
        // Social and communities
        new("r", "Reddit", "https://www.reddit.com/search/?q={query}", "https://www.reddit.com/"),
        new("reddit", "Reddit", "https://www.reddit.com/search/?q={query}", "https://www.reddit.com/"),
        new("x", "X", "https://x.com/search?q={query}", "https://x.com/"),
        new("twitter", "X", "https://x.com/search?q={query}", "https://x.com/"),
        new("bsky", "Bluesky", "https://bsky.app/search?q={query}", "https://bsky.app/"),
        new("ig", "Instagram", "https://www.instagram.com/explore/search/keyword/?q={query}", "https://www.instagram.com/"),
        new("fb", "Facebook", "https://www.facebook.com/search/top?q={query}", "https://www.facebook.com/"),
        new("tt", "TikTok", "https://www.tiktok.com/search?q={query}", "https://www.tiktok.com/"),
        new("tiktok", "TikTok", "https://www.tiktok.com/search?q={query}", "https://www.tiktok.com/"),
        new("pin", "Pinterest", "https://www.pinterest.com/search/pins/?q={query}", "https://www.pinterest.com/"),
        new("li", "LinkedIn", "https://www.linkedin.com/search/results/all/?keywords={query}", "https://www.linkedin.com/"),
        new("threads", "Threads", "https://www.threads.net/search?q={query}", "https://www.threads.net/"),
        new("hn", "Hacker News", "https://hn.algolia.com/?q={query}", "https://news.ycombinator.com/"),
        new("quora", "Quora", "https://www.quora.com/search?q={query}", "https://www.quora.com/"),
        new("discord", "Discord", "https://discord.com/servers?query={query}", "https://discord.com/app"),
        // Knowledge and reference
        new("w", "Wikipedia", "https://en.wikipedia.org/wiki/Special:Search?search={query}", "https://en.wikipedia.org/"),
        new("wiki", "Wikipedia", "https://en.wikipedia.org/wiki/Special:Search?search={query}", "https://en.wikipedia.org/"),
        new("wde", "Wikipedia (German)", "https://de.wikipedia.org/wiki/Special:Search?search={query}", "https://de.wikipedia.org/"),
        new("wt", "Wiktionary", "https://en.wiktionary.org/wiki/Special:Search?search={query}", "https://en.wiktionary.org/"),
        new("wc", "Wikimedia Commons", "https://commons.wikimedia.org/w/index.php?search={query}", "https://commons.wikimedia.org/"),
        new("dict", "Merriam-Webster", "https://www.merriam-webster.com/dictionary/{query}", "https://www.merriam-webster.com/"),
        new("ud", "Urban Dictionary", "https://www.urbandictionary.com/define.php?term={query}", "https://www.urbandictionary.com/"),
        new("thes", "Thesaurus.com", "https://www.thesaurus.com/browse/{query}", "https://www.thesaurus.com/"),
        new("etym", "Etymonline", "https://www.etymonline.com/search?q={query}", "https://www.etymonline.com/"),
        new("archive", "Internet Archive", "https://archive.org/search?query={query}", "https://archive.org/"),
        new("wb", "Wayback Machine", "https://web.archive.org/web/*/{query}", "https://web.archive.org/"),
        new("britannica", "Britannica", "https://www.britannica.com/search?query={query}", "https://www.britannica.com/"),
        new("fandom", "Fandom", "https://www.fandom.com/?s={query}", "https://www.fandom.com/"),
        // Translation and language
        new("tr", "Google Translate", "https://translate.google.com/?sl=auto&tl=en&text={query}", "https://translate.google.com/"),
        new("gt", "Google Translate", "https://translate.google.com/?sl=auto&tl=en&text={query}", "https://translate.google.com/"),
        new("deepl", "DeepL", "https://www.deepl.com/translator#auto/en/{query}", "https://www.deepl.com/translator"),
        new("leo", "LEO dictionary", "https://dict.leo.org/englisch-deutsch/{query}", "https://dict.leo.org/"),
        new("linguee", "Linguee", "https://www.linguee.com/english-german/search?query={query}", "https://www.linguee.com/"),
        // Study and science
        new("scholar", "Google Scholar", "https://scholar.google.com/scholar?q={query}", "https://scholar.google.com/"),
        new("arxiv", "arXiv", "https://arxiv.org/search/?query={query}&searchtype=all", "https://arxiv.org/"),
        new("pubmed", "PubMed", "https://pubmed.ncbi.nlm.nih.gov/?term={query}", "https://pubmed.ncbi.nlm.nih.gov/"),
        new("khan", "Khan Academy", "https://www.khanacademy.org/search?page_search_query={query}", "https://www.khanacademy.org/"),
        new("quizlet", "Quizlet", "https://quizlet.com/search?query={query}", "https://quizlet.com/"),
        new("desmos", "Desmos", "https://www.desmos.com/calculator", "https://www.desmos.com/calculator"),
        new("mdn", "MDN Web Docs", "https://developer.mozilla.org/en-US/search?q={query}", "https://developer.mozilla.org/"),
        new("w3", "W3Schools", "https://www.w3schools.com/search/search.php?q={query}", "https://www.w3schools.com/"),
        // Code
        new("gh", "GitHub", "https://github.com/search?q={query}", "https://github.com/"),
        new("github", "GitHub", "https://github.com/search?q={query}", "https://github.com/"),
        new("gl", "GitLab", "https://gitlab.com/search?search={query}", "https://gitlab.com/"),
        new("so", "Stack Overflow", "https://stackoverflow.com/search?q={query}", "https://stackoverflow.com/"),
        new("npm", "npm", "https://www.npmjs.com/search?q={query}", "https://www.npmjs.com/"),
        new("pypi", "PyPI", "https://pypi.org/search/?q={query}", "https://pypi.org/"),
        new("crates", "crates.io", "https://crates.io/search?q={query}", "https://crates.io/"),
        new("docsrs", "Docs.rs", "https://docs.rs/releases/search?query={query}", "https://docs.rs/"),
        new("nuget", "NuGet", "https://www.nuget.org/packages?q={query}", "https://www.nuget.org/"),
        new("msdocs", "Microsoft Learn", "https://learn.microsoft.com/en-us/search/?terms={query}", "https://learn.microsoft.com/"),
        new("caniuse", "Can I use", "https://caniuse.com/?search={query}", "https://caniuse.com/"),
        new("dh", "Docker Hub", "https://hub.docker.com/search?q={query}", "https://hub.docker.com/"),
        new("hf", "Hugging Face", "https://huggingface.co/search/full-text?q={query}", "https://huggingface.co/"),
        // Shopping
        new("a", "Amazon", "https://www.amazon.com/s?k={query}", "https://www.amazon.com/"),
        new("amazon", "Amazon", "https://www.amazon.com/s?k={query}", "https://www.amazon.com/"),
        new("ade", "Amazon.de", "https://www.amazon.de/s?k={query}", "https://www.amazon.de/"),
        new("auk", "Amazon.co.uk", "https://www.amazon.co.uk/s?k={query}", "https://www.amazon.co.uk/"),
        new("ebay", "eBay", "https://www.ebay.com/sch/i.html?_nkw={query}", "https://www.ebay.com/"),
        new("ali", "AliExpress", "https://www.aliexpress.com/wholesale?SearchText={query}", "https://www.aliexpress.com/"),
        new("etsy", "Etsy", "https://www.etsy.com/search?q={query}", "https://www.etsy.com/"),
        new("walmart", "Walmart", "https://www.walmart.com/search?q={query}", "https://www.walmart.com/"),
        new("ikea", "IKEA", "https://www.ikea.com/us/en/search/?q={query}", "https://www.ikea.com/"),
        new("idealo", "idealo", "https://www.idealo.de/preisvergleich/MainSearchProductCategory.html?q={query}", "https://www.idealo.de/"),
        // Games and mods
        new("steam", "Steam", "https://store.steampowered.com/search/?term={query}", "https://store.steampowered.com/"),
        new("roblox", "Roblox", "https://www.roblox.com/discover/?Keyword={query}", "https://www.roblox.com/"),
        new("epic", "Epic Games Store", "https://store.epicgames.com/browse?q={query}", "https://store.epicgames.com/"),
        new("gog", "GOG", "https://www.gog.com/en/games?query={query}", "https://www.gog.com/"),
        new("nexus", "Nexus Mods", "https://www.nexusmods.com/search/?gsearch={query}", "https://www.nexusmods.com/"),
        new("cf", "CurseForge", "https://www.curseforge.com/search?search={query}", "https://www.curseforge.com/"),
        new("modrinth", "Modrinth", "https://modrinth.com/mods?q={query}", "https://modrinth.com/"),
        new("mcwiki", "Minecraft Wiki", "https://minecraft.wiki/?search={query}", "https://minecraft.wiki/"),
        new("ign", "IGN", "https://www.ign.com/search?q={query}", "https://www.ign.com/"),
        new("speedrun", "speedrun.com", "https://www.speedrun.com/search?q={query}", "https://www.speedrun.com/"),
        // Maps, travel, weather
        new("m", "Google Maps", "https://www.google.com/maps/search/{query}", "https://www.google.com/maps"),
        new("maps", "Google Maps", "https://www.google.com/maps/search/{query}", "https://www.google.com/maps"),
        new("osm", "OpenStreetMap", "https://www.openstreetmap.org/search?query={query}", "https://www.openstreetmap.org/"),
        new("weather", "Weather", "https://www.timeanddate.com/weather/?query={query}", "https://www.timeanddate.com/weather/"),
        new("flights", "Google Flights", "https://www.google.com/travel/flights?q={query}", "https://www.google.com/travel/flights"),
        new("booking", "Booking.com", "https://www.booking.com/searchresults.html?ss={query}", "https://www.booking.com/"),
        // News
        new("news", "Google News", "https://news.google.com/search?q={query}", "https://news.google.com/"),
        new("bbc", "BBC", "https://www.bbc.co.uk/search?q={query}", "https://www.bbc.com/"),
        new("guardian", "The Guardian", "https://www.theguardian.com/search?q={query}", "https://www.theguardian.com/"),
        new("reuters", "Reuters", "https://www.reuters.com/site-search/?query={query}", "https://www.reuters.com/"),
        new("verge", "The Verge", "https://www.theverge.com/search?q={query}", "https://www.theverge.com/"),
        // Images and design
        new("unsplash", "Unsplash", "https://unsplash.com/s/photos/{query}", "https://unsplash.com/"),
        new("pexels", "Pexels", "https://www.pexels.com/search/{query}/", "https://www.pexels.com/"),
        new("dribbble", "Dribbble", "https://dribbble.com/search/{query}", "https://dribbble.com/"),
        new("behance", "Behance", "https://www.behance.net/search/projects?search={query}", "https://www.behance.net/"),
        new("giphy", "GIPHY", "https://giphy.com/search/{query}", "https://giphy.com/"),
        new("icons", "Iconify", "https://icon-sets.iconify.design/?query={query}", "https://icon-sets.iconify.design/"),
        new("fonts", "Google Fonts", "https://fonts.google.com/?query={query}", "https://fonts.google.com/"),
        // Tools
        new("gmail", "Gmail", "https://mail.google.com/mail/u/0/#search/{query}", "https://mail.google.com/"),
        new("drive", "Google Drive", "https://drive.google.com/drive/search?q={query}", "https://drive.google.com/"),
        new("docs", "Google Docs", "https://docs.google.com/document/u/0/?q={query}", "https://docs.google.com/"),
        new("cal", "Google Calendar", "https://calendar.google.com/calendar/r/search?q={query}", "https://calendar.google.com/"),
        new("outlook", "Outlook", "https://outlook.live.com/mail/0/", "https://outlook.live.com/"),
        new("notion", "Notion", "https://www.notion.so/", "https://www.notion.so/"),
        new("whois", "Whois", "https://who.is/whois/{query}", "https://who.is/"),
        new("dns", "DNS lookup", "https://dnschecker.org/#A/{query}", "https://dnschecker.org/"),
        new("down", "Down for everyone?", "https://downforeveryoneorjustme.com/{query}", "https://downforeveryoneorjustme.com/"),
        new("speed", "Speed test", "https://fast.com/", "https://fast.com/"),
        new("cc", "Currency converter", "https://www.xe.com/currencyconverter/convert/?Amount=1&From=EUR&To=USD", "https://www.xe.com/"),
        new("time", "Time and date", "https://www.timeanddate.com/worldclock/?query={query}", "https://www.timeanddate.com/worldclock/"),
        new("qr", "QR code", "https://api.qrserver.com/v1/create-qr-code/?size=300x300&data={query}", "https://goqr.me/"),
        // Corion's own
        new("corion", "Corion", "https://corion.space/", "https://corion.space/"),
        new("coritex", "Coritex Network", "https://coritexnetwork.online/", "https://coritexnetwork.online/"),
    ];

    private static readonly Dictionary<string, Note> ByTrigger = All
        .GroupBy(note => note.Trigger, StringComparer.OrdinalIgnoreCase)
        .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<Note> List => All;

    /// <summary>Finds a !note at the start or end of the input ("!yt cats", "cats !yt", "!yt").</summary>
    public static bool TryMatch(string? input, out Note note, out string query)
    {
        note = null!; query = string.Empty;
        var value = input?.Trim();
        if (string.IsNullOrEmpty(value) || value.Length > 2048 || !value.Contains('!')) return false;
        var parts = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return false;
        int index;
        if (IsTrigger(parts[0], out note)) index = 0;
        else if (parts.Length > 1 && IsTrigger(parts[^1], out note)) index = parts.Length - 1;
        else return false;
        query = string.Join(' ', parts.Where((_, position) => position != index)).Trim();
        return true;
    }

    /// <summary>The address a !note leads to, or null when the input has no known !note.</summary>
    public static string? Resolve(string? input) => TryMatch(input, out var note, out var query) ? note.Address(query) : null;

    private static bool IsTrigger(string token, out Note note)
    {
        note = null!;
        return token.Length > 1 && token[0] == '!' && ByTrigger.TryGetValue(token[1..], out note!);
    }
}
