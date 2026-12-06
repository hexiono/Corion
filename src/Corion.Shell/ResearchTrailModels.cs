namespace Corion.Shell;

internal sealed record PageNavigation(PageIdentity Page, string Title, string? ParentNodeId,
    string Kind, string? SearchEntryId, DateTimeOffset At);
internal sealed record TrailNode(string Id, string? ParentNodeId, string Title, string Address,
    string Kind, string? SearchEntryId, DateTimeOffset At, string SessionId, bool EarlierStepMissing = false);

/// <summary>CEF-owned pending provenance; WPF commands may explicitly begin roots/opener edges.</summary>
internal sealed class TrailNavigationState
{
    internal readonly object Gate = new();
    internal string? CurrentNodeId;
    internal long CurrentNavigationVersion;
    internal string? IntentParent;
    internal string? IntentSearch;
    internal bool HasIntent;
    internal int IntentGeneration;
    internal string IntentKind = "direct";
    internal TrailPendingNavigation? Pending;
    internal readonly Dictionary<int, string> HistoryNodes = [];
}
internal sealed record TrailPendingNavigation(long Version, int ClearGeneration, string? ParentNodeId,
    string Kind, string? SearchEntryId, bool Excluded);
