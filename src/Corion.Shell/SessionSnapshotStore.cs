using System.IO;
using System.Text.Json;
using System.Security.Cryptography;

namespace Corion.Shell;

/// <summary>Only normal, unburned tabs may be passed to the snapshot store.</summary>
public sealed record SavedTab(string Address, string SessionId, bool IsPinned, bool KeepAwake,
    string? GroupId = null, string? GroupName = null, bool GroupCollapsed = false, bool IsVertical = false, bool IsSelected = false,
    int SplitPosition = 0);

public static class SessionSnapshotStore
{
    static SessionSnapshotStore() { }
    internal const int MaximumTabs = 100, MaximumWindows = 10;
    internal const long MaximumBytes = 5 * 1024 * 1024;
    internal static object SyncRoot { get; } = new();
    private static string FilePath => ProfilePaths.FilePath("tabs.json");
    private static readonly CoalescingSnapshotWriter<SnapshotWrite> Writer = new(WriteQueued, "Tab session");
    private static RecoveryCoordinator? recovery;
    private static long clearingGeneration;
    private static RecoveryGeneration? current;
    private static bool loaded, legacy;
    private static Exception? lastError;
    internal static Exception? LastError { get { lock (SyncRoot) return lastError; } }
    internal static long ClearingGeneration { get { lock (SyncRoot) return clearingGeneration; } }

    internal static void AttachRecovery(RecoveryCoordinator coordinator)
    {
        lock (SyncRoot) recovery = coordinator;
    }

    public static IReadOnlyList<SavedTab> Read() => ReadGeneration()?.Windows.SelectMany(window => window.Tabs)
        .Where(tab => tab.Problem is null).Select(tab => tab.Tab).ToArray() ?? [];

    internal static RecoveryGeneration? ReadGeneration()
    {
        lock (SyncRoot)
        {
            if (loaded) return current;
            loaded = true;
            try
            {
                if (!File.Exists(FilePath)) return null;
                using var document = ReadBoundedDocument(FilePath);
                if (document.RootElement.ValueKind == JsonValueKind.Array)
                {
                    legacy = true;
                    var tabs = document.RootElement.Deserialize<List<SavedTab>>() ?? [];
                    current = Normalize(new(1, NewId(), NewId(), File.GetLastWriteTimeUtc(FilePath),
                        [new(NewId(), 0, tabs.Select(tab => new RecoveryTabSnapshot(NewId(), tab)).ToArray())]));
                }
                else current = Normalize(document.RootElement.Deserialize<RecoveryGeneration>() ??
                    throw new JsonException("The tab snapshot is empty."));
            }
            catch (Exception error) when (IsStorageError(error))
            {
                lastError = error;
                CrashLog.Write("Tab snapshot could not be read; original retained", error);
            }
            return current;
        }
    }

    public static void Save(IEnumerable<SavedTab> tabs)
    {
        ArgumentNullException.ThrowIfNull(tabs);
        SaveWindows([new(NewId(), 0, tabs.Take(MaximumTabs).Select(tab => new RecoveryTabSnapshot(tab.SessionId, tab)).ToArray())]);
    }

    internal static void SaveWindows(IEnumerable<RecoveryWindowSnapshot> windows)
    {
        SnapshotWrite write;
        lock (SyncRoot)
        {
            if (recovery is { CanSaveSnapshots: false }) return;
            write = new(clearingGeneration, CreateGeneration(windows));
        }
        Writer.Enqueue(write);
    }

    internal static async Task FlushAsync()
    {
        await Writer.FlushAsync().ConfigureAwait(false);
        if (LastError is { } error) throw new IOException("The tab snapshot was not durably saved.", error);
    }

    internal static void SaveDurably(IEnumerable<SavedTab> tabs) => SaveWindowsDurably(
        [new(NewId(), 0, tabs.Take(MaximumTabs).Select(tab => new RecoveryTabSnapshot(tab.SessionId, tab)).ToArray())]);

    internal static string SaveWindowsDurably(IEnumerable<RecoveryWindowSnapshot> windows)
    {
        lock (SyncRoot)
        {
            if (recovery is { CanSaveSnapshots: false })
                throw new InvalidOperationException("Session saving is paused while recovery or a data clear is running.");
            clearingGeneration++;
            var generation = CreateGeneration(windows);
            WriteCurrent(generation);
            return generation.GenerationId;
        }
    }

