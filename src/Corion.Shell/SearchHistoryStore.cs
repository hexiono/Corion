using System.IO;
using System.Text.Json;

namespace Corion.Shell;

internal sealed record SearchHistoryEntry(string Id, string Query, DateTimeOffset SearchedAt, string SessionId);

/// <summary>Local submitted searches only. Private tabs never enter this store.</summary>
internal sealed class SearchHistoryStore
{
    internal const int MaximumEntries = 500;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };
    private readonly string filePath;
    private readonly CoalescingSnapshotWriter<SearchHistoryEntry[]> writer;
    public Exception? SaveError => writer.LastError;
    private SearchHistoryEntry[] entries = [];
    public Exception? LoadError { get; private set; }
    public IReadOnlyList<SearchHistoryEntry> Entries => Array.AsReadOnly(entries);
    public event Action? Changed;
    internal event Action? Clearing;
    internal event Action<string>? RemovingSession;
    internal event Action? QueryReferencesChanged;

    public SearchHistoryStore() : this(ProfilePaths.FilePath("search-history.json")) { }

    internal SearchHistoryStore(string filePath)
    {
        this.filePath = filePath;
        writer = new CoalescingSnapshotWriter<SearchHistoryEntry[]>(WriteFile, "Search history");
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        writer.StatusChanged += () =>
        {
            if (dispatcher is not null && !dispatcher.HasShutdownStarted)
                dispatcher.BeginInvoke(new Action(NotifyChanged), System.Windows.Threading.DispatcherPriority.Background);
        };
        try { entries = Read(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        { LoadError = error; }
    }

    public SearchHistoryEntry? Record(string query, string sessionId, bool isPrivate, DateTimeOffset? searchedAt = null)
    {
        if (isPrivate) return null;
        query = query.Trim();
        if (query.Length is 0 or > 2048 || !Guid.TryParseExact(sessionId, "N", out _))
            throw new ArgumentException("Invalid search history entry.");
        RecoverRead();
        var previous = entries.FirstOrDefault(entry => string.Equals(entry.Query, query, StringComparison.OrdinalIgnoreCase));
        var next = new SearchHistoryEntry(previous?.Id ?? Guid.NewGuid().ToString("N"), query,
            searchedAt ?? DateTimeOffset.UtcNow, sessionId);
        entries = new[] { next }.Concat(entries.Where(entry => entry.Id != previous?.Id)).Take(MaximumEntries).ToArray();
        writer.Enqueue(entries);
        QueryReferencesChanged?.Invoke();
        NotifyChanged();
        return next;
    }

    public IReadOnlyList<SearchHistoryEntry> Suggest(string? input, int limit = 8) =>
        entries.Where(entry => string.IsNullOrWhiteSpace(input) ||
            entry.Query.Contains(input.Trim(), StringComparison.OrdinalIgnoreCase))
        .Take(Math.Clamp(limit, 0, MaximumEntries)).ToArray();

    public void Remove(string id)
    {
        RecoverRead();
        var next = entries.Where(entry => entry.Id != id).ToArray();
        if (next.Length != entries.Length) Save(next);
    }

    public void RemoveSession(string sessionId)
    {
        RemovingSession?.Invoke(sessionId);
        RecoverRead();
        var next = entries.Where(entry => entry.SessionId != sessionId).ToArray();
        if (next.Length != entries.Length) Save(next);
    }

    // Explicit Clear can also recover an unreadable history file.
    public void Clear() { Clearing?.Invoke(); Save([]); }

    private void RecoverRead()
    {
        if (LoadError is null) return;
        entries = Read();
        LoadError = null;
    }

    private SearchHistoryEntry[] Read()
    {
        try
        {
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > 4 * 1024 * 1024) throw new InvalidDataException("Search history is too large.");
            var saved = JsonSerializer.Deserialize<SearchHistoryEntry[]>(stream, JsonOptions)
                ?? throw new InvalidDataException("Search history is empty.");
            if (saved.Length > MaximumEntries || saved.Any(entry => entry is null ||
                !Guid.TryParseExact(entry.Id, "N", out _) || !Guid.TryParseExact(entry.SessionId, "N", out _) ||
                string.IsNullOrWhiteSpace(entry.Query) || entry.Query.Length > 2048) ||
                saved.Select(entry => entry.Id).Distinct(StringComparer.Ordinal).Count() != saved.Length)
                throw new InvalidDataException("Search history contains invalid entries.");
            return saved;
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        { return []; }
    }

    private void Save(SearchHistoryEntry[] next)
    {
        writer.WriteImmediately(next);
        entries = next;
        LoadError = null;
        QueryReferencesChanged?.Invoke();
        NotifyChanged();
    }

    internal Task FlushAsync() => writer.FlushAsync();

    private void WriteFile(SearchHistoryEntry[] next)
    {
        var directory = Path.GetDirectoryName(filePath)!;
        Directory.CreateDirectory(directory);
        var temporaryPath = Path.Combine(directory, ".search-history-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, next, JsonOptions);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporaryPath, filePath, overwrite: true);
        }
        finally
        {
            try { File.Delete(temporaryPath); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    private void NotifyChanged()
    {
        if (Changed is { } changed)
            foreach (Action handler in changed.GetInvocationList())
                try { handler(); }
                catch (Exception error) { System.Diagnostics.Trace.TraceError("History observer failed: {0}", error); }
    }
}
