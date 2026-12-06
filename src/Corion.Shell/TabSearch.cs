namespace Corion.Shell;

public static class TabSearch
{
    public static bool Matches(string title, string displayAddress, string state, string? query) =>
        Score(title, displayAddress, state, query) >= 0;

    /// <summary>
    /// Searches only the displayed fields. Higher scores favor exact title/address,
    /// then prefix, then fragments, then state labels. Callers retain visible order for ties.
    /// </summary>
    public static int Score(string title, string displayAddress, string state, string? query)
    {
        if (string.IsNullOrWhiteSpace(query)) return 0;
        var tokens = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var score = 0;
        foreach (var token in tokens)
        {
            var tokenScore = Math.Max(FieldScore(title, token), FieldScore(displayAddress, token));
            if (tokenScore == 0 && state.Contains(token, StringComparison.OrdinalIgnoreCase))
                tokenScore = 10;
            if (tokenScore == 0) return -1;
            score += tokenScore;
        }

        // Keep an exact phrase above a title containing the same scattered tokens.
        var phrase = string.Join(' ', tokens);
        var phraseScore = Math.Max(FieldScore(title, phrase), FieldScore(displayAddress, phrase));
        return score + (phraseScore >= 80 ? phraseScore : 0);
    }

    private static int FieldScore(string field, string term)
    {
        if (field.Equals(term, StringComparison.OrdinalIgnoreCase)) return 120;
        if (field.StartsWith(term, StringComparison.OrdinalIgnoreCase)) return 80;
        return field.Contains(term, StringComparison.OrdinalIgnoreCase) ? 40 : 0;
    }
}

/// <summary>Computes positions in the caller's ordered list of eligible tabs.</summary>
public static class TabNavigation
{
    public static int GetRelativeIndex(int count, int currentIndex, int direction)
    {
        if (count <= 0) return -1;
        if (currentIndex < 0 || currentIndex >= count)
            return direction > 0 ? 0 : direction < 0 ? count - 1 : -1;
        // Use a wide sum so a large step cannot overflow before normalization.
        var position = ((long)currentIndex + direction) % count;
        return (int)(position < 0 ? position + count : position);
    }

    public static int GetNumberedIndex(int count, int number)
    {
        if (count <= 0) return -1;
        if (number == 9) return count - 1;
        return number is >= 1 and <= 8 && number <= count ? number - 1 : -1;
    }
}
