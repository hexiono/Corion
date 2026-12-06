using System.Globalization;
using System.Text.Json;

namespace Corion.Shell;

/// <summary>One page of the update log; Scene names the caveman's act (ReleaseAnnouncementWindow.Draw).</summary>
internal sealed record ReleaseChapter(string Title, string Text, string[] Points, string Scene);

/// <summary>Bounded local notes shared by Settings and the native release announcement.</summary>
internal sealed record ReleaseSummary(string Version, string Name, string DisplayVersion, string[] NewFeatures,
    string[] Fixes, string[] Removed, string[] NextPlans, bool IsAvailable, string? Error)
{
    internal const string NoPlans = "No plans yet :( check our GitHub or website for more roadmap plans <3";
    internal const string FeaturesHeading = "Here is what’s new";
    internal const string FixesHeading = "Here is what we fixed";
    internal const string RemovedHeading = "Here is what we removed";
    internal const string PlansHeading = "Here is our plan for the next update";
    /// <summary>Pages of the update log; empty in older notes.</summary>
    public ReleaseChapter[] Chapters { get; init; } = [];
    public string Header => "The " + DisplayVersion + " Update is Here!";
    public string CurrentBuild => Version + " - " + Name;

    internal static ReleaseSummary FromBundled(JsonElement document, string installedVersion, string installedName)
    {
        ReleaseSummary Missing(string message) => new(installedVersion, installedName, installedVersion, [], [], [], [NoPlans], false, message);
        if (document.ValueKind != JsonValueKind.Object) return Missing("Bundled release notes are unavailable.");
        if (ReadText(document, "error", 1200) is { Length: > 0 } error) return Missing(error);
        var notesVersion = ReadText(document, "version", 32);
        if (notesVersion is not null && !SameVersion(notesVersion, installedVersion))
            return Missing("The bundled notes describe another version. Release notes for this build are unavailable.");
        var hasSummary = document.TryGetProperty("summary", out var structured) && structured.ValueKind == JsonValueKind.Object;
        var display = hasSummary ? ReadText(structured, "displayVersion", 32) : null;
        if (display is null || !SameVersion(display, installedVersion)) display = installedVersion;
        var features = hasSummary ? ReadList(structured, "newFeatures") : ReadList(document, "highlights");
        var fixes = hasSummary ? ReadList(structured, "fixes") : [];
        var removed = hasSummary ? ReadList(structured, "removed") : [];
        var plans = hasSummary ? ReadList(structured, "nextPlans") : [];
        return new(installedVersion, installedName, display, features, fixes, removed, plans.Length == 0 ? [NoPlans] : plans, true, null) { Chapters = hasSummary ? ReadChapters(structured) : [] };
    }

    private static bool SameVersion(string left, string right) =>
        decimal.TryParse(left, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var first) &&
        decimal.TryParse(right, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var second) &&
        first is >= 0 and <= 10000 && first == second;

    private static string? ReadText(JsonElement element, string name, int maximum)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String) return null;
        return Clean(value.GetString(), maximum);
    }
    private static string? Clean(string? text, int maximum)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var value = text.Trim();
        if (value.Any(character => char.IsControl(character) && character is not ('\r' or '\n' or '\t'))) return null;
        return value.Length <= maximum ? value : value[..maximum];
    }
    private static ReleaseChapter[] ReadChapters(JsonElement element)
    {
        if (!element.TryGetProperty("chapters", out var values) || values.ValueKind != JsonValueKind.Array) return [];
        var result = new List<ReleaseChapter>();
        foreach (var value in values.EnumerateArray())
        {
            if (result.Count == 18) break; // the chapter list scrolls; 5.0 "The new age" has 17
            if (value.ValueKind == JsonValueKind.Object && ReadText(value, "title", 60) is { } title)
                result.Add(new(title, ReadText(value, "text", 600) ?? "", ReadList(value, "points"), ReadText(value, "scene", 16) ?? "read"));
        }
        return [.. result];
    }
    private static string[] ReadList(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var values) || values.ValueKind != JsonValueKind.Array) return [];
        var result = new List<string>();
        foreach (var value in values.EnumerateArray())
        {
            if (result.Count == 30) break;
            if (value.ValueKind == JsonValueKind.String && Clean(value.GetString(), 1200) is { } text) result.Add(text);
        }
        return result.ToArray();
    }
}
