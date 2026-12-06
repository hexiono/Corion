namespace Corion.Shell;

internal sealed record RecoveryTabSnapshot(string EntryId, SavedTab Tab, string Title = "", string? Problem = null);
internal sealed record RecoveryWindowSnapshot(string WindowId, int Order, IReadOnlyList<RecoveryTabSnapshot> Tabs);
internal sealed record RecoveryGeneration(int SchemaVersion, string GenerationId, string RunId,
    DateTimeOffset Timestamp, IReadOnlyList<RecoveryWindowSnapshot> Windows, IReadOnlyList<string>? Warnings = null)
{
    internal int TabCount => Windows.Sum(window => window.Tabs.Count);
}
internal sealed record RecoveryEntryIssue(string EntryId, string Message);
internal sealed record RecoveryResult(int RestoredCount, IReadOnlyList<string> FailedEntryIds,
    IReadOnlyList<string> SkippedEntryIds, IReadOnlyList<string> CancelledEntryIds,
    IReadOnlyList<RecoveryEntryIssue> Issues, string? SaveError = null)
{
    internal static RecoveryResult Empty { get; } = new(0, [], [], [], []);
    internal bool IsComplete => FailedEntryIds.Count == 0 && SkippedEntryIds.Count == 0 &&
        CancelledEntryIds.Count == 0 && SaveError is null;
}
internal sealed record RecoveryProgress(int Completed, int Total, string Message, string? RestoredEntryId = null,
    string? RestoredSessionId = null);
internal sealed class RecoveryProgressReporter(Action<RecoveryProgress> report) : IProgress<RecoveryProgress>
{
    public void Report(RecoveryProgress value) => report(value);
}
internal sealed record RecoveryRunMarker(int SchemaVersion, string RunId, bool CleanExit,
    DateTimeOffset StartedAt, string? GenerationId);
internal sealed record RecoveryPendingState(int SchemaVersion, string GenerationId, bool StartedFresh,
    IReadOnlyList<string> ExcludedEntryIds, IReadOnlyDictionary<string, string>? RestoredSessions = null,
    string? AcknowledgedGenerationId = null);
internal sealed record RecoveryClearMarker(int SchemaVersion, string? SnapshotFingerprint,
    IReadOnlyList<string> ClearedGenerationIds, DateTimeOffset ClearedAt);
