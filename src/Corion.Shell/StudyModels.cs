namespace Corion.Shell;

internal sealed record PageIdentity(string SessionId, string DocumentId, string Address);
internal sealed record QuoteAnchor(string Exact, string Prefix, string Suffix, int? StartOffset);
internal sealed record SourceReference(string Id, string Address, string Title, DateTimeOffset AccessedAt,
    string? Author = null, string? PublishedDate = null);
internal sealed record PageAnnotation(string Id, SourceReference Source, QuoteAnchor Anchor, string Note,
    DateTimeOffset ModifiedAt);
internal sealed record CapturedStudyTab(string Address, string Title, bool IsPinned, bool KeepAwake,
    string? GroupName, bool GroupCollapsed, bool IsVertical, string? GroupKey = null);
internal sealed record StudyCollection(string Id, string Name, DateTimeOffset ModifiedAt,
    IReadOnlyList<CapturedStudyTab> Tabs);