    public static void Clear()
    {
        if (recovery is { } coordinator) coordinator.Clear();
        else { lock (SyncRoot) ClearCore(); }
    }

    internal static void ClearCore()
    {
        clearingGeneration++;
        ReadGeneration();
        var empty = new RecoveryGeneration(1, NewId(), recovery?.RunId ?? NewId(), DateTimeOffset.UtcNow, []);
        WriteAtomic(FilePath, empty);
        current = empty; loaded = true; legacy = false; lastError = null;
    }

    internal static RecoveryGeneration? CurrentGeneration { get { lock (SyncRoot) return current; } }
    internal static void FenceQueuedWrites() { lock (SyncRoot) clearingGeneration++; }
    internal static void InvalidateCurrentGeneration()
    {
        lock (SyncRoot) { clearingGeneration++; current = null; loaded = true; legacy = false; }
    }
    internal static string? CurrentFileFingerprint()
    {
        if (!File.Exists(FilePath)) return null;
        using var stream = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length > MaximumBytes) return null;
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static RecoveryGeneration CreateGeneration(IEnumerable<RecoveryWindowSnapshot> windows) =>
        Normalize(new(1, NewId(), recovery?.RunId ?? NewId(), DateTimeOffset.UtcNow, windows.Take(MaximumWindows).ToArray()));

    private static void WriteQueued(SnapshotWrite write)
    {
        lock (SyncRoot)
        {
            if (write.ClearingGeneration != clearingGeneration || recovery is { CanSaveSnapshots: false }) return;
            WriteCurrent(write.Generation);
        }
    }

    private static void WriteCurrent(RecoveryGeneration generation)
    {
        try
        {
            ReadGeneration();
            if (legacy && File.Exists(FilePath)) PreserveFile(FilePath, "legacy");
            PreserveUnreadableFile();
            WriteAtomic(FilePath, generation);
            current = generation; loaded = true; legacy = false; lastError = null;
            recovery?.SnapshotWritten(generation);
        }
        catch (Exception error)
        {
            lastError = error;
            recovery?.ReportSaveFailure(error);
            throw;
        }
    }

    private static void PreserveUnreadableFile()
    {
        if (loaded && current is null && lastError is not null && File.Exists(FilePath)) PreserveFile(FilePath, "corrupt");
    }

    internal static RecoveryGeneration Normalize(RecoveryGeneration generation)
    {
        if (generation.SchemaVersion != 1 || !ValidId(generation.GenerationId) || !ValidId(generation.RunId) ||
            generation.Windows is null || generation.Timestamp == default)
            throw new JsonException("The recovery snapshot schema or identity is invalid.");
        var windows = new List<RecoveryWindowSnapshot>();
        var windowIds = new HashSet<string>(StringComparer.Ordinal);
        var entryIds = new HashSet<string>(StringComparer.Ordinal);
        var sessions = new HashSet<string>(StringComparer.Ordinal);
        var warnings = (generation.Warnings ?? []).Where(text => text is { Length: > 0 and <= 512 }).Take(20).ToList();
        var count = 0;
        foreach (var window in generation.Windows.OrderBy(window => window?.Order ?? int.MaxValue))
        {
            if (window is null || window.Tabs is null || !ValidId(window.WindowId) || !windowIds.Add(window.WindowId))
            { warnings.Add("A window with invalid or duplicate identity was omitted."); continue; }
            if (windows.Count == MaximumWindows || count == MaximumTabs)
            { warnings.Add("Recovery is limited to 100 tabs across 10 windows."); break; }
            var tabs = new List<RecoveryTabSnapshot>();
            var selected = false;
            foreach (var entry in window.Tabs)
            {
                if (count == MaximumTabs) { warnings.Add("Recovery is limited to 100 tabs across 10 windows."); break; }
                if (entry is null || entry.Tab is null || !ValidId(entry.EntryId) || !entryIds.Add(entry.EntryId))
                { warnings.Add("A tab with invalid or duplicate identity was omitted."); continue; }
                var saved = entry.Tab;
                var issue = entry.Problem is { Length: > 0 and <= 512 } ? entry.Problem : null;
                if (!ValidId(saved.SessionId) || !sessions.Add(saved.SessionId)) issue = "This tab has an invalid or duplicate session identity.";
                if (!TryNormalizeAddress(saved.Address, out var address)) issue = "This destination is incompatible with recovery.";
                var group = !saved.IsPinned && !saved.IsVertical && ValidId(saved.GroupId) &&
                    saved.GroupName is { Length: > 0 and <= 40 } && !saved.GroupName.Any(char.IsControl);
                var isSelected = saved.IsSelected && !selected;
                selected |= isSelected;
                tabs.Add(entry with { Title = (entry.Title ?? "")[..Math.Min(entry.Title?.Length ?? 0, 512)], Problem = issue,
                    Tab = saved with { Address = address ?? "", GroupId = group ? saved.GroupId : null,
                        GroupName = group ? saved.GroupName : null, GroupCollapsed = group && saved.GroupCollapsed,
                        IsSelected = isSelected } });
                count++;
            }
            if (tabs.Count > 0) windows.Add(window with { Order = windows.Count, Tabs = tabs.ToArray() });
        }
        return generation with { Windows = windows.ToArray(), Warnings = warnings.Distinct().Take(20).ToArray() };
    }

