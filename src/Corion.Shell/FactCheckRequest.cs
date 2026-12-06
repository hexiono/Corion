namespace Corion.Shell;

/// <summary>Builds the local "Fact check this" page address. The selection stays in the URL fragment,
/// which is never sent to a server; a source site only receives it when the user opens that source.</summary>
internal static class FactCheckRequest
{
    internal const int MaximumSelectionCharacters = 4000;

    internal static bool IsEligible(string? selection) =>
        !string.IsNullOrWhiteSpace(selection) && selection.Length <= MaximumSelectionCharacters;

    internal static string Address(string pageAddress, string selection)
    {
        if (!IsEligible(selection)) throw new ArgumentException("Select between 1 and 4,000 characters, then try Fact check this again.");
        var text = string.Join(' ', selection.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return pageAddress + "#" + Uri.EscapeDataString(text);
    }
}
