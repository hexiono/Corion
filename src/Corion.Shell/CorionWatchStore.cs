using System.Security.Cryptography;
using System.Text;

namespace Corion.Shell;

internal enum WatchStatus { NotChecked, Unchanged, Changed, Offline, NeedsLogin, MissingTarget, Failed }
internal sealed record WatchTarget(string Selector, string Tag, string Before, string After);
internal sealed record WatchRecord(string Id, SourceReference Source, QuoteAnchor Anchor, WatchTarget Target, string Baseline,
    int IntervalMinutes, bool Paused, DateTimeOffset? CheckedAt = null, WatchStatus Status = WatchStatus.NotChecked, string LatestText = "", string Detail = "");
internal sealed record WatchUndo(WatchRecord Record, int Position, int Generation);
internal sealed class CorionWatchStore
{
    private readonly object gate = new(); private int checking;
    private readonly BoundedProfileStore<WatchRecord> store = new("watches.json", MaximumWatches, 2 * 1024 * 1024, Valid);
    internal int Generation => store.Generation;
    internal bool IsChecking => Volatile.Read(ref checking) != 0;
    internal bool TryBeginCheck() => Interlocked.CompareExchange(ref checking, 1, 0) == 0;
    internal void EndCheck() => Interlocked.Exchange(ref checking, 0);
    internal event Action<WatchRecord>? Changed;
    internal event Action? ScheduleChanged;
    internal WatchRecord[] List() => store.Read();
    internal void Save(WatchRecord record, int generation, bool create = false, WatchRecord? expected = null, Func<bool>? authorized = null)
    {
        lock (gate)
        {
            var current = List(); if (expected is not null && current.SingleOrDefault(r => r.Id == expected.Id) != expected) throw new InvalidOperationException("Watch changed. Reload before accepting its text.");
            if (create && current.Any(r => r.Id == record.Id)) throw new InvalidOperationException("Watch already exists.");
            if (!create && current.All(r => r.Id != record.Id)) throw new InvalidOperationException("Watch was removed.");
            store.Write(current.Where(r => r.Id != record.Id).Append(record), generation, authorized);
        }
        ScheduleChanged?.Invoke();
    }
    internal void Complete(WatchRecord original, WatchStatus status, string text, string detail, int generation, Func<bool> current)
    {
        WatchRecord next;
        lock (gate)
        {
            var all = List(); if (all.SingleOrDefault(r => r.Id == original.Id) != original) throw new OperationCanceledException("Watch changed during check.");
            next = original with { CheckedAt = DateTimeOffset.UtcNow, Status = status, LatestText = text, Detail = detail };
            store.Write(all.Select(r => r.Id == next.Id ? next : r), generation, current);
        }
        if (status == WatchStatus.Changed && original.Status != WatchStatus.Changed) Changed?.Invoke(next);
    }
    internal void Remove(string id) { lock (gate) { var epoch = Generation; store.Write(List().Where(r => r.Id != id), epoch); } ScheduleChanged?.Invoke(); }
    internal const int MaximumWatches = 20;
    /// <summary>Removes a watch and returns what Undo needs: the record, its list position and the library generation.</summary>
    internal WatchUndo? RemoveWithUndo(string id)
    {
        WatchUndo removed;
        lock (gate)
        {
            var epoch = Generation; var all = List(); var index = Array.FindIndex(all, r => r.Id == id);
            if (index < 0) return null;
            store.Write(all.Where(r => r.Id != id), epoch); removed = new(all[index], index, epoch);
        }
        ScheduleChanged?.Invoke(); return removed;
    }
    /// <summary>
    /// Restores a removed watch with its original ID and position. A clear since the removal (the store
    /// generation changed), a re-created ID or a full library refuses the undo.
    /// </summary>
    internal void Restore(WatchUndo undo)
    {
        lock (gate)
        {
            if (undo.Generation != Generation) throw new InvalidOperationException("Watches were cleared, so this removal can no longer be undone.");
            var all = List().ToList();
            if (all.Any(r => r.Id == undo.Record.Id)) throw new InvalidOperationException("This watch has already been restored.");
            if (all.Count >= MaximumWatches) throw new InvalidOperationException("The Watch library is full. Remove another watch before undoing.");
            all.Insert(Math.Clamp(undo.Position, 0, all.Count), undo.Record);
            store.Write(all, undo.Generation);
        }
        ScheduleChanged?.Invoke();
    }
    internal void SetPaused(string id, bool paused) { lock (gate) { var epoch = Generation; var record = List().Single(r => r.Id == id); Save(record with { Paused = paused }, epoch); } }
    internal void Clear() { store.Clear(); ScheduleChanged?.Invoke(); }
    internal static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value.Replace("\r\n", "\n").Trim())));
    private static bool Valid(WatchRecord r) => Guid.TryParseExact(r.Id, "N", out _) && r.Source is not null && PageAnnotationStore.TryAddress(r.Source.Address, out _) &&
        r.Source.Title.Length <= 512 && r.Anchor is not null && r.Anchor.Exact.Length is > 0 and <= 4000 && r.Target is not null &&
        r.Target.Selector.Length is > 0 and <= 1500 && r.Target.Tag.Length is > 0 and <= 30 && r.Target.Before.Length <= 64 && r.Target.After.Length <= 64 &&
        r.Baseline.Length is > 0 and <= 4000 && r.LatestText.Length <= 4000 && r.Detail.Length <= 512 && r.IntervalMinutes is 15 or 30 or 60 && Enum.IsDefined(r.Status);
}