    internal static bool TryNormalizeAddress(string? address, out string? normalized)
    {
        normalized = null;
        if (address is null || address.Length > 8192 || !Uri.TryCreate(address, UriKind.Absolute, out var uri) ||
            !string.IsNullOrEmpty(uri.UserInfo)) return false;
        if ((uri.Scheme is "http" or "https" && !string.IsNullOrEmpty(uri.Host)) ||
            (uri.Scheme == "corion" && uri.Host is "start" or "settings") || uri.AbsoluteUri == "about:blank")
        { normalized = uri.AbsoluteUri; return true; }
        if (uri.IsFile)
        {
            var page = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "Pages"));
            if (string.Equals(Path.GetDirectoryName(uri.LocalPath), page, StringComparison.OrdinalIgnoreCase))
            {
                if (string.Equals(Path.GetFileName(uri.LocalPath), "start.html", StringComparison.OrdinalIgnoreCase)) normalized = "corion://start";
                if (string.Equals(Path.GetFileName(uri.LocalPath), "settings.html", StringComparison.OrdinalIgnoreCase)) normalized = "corion://settings";
            }
        }
        return normalized is not null;
    }

    internal static JsonDocument ReadBoundedDocument(string path)
    {
        ProfilePaths.AssertNoLinks(path);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length > MaximumBytes) throw new IOException("The recovery file exceeds 5 MiB.");
        return JsonDocument.Parse(stream, new JsonDocumentOptions { MaxDepth = 32 });
    }

    internal static void WriteAtomic<T>(string path, T value)
    {
        ProfilePaths.AssertNoLinks(path);
        Directory.CreateDirectory(ProfilePaths.DataDirectory);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value, new JsonSerializerOptions { WriteIndented = true });
        if (bytes.LongLength > MaximumBytes) throw new IOException("The recovery snapshot exceeds 5 MiB.");
        var temporary = ProfilePaths.FilePath(".recovery-" + NewId() + ".tmp");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { stream.Write(bytes); stream.Flush(flushToDisk: true); }
            File.Move(temporary, path, overwrite: true);
        }
        finally { try { File.Delete(temporary); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { } }
    }

    internal static void PreserveFile(string path, string label)
    {
        var target = ProfilePaths.FilePath(Path.GetFileNameWithoutExtension(path) + "." + label + "-" + NewId() + ".json");
        ProfilePaths.AssertNoLinks(path);
        if (new FileInfo(path).Length > MaximumBytes)
        {
            // Retain an oversized corrupt input without copying unbounded data.
            File.Move(path, target);
            return;
        }
        using var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var destination = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        source.CopyTo(destination); destination.Flush(flushToDisk: true);
    }
    internal static bool ValidId(string? id) => Guid.TryParseExact(id, "N", out var value) && value != Guid.Empty;
    internal static string NewId() => Guid.NewGuid().ToString("N");
    internal static bool IsStorageError(Exception error) => error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException;
    private sealed record SnapshotWrite(long ClearingGeneration, RecoveryGeneration Generation);
}
