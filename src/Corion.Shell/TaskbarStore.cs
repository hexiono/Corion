using System.IO;
using System.Text.Json;

namespace Corion.Shell;

internal sealed record TaskbarFavourite(string Id, string Title, string Url);
internal sealed record TaskbarVisit(string Id, string Url, string Title, string SessionId, int Count, DateTimeOffset VisitedAt);
internal sealed record TaskbarClosed(string Id, string Url, string Title, string SessionId, DateTimeOffset ClosedAt);
internal sealed record TaskbarDestination(string Id, string Url, string Title);

/// <summary>Normal browsing metadata only; Favourites require an explicit Settings action.</summary>
internal sealed class TaskbarStore
{
    internal const int MaximumFavourites = 8;
    private const int MaximumVisits = 1000, MaximumClosed = 100, MaximumBytes = 8 * 1024 * 1024;
    private sealed record Document(int Version, TaskbarFavourite[] Favourites, TaskbarVisit[] Visits,
        TaskbarClosed[] Closed, string[] HiddenUrls);
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private readonly string path = ProfilePaths.FilePath("taskbar.json");
    private Document document = Empty();
    private readonly CoalescingSnapshotWriter<Document> writer;
    public string? SaveError => writer.LastError?.Message;
    public string? LoadError { get; private set; }
    public IReadOnlyList<TaskbarFavourite> Favourites => Array.AsReadOnly(document.Favourites);
    public bool IsHidden(string url) => document.HiddenUrls.Contains(url, StringComparer.Ordinal);
    public event Action? Changed;

    public TaskbarStore()
    {
        writer = new CoalescingSnapshotWriter<Document>(WriteFile, "Browsing metadata");
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        writer.StatusChanged += () =>
        {
            if (dispatcher is not null && !dispatcher.HasShutdownStarted)
                dispatcher.BeginInvoke(new Action(NotifyChanged), System.Windows.Threading.DispatcherPriority.Background);
        };
        try { document = Read(); }
        catch (Exception error) when (IsStorageFailure(error)) { LoadError = error.Message; }
    }

