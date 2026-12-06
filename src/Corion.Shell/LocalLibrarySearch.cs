namespace Corion.Shell;

internal sealed record LocalSearchItem(string Id, string Title, string Source, string Detail,
    string SearchText, DateTimeOffset UpdatedAt)
{
    /// <summary>What the row shows on the left: a site icon or a drawn glyph. Optional.</summary>
    public object? Icon { get; init; }
    public object? Glyph { get; init; }
    /// <summary>A picture of the page for the preview, read when the row is chosen.</summary>
    public Func<object?>? Picture { get; init; }
    public string Keys { get; init; } = "";
    public string DisplayTitle => Compact(Title, 200);
    public string DisplayDetail => Compact(Detail, 260);
    /// <summary>What screen readers say for the row (QA COR-026).</summary>
    public override string ToString() => Source + ": " + DisplayTitle +
        (string.IsNullOrWhiteSpace(Detail) ? "" : ", " + DisplayDetail);
    private static string Compact(string text, int maximum)
    {
        var compact = new string(text.Take(maximum).Select(character => char.IsControl(character) ? ' ' : character).ToArray());
        return text.Length > maximum ? compact + "…" : compact;
    }
}

/// <summary>Pure bounded ranking shared by both native search surfaces.</summary>
internal static class LocalLibrarySearch
{
    internal const int MaximumResults = 80;
    internal static IReadOnlyList<LocalSearchItem> Find(IEnumerable<LocalSearchItem> items, string? query,
        string? source = null, int limit = MaximumResults)
    {
        var terms = (query ?? "").Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).ToArray();
        return items.Where(item => source is null || item.Source == source)
            .Select(item => (Item: item, Score: Score(item, terms)))
            .Where(entry => entry.Score >= 0).OrderByDescending(entry => entry.Score)
            .ThenByDescending(entry => entry.Item.UpdatedAt).ThenBy(entry => entry.Item.Title, StringComparer.OrdinalIgnoreCase)
            .Take(Math.Clamp(limit, 0, MaximumResults)).Select(entry => entry.Item).ToArray();
    }
    private static int Score(LocalSearchItem item, string[] terms)
    {
        var score = 0;
        foreach (var term in terms)
        {
            if (item.Title.Equals(term, StringComparison.OrdinalIgnoreCase)) score += 80;
            else if (item.Title.StartsWith(term, StringComparison.OrdinalIgnoreCase)) score += 40;
            else if (item.Title.Contains(term, StringComparison.OrdinalIgnoreCase)) score += 20;
            else if (item.Source.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                     item.Detail.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                     item.SearchText.Contains(term, StringComparison.OrdinalIgnoreCase)) score += 5;
            else return -1;
        }
        return score;
    }
}


