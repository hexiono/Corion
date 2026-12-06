using System.Windows.Media;

namespace Corion.Shell;

/// <summary>A typed query, website, provider completion or removable local search.</summary>
internal sealed record AddressSuggestion(string Id, string Query, string Prefix, string Match,
    string Suffix, string SecondaryAddress, ImageSource Icon, bool IsHistory = false, string? CopyValue = null,
    string? DestinationAddress = null, bool ForceSearch = false)
{
    /// <summary>Group heading in the address list (5.0 The new age): "Open tabs", "Bookmarks", "!notes"...</summary>
    public string Group { get; init; } = "";
    /// <summary>True on the first row of its group; the row then shows the heading above it.</summary>
    public bool GroupStart { get; init; }
    /// <summary>An open tab: picking the row switches to it instead of loading the page again.</summary>
    internal BrowserTab? Tab { get; init; }

    public bool IsCalculator => CopyValue is not null;
    public bool IsWebsite => DestinationAddress is not null;
    /// <summary>What screen readers say for the row (QA COR-026; records otherwise read as code).</summary>
    public override string ToString()
    {
        var text = (Prefix + Match + Suffix).Trim();
        return string.IsNullOrWhiteSpace(SecondaryAddress) ? text : text + ", " + SecondaryAddress;
    }
    public string? ResolveDestination(string endpoint) => DestinationAddress ?? (ForceSearch
        ? endpoint.Replace("{query}", Uri.EscapeDataString(Query), StringComparison.Ordinal)
        : NavigationRouter.Resolve(Query, endpoint));
    public static AddressSuggestion Calculation(string expression, string value, ImageSource icon) =>
        new("calculator:" + expression, expression, "= " + value, string.Empty, string.Empty,
            "Local calculation · Copy result", icon, CopyValue: value);
    public static AddressSuggestion Create(SearchHistoryEntry entry, string filter, string endpoint, ImageSource icon)
        => Highlight(entry.Id, entry.Query, entry.Query, filter,
            "Recent search · " + (NavigationRouter.Resolve(entry.Query, endpoint) ?? string.Empty), icon, true) with { ForceSearch = true };

    public static AddressSuggestion Search(string query, string filter, string endpoint, ImageSource icon, string description = "", bool forceSearch = false)
        => Highlight("search:" + query.ToUpperInvariant(), query, query, filter,
            !forceSearch && !NavigationRouter.IsSearch(query, endpoint) ? "Open address · " + (NavigationRouter.Resolve(query, endpoint) ?? query) :
            description.Length > 0 ? description + " · " + NavigationRouter.SearchProviderName(endpoint) + " Search" :
                "Search with " + NavigationRouter.SearchProviderName(endpoint), icon) with { ForceSearch = forceSearch };

    public static AddressSuggestion Note(SearchNotes.Note note, string query, string filter, ImageSource icon)
        => Highlight("note:" + note.Trigger + ":" + query, filter,
            query.Length == 0 ? "Open " + note.Name : "Search " + note.Name + " for “" + query + "”", filter,
            "!" + note.Trigger + " · Corion !note", icon) with { DestinationAddress = note.Address(query) };

    /// <summary>A page the user visited before (QA COR-015).</summary>
    public static AddressSuggestion Visited(string url, string title, string filter, ImageSource icon)
    {
        var shown = url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? url[8..] :
            url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ? url[7..] : url;
        var label = string.IsNullOrWhiteSpace(title) || title == url ? shown : title;
        return Highlight("visit:" + url, url, label, filter, shown + " · Visited", icon) with { DestinationAddress = url };
    }

    public static AddressSuggestion OpenTab(BrowserTab tab, string filter, ImageSource icon)
        => Highlight("tab:" + tab.Session.SessionId, tab.Address, tab.DisplayTitle, filter,
            tab.PreviewSite + " · Switch to this tab", icon) with { DestinationAddress = tab.Address, Tab = tab };

    public static AddressSuggestion Bookmark(BookmarkEntry mark, string filter, ImageSource icon)
        => Highlight("mark:" + mark.Address, mark.Address, string.IsNullOrWhiteSpace(mark.Title) ? mark.Address : mark.Title, filter,
            (string.IsNullOrWhiteSpace(mark.Folder) ? "" : mark.Folder + " · ") + mark.Address, icon) with { DestinationAddress = mark.Address };

    public static AddressSuggestion Website(WebsiteSuggestions.Website site, string filter, ImageSource icon)
        => Highlight("site:" + site.Address, site.Address, site.Name, filter,
            site.BareHost + " · Website", icon) with { DestinationAddress = site.Address };

    private static AddressSuggestion Highlight(string id, string query, string label, string filter,
        string secondary, ImageSource icon, bool history = false)
    {
        var index = filter.Length == 0 ? -1 : label.IndexOf(filter, StringComparison.OrdinalIgnoreCase);
        return new(id, query, index < 0 ? label : label[..index],
            index < 0 ? string.Empty : label.Substring(index, filter.Length),
            index < 0 ? string.Empty : label[(index + filter.Length)..], secondary, icon, history);
    }
}
