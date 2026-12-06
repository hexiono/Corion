using System.IO;
using System.Text.Json;
using System.Security.Cryptography;
using System.Text;

namespace Corion.Shell;

/// <summary>Owns the protected previous generation separately from routine tab writes.</summary>
internal sealed class RecoveryCoordinator
{
    // CEF releases profile ownership during Shutdown. Serialize the final
    // marker write with a new owner's Begin so an old exit cannot mark its
    // successor's run clean or delete its protected generation.
    private readonly Mutex markerOwnership = new(false, @"Local\Corion.Recovery." +
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(ProfilePaths.DataDirectory)))[..24]);
    private string MarkerPath => ProfilePaths.FilePath("recovery-run.json");
    private string BackupPath => ProfilePaths.FilePath("recovery-backup.json");
    private string StatePath => ProfilePaths.FilePath("recovery-pending.json");
    private string ClearPath => ProfilePaths.FilePath("recovery-clear.json");
    private RecoveryGeneration? pending;
    private RecoveryPendingState? state;
    private RecoveryClearMarker? clearMarker;
    private readonly HashSet<string> restored = new(StringComparer.Ordinal);
    private readonly HashSet<string> skippedEntries = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> restoredSessions = new(StringComparer.Ordinal);
    private Func<RecoveryGeneration, IReadOnlySet<string>, IProgress<RecoveryProgress>, CancellationToken, Task<RecoveryResult>>? restoreHandler;
    private Func<string>? acknowledgeHandler;
    private Func<IReadOnlySet<string>>? liveOwnersHandler;
    private CancellationTokenSource? restoreCancellation;
    private bool loaded, begun, fatal, clearing, restoreInProgress, restorationFinished;
    private DateTimeOffset startedAt;
    private long operationGeneration;
    internal string RunId { get; private set; } = SessionSnapshotStore.NewId();
    internal bool NeedsStartupDecision { get; private set; }
    internal bool HasBrowserRun { get { lock (SessionSnapshotStore.SyncRoot) return begun; } }
    internal RecoveryGeneration? StartupGeneration { get; private set; }
    internal bool IsRestoring { get { lock (SessionSnapshotStore.SyncRoot) return restoreInProgress; } }
    internal bool CanSaveSnapshots => begun && !clearing;
    internal string? LastError { get; private set; }
    internal event Action<RecoveryProgress>? ProgressChanged;
    internal event Action? StatusChanged;

    internal RecoveryCoordinator() => SessionSnapshotStore.AttachRecovery(this);

    internal void ConfigureRestore(
        Func<RecoveryGeneration, IReadOnlySet<string>, IProgress<RecoveryProgress>, CancellationToken, Task<RecoveryResult>> handler,
        Func<string> acknowledge)
    { restoreHandler = handler; acknowledgeHandler = acknowledge; }

    internal void ConfigureLiveOwners(Func<IReadOnlySet<string>> handler) => liveOwnersHandler = handler;

    internal RecoveryGeneration? ReadPending()
    {
        lock (SessionSnapshotStore.SyncRoot)
        {
            LoadProtected();
            if (pending is null) return null;
            if (clearMarker?.ClearedGenerationIds.Contains(pending.GenerationId, StringComparer.Ordinal) == true) return null;
            var excluded = new HashSet<string>(state?.ExcludedEntryIds ?? [], StringComparer.Ordinal);
            var windows = pending.Windows.Select(window => window with
                { Tabs = window.Tabs.Where(tab => !excluded.Contains(tab.EntryId)).ToArray() })
                .Where(window => window.Tabs.Count > 0).ToArray();
            return windows.Length == 0 ? null : pending with { Windows = windows };
        }
    }

    /// <summary>Call only after CEF has confirmed this process owns the profile, before any normal window.</summary>
    internal void BeginBrowserRun(bool protectCleanStartupSnapshot = false)
    {
        lock (SessionSnapshotStore.SyncRoot)
        {
            if (begun) return;
            using var markerLease = AcquireMarkerLease();
            LoadProtected();
            var previous = SessionSnapshotStore.ReadGeneration();
            if (clearMarker?.SnapshotFingerprint is { } clearedFingerprint &&
                clearedFingerprint == SessionSnapshotStore.CurrentFileFingerprint())
            {
                SessionSnapshotStore.InvalidateCurrentGeneration();
                previous = null;
            }
            StartupGeneration = previous;
            var marker = ReadRecord<RecoveryRunMarker>(MarkerPath, record => record.SchemaVersion == 1 &&
                SessionSnapshotStore.ValidId(record.RunId) && record.StartedAt != default &&
                (record.GenerationId is null || SessionSnapshotStore.ValidId(record.GenerationId)));
            var incomplete = marker is null || !marker.CleanExit;
            if (pending is not null && ReadPending() is null) DiscardProtected();
            if (pending is null && (incomplete || protectCleanStartupSnapshot) && previous is { TabCount: > 0 })
            {
                PreserveInvalid(BackupPath);
                SessionSnapshotStore.WriteAtomic(BackupPath, previous);
                pending = previous;
                state = new(1, previous.GenerationId, false, []);
                WriteState();
            }
            NeedsStartupDecision = incomplete && ReadPending() is { TabCount: > 0 };
            // Each process retries the source generation. Successful entries from
            // a partial prior process cannot be assumed to have survived its crash.
            restored.Clear(); skippedEntries.Clear(); restoredSessions.Clear();
            if (!incomplete && protectCleanStartupSnapshot && state?.AcknowledgedGenerationId == previous?.GenerationId)
                foreach (var pair in state?.RestoredSessions ?? new Dictionary<string, string>())
                { restored.Add(pair.Key); restoredSessions[pair.Key] = pair.Value; }
            startedAt = DateTimeOffset.UtcNow;
            if (marker is null) PreserveInvalid(MarkerPath);
            SessionSnapshotStore.WriteAtomic(MarkerPath, new RecoveryRunMarker(1, RunId, false, startedAt,
                previous?.GenerationId));
            begun = true;
            if (SessionSnapshotStore.LastError is { } readError) ReportSaveFailure(readError);
        }
    }

    internal async Task<RecoveryResult> RestoreAsync(CancellationToken cancellationToken)
    {
        RecoveryGeneration source;
        HashSet<string> eligible;
        long operation;
        CancellationTokenSource cancellation;
        // The owner collection belongs to the UI thread. Materialize it before
        // taking the storage gate; neither the writer nor this gate may call WPF.
        var existingSessions = liveOwnersHandler?.Invoke() ??
            throw new InvalidOperationException("The recovery ownership controller is unavailable.");
        lock (SessionSnapshotStore.SyncRoot)
        {
            if (!begun) throw new InvalidOperationException("Open a normal browser window before restoring its session.");
            if (restoreInProgress) throw new InvalidOperationException("A recovery operation is already running.");
            source = ReadPending() ?? throw new InvalidOperationException("There is no previous session to recover.");
            if (restoreHandler is null || acknowledgeHandler is null) throw new InvalidOperationException("The recovery controller is unavailable.");
            ReconcileLiveOwners(existingSessions);
            eligible = source.Windows.SelectMany(window => window.Tabs).Select(tab => tab.EntryId)
                .Where(id => !restored.Contains(id) && !skippedEntries.Contains(id)).ToHashSet(StringComparer.Ordinal);
            if (state is not null && state.StartedFresh) { state = state with { StartedFresh = false }; WriteState(); }
            restoreInProgress = true;
            operation = operationGeneration;
            cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            restoreCancellation = cancellation;
            LastError = null;
            NeedsStartupDecision = false;
        }
        RecoveryResult result;
        try
        {
            var progress = new RecoveryProgressReporter(value =>
            {
                lock (SessionSnapshotStore.SyncRoot)
                    if (operation == operationGeneration && value.RestoredEntryId is { } id && eligible.Contains(id))
                    {
                        restored.Add(id);
                        if (SessionSnapshotStore.ValidId(value.RestoredSessionId)) restoredSessions[id] = value.RestoredSessionId!;
                    }
                ProgressChanged?.Invoke(value);
            });
            result = eligible.Count == 0 ? RecoveryResult.Empty :
                await restoreHandler(source, eligible, progress, cancellation.Token);
            lock (SessionSnapshotStore.SyncRoot)
            {
                if (operation != operationGeneration) return result with { SaveError = "Recovery was cleared during this operation." };
                var unsuccessful = result.FailedEntryIds.Concat(result.SkippedEntryIds).Concat(result.CancelledEntryIds)
                    .ToHashSet(StringComparer.Ordinal);
                foreach (var id in eligible.Where(id => !unsuccessful.Contains(id))) restored.Add(id);
                skippedEntries.UnionWith(result.SkippedEntryIds);
                restorationFinished = source.Windows.SelectMany(window => window.Tabs).All(tab => restored.Contains(tab.EntryId));
            }
            // Every accepted result is saved before reporting completion. If
            // saving fails, Retry saves again without duplicating opened tabs.
            var generationId = acknowledgeHandler();
            SavePartialProgress(generationId);
            if (restorationFinished) AcknowledgeSnapshot(generationId);
            return result with { SkippedEntryIds = skippedEntries.ToArray(),
                SaveError = restorationFinished && pending is not null ? LastError ?? "The replacement snapshot did not include every recovered tab. Close other tabs or windows and Retry." : result.SaveError };
        }
        catch (OperationCanceledException)
        {
            return new(eligible.Count(id => restored.Contains(id)), [], [], eligible.Where(id => !restored.Contains(id)).ToArray(), [],
                "Recovery cancelled; already opened tabs remain available.");
        }
        catch (Exception error) when (SessionSnapshotStore.IsStorageError(error) || error is InvalidOperationException)
        {
            ReportSaveFailure(error);
            return new(eligible.Count(id => restored.Contains(id)), eligible.Where(id => !restored.Contains(id)).ToArray(), [], [], [], error.Message);
        }
        finally
        {
            lock (SessionSnapshotStore.SyncRoot)
            {
                if (ReferenceEquals(restoreCancellation, cancellation)) restoreCancellation = null;
                restoreInProgress = false;
            }
            cancellation.Dispose();
        }
    }

    internal void StartFresh()
    {
        lock (SessionSnapshotStore.SyncRoot)
        {
            if (restoreInProgress) throw new InvalidOperationException("Cancel recovery before starting fresh.");
            LoadProtected();
            if (pending is not null)
            {
                state = (state ?? new(1, pending.GenerationId, false, [])) with { StartedFresh = true };
                WriteState();
            }
            NeedsStartupDecision = false;
        }
    }

    internal void ProtectForRestore(RecoveryGeneration generation)
    {
        lock (SessionSnapshotStore.SyncRoot)
        {
            LoadProtected();
            if (pending is not null) return;
            PreserveInvalid(BackupPath);
            SessionSnapshotStore.WriteAtomic(BackupPath, generation);
            pending = generation;
            state = new(1, generation.GenerationId, false, []);
            WriteState();
        }
    }

    internal void DiscardPreviousSession()
    {
        lock (SessionSnapshotStore.SyncRoot)
        {
            if (restoreInProgress) throw new InvalidOperationException("Cancel recovery before discarding its backup.");
            operationGeneration++;
            SessionSnapshotStore.FenceQueuedWrites();
            LoadProtected(); DiscardProtected();
            restored.Clear(); skippedEntries.Clear(); restoredSessions.Clear(); restorationFinished = false; NeedsStartupDecision = false;
        }
    }

    internal void AcknowledgeSnapshot(string generationId)
    {
        lock (SessionSnapshotStore.SyncRoot)
        {
            if (!restorationFinished || pending is null || SessionSnapshotStore.CurrentGeneration is not { } current ||
                current.GenerationId != generationId || current.RunId != RunId)
                return;
            var sessions = current.Windows.SelectMany(window => window.Tabs).Select(tab => tab.Tab.SessionId).ToHashSet(StringComparer.Ordinal);
            if (ReadPending()?.Windows.SelectMany(window => window.Tabs).Any(tab =>
                    !restoredSessions.TryGetValue(tab.EntryId, out var session) || !sessions.Contains(session)) == true)
            {
                ReportSaveFailure(new IOException("The replacement snapshot is limited to 100 tabs across 10 windows. Close other tabs or windows and Retry."));
                return;
            }
            DiscardProtected();
            NeedsStartupDecision = false;
        }
    }

    /// <summary>
    /// UI preview: a normal exit is always clean. It used to need every shutdown step (cookie flush, CEF shutdown,
    /// a snapshot written in this very run) to succeed, so ordinary closes kept showing "Corion closed unexpectedly".
    /// Now only a crash (no OnExit, or a fatal error) leaves the run unfinished. Called once the session is saved,
    /// and again at the very end of shutdown.
    /// </summary>
    internal void CompleteCleanExit(bool requiredShutdownSucceeded)
    {
        lock (SessionSnapshotStore.SyncRoot)
        {
            if (!begun || fatal) return;
            using var markerLease = AcquireMarkerLease();
            var marker = ReadRecord<RecoveryRunMarker>(MarkerPath, record => record.SchemaVersion == 1 &&
                SessionSnapshotStore.ValidId(record.RunId));
            if (marker is not null && marker.RunId != RunId) return; // another Corion run owns the profile now
            var current = SessionSnapshotStore.CurrentGeneration;
            SessionSnapshotStore.WriteAtomic(MarkerPath, new RecoveryRunMarker(1, RunId, true, startedAt,
                current?.GenerationId ?? marker?.GenerationId));
            // Start fresh retains the previous session until a clean normal run
            // has a durable replacement. A partial recovery remains available.
            if (state?.StartedFresh == true && current is { TabCount: > 0 }) DiscardProtected();
        }
    }

    internal void LatchFatalFailure() { lock (SessionSnapshotStore.SyncRoot) fatal = true; }

    internal void ForgetSession(string sessionId, string address)
    {
        lock (SessionSnapshotStore.SyncRoot)
        {
            operationGeneration++;
            restoreCancellation?.Cancel();
            SessionSnapshotStore.FenceQueuedWrites();
            LoadProtected();
            if (pending is null) return;
            var removed = pending.Windows.SelectMany(window => window.Tabs).Where(tab =>
                tab.Tab.SessionId == sessionId ||
                (restoredSessions.TryGetValue(tab.EntryId, out var owner) && owner == sessionId) ||
                SameSite(tab.Tab.Address, address)).Select(tab => tab.EntryId).ToArray();
            state = (state ?? new(1, pending.GenerationId, false, [])) with
            { ExcludedEntryIds = (state?.ExcludedEntryIds ?? []).Concat(removed).Distinct().Take(100).ToArray() };
            // A recovered tab has a fresh owner and may have navigated away
            // from its source. Persist its exclusion before losing that mapping.
            WriteState();
            foreach (var id in removed) { restored.Remove(id); restoredSessions.Remove(id); skippedEntries.Remove(id); }
            if (ReadPending() is null) DiscardProtected();
        }
    }

    internal void Clear()
    {
        lock (SessionSnapshotStore.SyncRoot)
        {
            clearing = true;
            operationGeneration++;
            restoreCancellation?.Cancel();
            SessionSnapshotStore.FenceQueuedWrites();
            try
            {
                // The durable tombstone precedes deletion: an interrupted clear
                // still excludes the protected generation on the next launch.
                LoadProtected();
                var current = SessionSnapshotStore.ReadGeneration();
                var tombstone = new RecoveryClearMarker(1, SessionSnapshotStore.CurrentFileFingerprint(),
                    new[] { current?.GenerationId, pending?.GenerationId }.OfType<string>().Distinct().ToArray(), DateTimeOffset.UtcNow);
                SessionSnapshotStore.WriteAtomic(ClearPath, tombstone);
                clearMarker = tombstone;
                StartupGeneration = null;
                if (pending is not null)
                {
                    state = new(1, pending.GenerationId, false,
                        pending.Windows.SelectMany(window => window.Tabs).Select(tab => tab.EntryId).ToArray());
                    WriteState();
                }
                SessionSnapshotStore.ClearCore();
                DiscardProtected();
                RemovePreservedCopies();
                restored.Clear(); skippedEntries.Clear(); restoredSessions.Clear(); restorationFinished = false; NeedsStartupDecision = false;
            }
            finally { clearing = false; }
        }
    }

    internal void SnapshotWritten(RecoveryGeneration generation)
    {
        // The pending backup is never touched by ordinary writes.
        LastError = null;
        if (restoredSessions.Count > 0) SavePartialProgress(generation.GenerationId);
        StatusChanged?.Invoke();
    }

    internal void ReportSaveFailure(Exception error)
    {
        LastError = "Recovery data could not be saved. The previous generation is retained. " + error.Message;
        CrashLog.Write("Recovery storage failed", error);
        StatusChanged?.Invoke();
    }

    private void LoadProtected()
    {
        if (loaded) return;
        loaded = true;
        clearMarker = ReadRecord<RecoveryClearMarker>(ClearPath, record => record.SchemaVersion == 1 &&
            record.ClearedGenerationIds is { Count: <= 2 } && record.ClearedGenerationIds.All(SessionSnapshotStore.ValidId) &&
            record.ClearedAt != default && (record.SnapshotFingerprint is null ||
                record.SnapshotFingerprint.Length == 64 && record.SnapshotFingerprint.All(Uri.IsHexDigit)));
        pending = ReadRecord<RecoveryGeneration>(BackupPath, generation =>
            generation.SchemaVersion == 1 && SessionSnapshotStore.ValidId(generation.GenerationId));
        if (pending is not null)
        {
            try { pending = SessionSnapshotStore.Normalize(pending); }
            catch (Exception error) when (SessionSnapshotStore.IsStorageError(error)) { ReportSaveFailure(error); pending = null; }
        }
        if (pending is not null && clearMarker?.ClearedGenerationIds.Contains(pending.GenerationId, StringComparer.Ordinal) == true)
            pending = null;
        state = pending is null ? null : ReadRecord<RecoveryPendingState>(StatePath, record => record.SchemaVersion == 1 &&
            record.GenerationId == pending?.GenerationId && record.ExcludedEntryIds is { Count: <= 100 } &&
            record.ExcludedEntryIds.All(SessionSnapshotStore.ValidId) && ValidProgress(record));
        if (pending is not null && state is null) state = new(1, pending.GenerationId, false, []);
    }

    private T? ReadRecord<T>(string path, Func<T, bool> valid) where T : class
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var document = SessionSnapshotStore.ReadBoundedDocument(path);
            var record = document.RootElement.Deserialize<T>();
            if (record is null || !valid(record)) throw new JsonException("The recovery file has an invalid schema or identity.");
            return record;
        }
        catch (Exception error) when (SessionSnapshotStore.IsStorageError(error))
        { ReportSaveFailure(error); return null; }
    }

    private void PreserveInvalid(string path)
    {
        if (!File.Exists(path)) return;
        // Existing valid backups are never replaced by startup. Other records
        // are retained too, making corrupt-marker decisions inspectable.
        SessionSnapshotStore.PreserveFile(path, "previous");
    }
    private void WriteState()
    {
        if (state is null) return;
        if (File.Exists(StatePath))
        {
            try
            {
                using var document = SessionSnapshotStore.ReadBoundedDocument(StatePath);
                var old = document.RootElement.Deserialize<RecoveryPendingState>();
                if (old is null || old.SchemaVersion != 1 || !SessionSnapshotStore.ValidId(old.GenerationId) ||
                    old.ExcludedEntryIds is not { Count: <= 100 } || !old.ExcludedEntryIds.All(SessionSnapshotStore.ValidId) || !ValidProgress(old))
                    throw new JsonException("The recovery state is invalid.");
            }
            catch (Exception error) when (SessionSnapshotStore.IsStorageError(error)) { PreserveInvalid(StatePath); }
        }
        SessionSnapshotStore.WriteAtomic(StatePath, state);
    }
    private void DiscardProtected()
    {
        // Write exclusion first so a failed/partial file deletion cannot bring
        // discarded entries back. Delete the state only after its backup.
        if (pending is not null)
        {
            state = new(1, pending.GenerationId, false,
                pending.Windows.SelectMany(window => window.Tabs).Select(tab => tab.EntryId).ToArray());
            WriteState();
        }
        File.Delete(BackupPath);
        File.Delete(StatePath);
        pending = null; state = null;
    }
    private static void RemovePreservedCopies()
    {
        foreach (var pattern in new[] { "tabs.legacy-*.json", "tabs.corrupt-*.json", "recovery-backup.previous-*.json" })
            foreach (var path in Directory.EnumerateFiles(ProfilePaths.DataDirectory, pattern, SearchOption.TopDirectoryOnly))
            { ProfilePaths.AssertNoLinks(path); File.Delete(path); }
    }
    private static bool SameSite(string first, string second) => string.Equals(first, second, StringComparison.Ordinal) ||
        (Uri.TryCreate(first, UriKind.Absolute, out var a) && Uri.TryCreate(second, UriKind.Absolute, out var b) &&
        (a.Scheme is "http" or "https") && (b.Scheme is "http" or "https") &&
        string.Equals(a.GetLeftPart(UriPartial.Authority), b.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase));

    internal void RebindStartupEntry(string oldSessionId, string newSessionId)
    {
        lock (SessionSnapshotStore.SyncRoot)
            foreach (var key in restoredSessions.Where(pair => pair.Value == oldSessionId).Select(pair => pair.Key).ToArray())
                restoredSessions[key] = newSessionId;
    }

    internal void ReconcileLiveOwners(IReadOnlySet<string> existingSessions)
    {
        lock (SessionSnapshotStore.SyncRoot)
            foreach (var key in restoredSessions.Where(pair => !existingSessions.Contains(pair.Value)).Select(pair => pair.Key).ToArray())
            { restoredSessions.Remove(key); restored.Remove(key); }
    }

    internal void SavePartialProgress(string generationId)
    {
        lock (SessionSnapshotStore.SyncRoot)
        {
            if (pending is null || state is null || SessionSnapshotStore.CurrentGeneration is not { } current ||
                current.GenerationId != generationId || current.RunId != RunId) return;
            var sessions = current.Windows.SelectMany(window => window.Tabs).Select(tab => tab.Tab.SessionId).ToHashSet(StringComparer.Ordinal);
            var durable = restoredSessions.Where(pair => sessions.Contains(pair.Value)).ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
            state = state with { RestoredSessions = durable, AcknowledgedGenerationId = generationId };
            WriteState();
        }
    }

    private static bool ValidProgress(RecoveryPendingState state) =>
        (state.AcknowledgedGenerationId is null || SessionSnapshotStore.ValidId(state.AcknowledgedGenerationId)) &&
        (state.RestoredSessions is null || state.RestoredSessions.Count <= 100 &&
            state.RestoredSessions.All(pair => SessionSnapshotStore.ValidId(pair.Key) && SessionSnapshotStore.ValidId(pair.Value)) &&
            state.RestoredSessions.Values.Distinct(StringComparer.Ordinal).Count() == state.RestoredSessions.Count);

    private IDisposable AcquireMarkerLease()
    {
        try
        {
            if (!markerOwnership.WaitOne(TimeSpan.FromSeconds(10)))
                throw new IOException("Another recovery operation is updating this profile. Try again.");
        }
        catch (AbandonedMutexException) { /* The crashed owner released its lease. */ }
        return new MarkerLease(markerOwnership);
    }
    private sealed class MarkerLease(Mutex mutex) : IDisposable
    {
        public void Dispose() => mutex.ReleaseMutex();
    }
}