    public static string NormalizeUrl(string input, bool allowDomain = false)
    {
        if (string.IsNullOrWhiteSpace(input)) throw new ArgumentException("A website address is required.");
        input = input.Trim();
        if (allowDomain && !input.Contains("://", StringComparison.Ordinal)) input = "https://" + input;
        if (input.Length is 0 or > 2048 || input.Any(character => char.IsControl(character) || char.IsWhiteSpace(character)) ||
            !Uri.TryCreate(input, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") ||
            uri.Host.Length == 0 || uri.UserInfo.Length != 0 || uri.AbsoluteUri.Length > 2048)
            throw new ArgumentException("Enter a valid HTTP or HTTPS website address without credentials.");
        return uri.AbsoluteUri;
    }

    public static string CleanTitle(string? title, string url)
    {
        var text = new string((title ?? string.Empty).Where(character => !char.IsControl(character)).ToArray()).Trim();
        if (text.Length == 0) text = new Uri(url).Host;
        return text.Length > 120 ? text[..120] : text;
    }

    public void RecordVisit(string url, string? title, string sessionId)
    {
        url = NormalizeUrl(url);
        RequireId(sessionId);
        EnsureReadable();
        var prior = document.Visits.FirstOrDefault(entry => entry.Url == url && entry.SessionId == sessionId);
        var visit = new TaskbarVisit(prior?.Id ?? NewId(), url, CleanTitle(title, url), sessionId,
            Math.Min((prior?.Count ?? 0) + 1, 1_000_000), DateTimeOffset.UtcNow);
        QueueSave(document with { Visits = new[] { visit }.Concat(document.Visits.Where(entry => entry.Id != visit.Id)).Take(MaximumVisits).ToArray() });
    }

    /// <summary>Visits brought in from another browser (welcome step / setup import), so the start page can fill itself.
    /// Kept under one import session; a site already in the list keeps the higher count.</summary>
    public int SeedVisits(IEnumerable<(string Url, string Title, int Count)> visits)
    {
        EnsureReadable();
        const string importSession = "1a2b3c4d5e6f40718293a4b5c6d7e8f9";
        var next = document.Visits.ToList();
        var added = 0;
        foreach (var (raw, title, count) in visits)
        {
            string url;
            try { url = NormalizeUrl(raw); } catch (ArgumentException) { continue; }
            if (FaviconService.IsInternalAddress(url) || IsHidden(url)) continue;
            var prior = next.FindIndex(entry => entry.Url == url && entry.SessionId == importSession);
            var visit = new TaskbarVisit(prior >= 0 ? next[prior].Id : NewId(), url, CleanTitle(title, url), importSession,
                Math.Clamp(Math.Max(count, prior >= 0 ? next[prior].Count : 0), 1, 1_000_000), DateTimeOffset.UtcNow.AddDays(-1));
            if (prior >= 0) next[prior] = visit; else { next.Add(visit); added++; }
        }
        // Real visits stay first in the list; imported ones fill the space behind them.
        QueueSave(document with { Visits = next.Take(MaximumVisits).ToArray() });
        return added;
    }

    public void RecordClosed(IEnumerable<TaskbarClosed> entries)
    {
        var next = entries.ToArray();
        if (next.Length == 0) return;
        EnsureReadable();
        foreach (var entry in next) { RequireId(entry.Id); RequireId(entry.SessionId); NormalizeUrl(entry.Url); }
        QueueSave(document with { Closed = next.Concat(document.Closed).Take(MaximumClosed).ToArray() });
    }

    public IReadOnlyList<TaskbarDestination> MostVisited() => document.Visits
        .Where(entry => !IsHidden(entry.Url))
        .GroupBy(entry => new Uri(entry.Url).GetLeftPart(UriPartial.Authority), StringComparer.OrdinalIgnoreCase)
        .OrderByDescending(group => group.Sum(entry => (long)entry.Count))
        .ThenByDescending(group => group.Max(entry => entry.VisitedAt))
        .Select(group => group.OrderByDescending(entry => entry.VisitedAt).First())
        .Select(entry => new TaskbarDestination(entry.Id, entry.Url, entry.Title)).ToArray();

    /// <summary>
    /// Visited pages whose address or title matches what is typed in the address
    /// bar (QA COR-015). Address prefix matches ("wiki" → wikipedia.org) rank first.
    /// </summary>
    public IReadOnlyList<TaskbarVisit> MatchVisits(string filter, int maximum)
    {
        filter = filter.Trim();
        if (filter.Length < 2 || maximum <= 0) return [];
        static string Bare(string url)
        {
            var text = url;
            var scheme = text.IndexOf("://", StringComparison.Ordinal);
            if (scheme >= 0) text = text[(scheme + 3)..];
            return text.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? text[4..] : text;
        }
        var bareFilter = Bare(filter);
        int Score(TaskbarVisit visit)
        {
            var bare = Bare(visit.Url);
            if (bare.StartsWith(bareFilter, StringComparison.OrdinalIgnoreCase)) return 3;
            if (visit.Title.Contains(filter, StringComparison.OrdinalIgnoreCase)) return 2;
            return bare.Contains(bareFilter, StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        }
        return document.Visits.Where(visit => !IsHidden(visit.Url))
            .Select(visit => (Visit: visit, Score: Score(visit))).Where(match => match.Score > 0)
            .GroupBy(match => match.Visit.Url, StringComparer.Ordinal)
            .Select(group => group.OrderByDescending(match => match.Visit.VisitedAt).First())
            .OrderByDescending(match => match.Score).ThenByDescending(match => match.Visit.Count)
            .ThenByDescending(match => match.Visit.VisitedAt)
            .Take(maximum).Select(match => match.Visit).ToArray();
    }

    public IReadOnlyList<TaskbarDestination> RecentlyVisited() => document.Visits
        .Where(entry => !IsHidden(entry.Url)).OrderByDescending(entry => entry.VisitedAt)
        .DistinctBy(entry => entry.Url).Select(entry => new TaskbarDestination(entry.Id, entry.Url, entry.Title)).ToArray();

    public IReadOnlyList<TaskbarDestination> RecentlyClosed() => document.Closed
        .Where(entry => !IsHidden(entry.Url)).OrderByDescending(entry => entry.ClosedAt)
        .DistinctBy(entry => entry.Url).Select(entry => new TaskbarDestination(entry.Id, entry.Url, entry.Title)).ToArray();

    public string? Resolve(string id)
    {
        if (!Guid.TryParseExact(id, "N", out _)) return null;
        return document.Favourites.FirstOrDefault(entry => entry.Id == id)?.Url ??
            document.Visits.FirstOrDefault(entry => entry.Id == id)?.Url ?? document.Closed.FirstOrDefault(entry => entry.Id == id)?.Url;
    }

    public void AddFavourite(string title, string url)
    {
        EnsureReadable();
        url = NormalizeUrl(url, allowDomain: true);
        if (document.Favourites.Length >= MaximumFavourites) throw new ArgumentException("You can save up to 8 taskbar Favourites.");
        if (document.Favourites.Any(entry => entry.Url == url)) throw new ArgumentException("This website is already a Favourite.");
        Save(document with { Favourites = document.Favourites.Append(new TaskbarFavourite(NewId(), CleanTitle(title, url), url)).ToArray(),
            HiddenUrls = document.HiddenUrls.Where(entry => entry != url).ToArray() });
    }

    public void EditFavourite(string id, string title, string url)
    {
        EnsureReadable();
        var index = FavouriteIndex(id);
        url = NormalizeUrl(url, allowDomain: true);
        if (document.Favourites.Any(entry => entry.Id != id && entry.Url == url)) throw new ArgumentException("This website is already a Favourite.");
        var next = document.Favourites.ToArray();
        // New identity when a website changes; previously pinned links become stale safely.
        next[index] = new TaskbarFavourite(next[index].Url == url ? id : NewId(), CleanTitle(title, url), url);
        Save(document with { Favourites = next });
    }

    public void RemoveFavourite(string id)
    {
        EnsureReadable(); FavouriteIndex(id);
        Save(document with { Favourites = document.Favourites.Where(entry => entry.Id != id).ToArray() });
    }

    public void MoveFavourite(string id, int offset)
    {
        EnsureReadable();
        var index = FavouriteIndex(id);
        var target = index + offset;
        if (offset is not (-1 or 1) || target < 0 || target >= document.Favourites.Length) throw new ArgumentException("Cannot move this Favourite further.");
        var next = document.Favourites.ToArray();
        (next[index], next[target]) = (next[target], next[index]);
        Save(document with { Favourites = next });
    }

    public void RestoreFavourite(string id)
    {
        EnsureReadable(); var index = FavouriteIndex(id);
        var next = document.Favourites.ToArray();
        next[index] = next[index] with { Id = NewId() };
        Save(document with { Favourites = next, HiddenUrls = document.HiddenUrls.Where(url => url != next[index].Url).ToArray() });
    }

    public void HideUrls(IEnumerable<string> urls)
    {
        EnsureReadable();
        var next = urls.Select(url => NormalizeUrl(url)).Concat(document.HiddenUrls).Distinct(StringComparer.Ordinal).Take(2048).ToArray();
        if (!next.SequenceEqual(document.HiddenUrls)) Save(document with { HiddenUrls = next });
    }

    public void RemoveSession(string sessionId)
    {
        EnsureReadable();
        var visits = document.Visits.Where(entry => entry.SessionId != sessionId).ToArray();
        var closed = document.Closed.Where(entry => entry.SessionId != sessionId).ToArray();
        var retainedUrls = visits.Select(entry => entry.Url).Concat(closed.Select(entry => entry.Url)).Concat(document.Favourites.Select(entry => entry.Url)).ToHashSet(StringComparer.Ordinal);
        Save(document with { Visits = visits, Closed = closed, HiddenUrls = document.HiddenUrls.Where(retainedUrls.Contains).ToArray() });
    }

    public void ClearHistory()
    {
        EnsureReadable();
        var favouriteUrls = document.Favourites.Select(entry => entry.Url).ToHashSet(StringComparer.Ordinal);
        Save(document with { Visits = [], Closed = [], HiddenUrls = document.HiddenUrls.Where(favouriteUrls.Contains).ToArray() });
    }

    // Explicit recovery only. Keep an untouched backup because unreadable Favourites
    // cannot safely be distinguished from history. Never reset during Burn or Clear.
    public string? RecoverUnreadable()
    {
        if (LoadError is null) throw new InvalidOperationException("Taskbar data does not need recovery.");
        Document? readable = null;
        try { readable = Read(); }
        catch (Exception error) when (IsStorageFailure(error)) { }
        if (readable is not null) { Save(readable); return null; }
        var backup = Path.Combine(Path.GetDirectoryName(path)!, "taskbar-recovery-" +
            DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + NewId() + ".json");
        File.Copy(path, backup, overwrite: false);
        Save(Empty());
        return backup;
    }

    private int FavouriteIndex(string id)
    {
        RequireId(id);
        var index = Array.FindIndex(document.Favourites, entry => entry.Id == id);
        return index >= 0 ? index : throw new ArgumentException("This Favourite no longer exists.");
    }

    private void EnsureReadable()
    {
        if (LoadError is null) return;
        document = Read(); LoadError = null;
    }

    private Document Read()
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > MaximumBytes) throw new InvalidDataException("Taskbar data is too large.");
            var saved = JsonSerializer.Deserialize<Document>(stream, JsonOptions) ?? throw new InvalidDataException("Taskbar data is empty.");
            if (saved.Version != 1 || saved.Favourites is null || saved.Visits is null || saved.Closed is null || saved.HiddenUrls is null ||
                saved.Favourites.Length > MaximumFavourites || saved.Visits.Length > MaximumVisits || saved.Closed.Length > MaximumClosed || saved.HiddenUrls.Length > 2048)
                throw new InvalidDataException("Taskbar data has an invalid format.");
            foreach (var entry in saved.Favourites) { if (entry is null) throw new InvalidDataException("Invalid Favourite."); ValidateEntry(entry.Id, entry.Url, entry.Title); }
            foreach (var entry in saved.Visits)
            {
                if (entry is null || entry.Count is < 1 or > 1_000_000) throw new InvalidDataException("Invalid visit.");
                ValidateEntry(entry.Id, entry.Url, entry.Title); RequireId(entry.SessionId);
            }
            foreach (var entry in saved.Closed) { if (entry is null) throw new InvalidDataException("Invalid closed tab."); ValidateEntry(entry.Id, entry.Url, entry.Title); RequireId(entry.SessionId); }
            foreach (var url in saved.HiddenUrls) NormalizeUrl(url);
            var ids = saved.Favourites.Select(entry => entry.Id).Concat(saved.Visits.Select(entry => entry.Id)).Concat(saved.Closed.Select(entry => entry.Id)).ToArray();
            if (ids.Distinct(StringComparer.Ordinal).Count() != ids.Length || saved.Favourites.Select(entry => entry.Url).Distinct(StringComparer.Ordinal).Count() != saved.Favourites.Length)
                throw new InvalidDataException("Taskbar data contains duplicate entries.");
            return saved;
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return Empty(); }
    }

    private void Save(Document next)
    {
        writer.WriteImmediately(next);
        document = next;
        LoadError = null;
        NotifyChanged();
    }

    private void QueueSave(Document next)
    {
        document = next;
        writer.Enqueue(next);
        NotifyChanged();
    }

    internal Task FlushAsync() => writer.FlushAsync();

    private void WriteFile(Document next)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(next, JsonOptions);
        if (bytes.Length > MaximumBytes) throw new InvalidDataException("Taskbar data is too large to save.");
        var directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, ".taskbar-" + NewId() + ".tmp");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { stream.Write(bytes); stream.Flush(flushToDisk: true); }
            File.Move(temporary, path, overwrite: true);
        }
        finally { try { File.Delete(temporary); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { } }
    }

    private void NotifyChanged()
    {
        if (Changed is { } changed)
            foreach (Action handler in changed.GetInvocationList())
                try { handler(); } catch (Exception error) { System.Diagnostics.Trace.TraceError("Taskbar observer failed: {0}", error.Message); }
    }

    private static void ValidateEntry(string id, string url, string title)
    { RequireId(id); if (NormalizeUrl(url) != url || CleanTitle(title, url) != title) throw new InvalidDataException("Invalid taskbar entry."); }
    private static void RequireId(string id) { if (!Guid.TryParseExact(id, "N", out _)) throw new ArgumentException("Invalid taskbar entry ID."); }
    private static string NewId() => Guid.NewGuid().ToString("N");
    private static Document Empty() => new(1, [], [], [], []);
    internal static bool IsStorageFailure(Exception error) => error is IOException or UnauthorizedAccessException or JsonException or ArgumentException;
}
