using System.IO;
using System.Text.Json;
using System.Net;
using System.Text.RegularExpressions;

namespace Corion.Shell;

/// <summary>Profile-local metadata only. Atomic writes and a single gate fence clear against capture.</summary>
internal sealed class ResearchTrailStore
{
    internal const int MaximumNodes = 10_000;
    internal const int MaximumBytes = 16 * 1024 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, MaxDepth = 16 };
    private readonly object gate = new();
    private readonly string filePath = Path.Combine(ProfilePaths.DataDirectory, "research-trails.json");
    private List<TrailNode> nodes = [];
    private int retentionDays = 30;
    private int clearGeneration;
    private bool loaded;
    private Exception? readError;
    private IReadOnlySet<string>? knownQueries;
    private long queryRevision;
    internal event Action? Changed;
    internal string? SaveError { get; private set; }
    internal int ClearGeneration => Volatile.Read(ref clearGeneration);
    internal int RetentionDays { get { lock (gate) { EnsureLoaded(); return retentionDays; } } }

    internal IReadOnlyList<TrailNode> List()
    {
        lock (gate)
        {
            EnsureLoaded();
            var next = Bound(nodes, retentionDays);
            if (next.Count != nodes.Count) { Write(next, retentionDays); nodes = next; }
            return nodes.ToArray();
        }
    }

    public TrailNode Record(PageNavigation navigation) => Record(navigation, ClearGeneration);
    internal TrailNode Record(PageNavigation navigation, int expectedClearGeneration)
    {
        TrailNode node;
        lock (gate)
        {
            if (expectedClearGeneration != clearGeneration) throw new InvalidOperationException("History changed before this navigation could be recorded.");
            EnsureLoaded();
            if (!TryAddress(navigation.Page.Address, out var address)) throw new ArgumentException("This page is excluded from research trails.");
            if (!ValidId(navigation.Page.SessionId) || !ValidId(navigation.Page.DocumentId) || navigation.At == default ||
                navigation.Kind is not ("direct" or "link" or "form" or "opener" or "navigation" or "search"))
                throw new ArgumentException("Invalid navigation metadata.");
            if (navigation.SearchEntryId is not null && !ValidId(navigation.SearchEntryId)) throw new ArgumentException("Invalid search reference.");
            if (navigation.SearchEntryId is { } query && Volatile.Read(ref knownQueries) is { } queries && !queries.Contains(query)) navigation = navigation with { SearchEntryId = null };
            var parent = navigation.ParentNodeId;
            if (parent is not null && !ValidId(parent)) throw new ArgumentException("Invalid parent reference.");
            var missing = parent is not null && nodes.All(item => item.Id != parent);
            node = new TrailNode(Guid.NewGuid().ToString("N"), missing ? null : parent, CleanTitle(navigation.Title, address),
                address, navigation.Kind, navigation.SearchEntryId, navigation.At, navigation.Page.SessionId, missing);
            var next = Bound(nodes.Append(node).ToList(), retentionDays);
            Write(next, retentionDays); nodes = next;
        }
        Notify();
        return node;
    }

    internal TrailNode? UpdateRedirect(string id, PageNavigation navigation, int expectedClearGeneration)
    {
        TrailNode? updated;
        lock (gate)
        {
            if (expectedClearGeneration != clearGeneration) return null;
            EnsureLoaded();
            if (!TryAddress(navigation.Page.Address, out var address)) return null;
            var index = nodes.FindIndex(node => node.Id == id);
            if (index < 0) return null;
            updated = nodes[index] with { Address = address, Title = CleanTitle(navigation.Title, address), At = navigation.At };
            var next = nodes.ToList(); next[index] = updated;
            next = Bound(next, retentionDays); Write(next, retentionDays); nodes = next;
        }
        Notify(); return updated;
    }

    public IReadOnlyList<TrailNode> GetBranch(string nodeId)
    {
        lock (gate)
        {
            EnsureLoaded();
            var byId = nodes.ToDictionary(node => node.Id, StringComparer.Ordinal);
            if (!byId.TryGetValue(nodeId, out var current)) throw new InvalidOperationException("This trail step is no longer available.");
            var branch = new List<TrailNode>(); var seen = new HashSet<string>(StringComparer.Ordinal);
            while (current is not null)
            {
                if (!seen.Add(current.Id)) throw new InvalidDataException("The trail contains a cycle.");
                branch.Add(current);
                current = current.ParentNodeId is { } parent && byId.TryGetValue(parent, out var ancestor) ? ancestor : null;
            }
            branch.Reverse(); return branch.ToArray();
        }
    }

    internal void SetRetention(int days)
    {
        if (days is not (7 or 30 or 90)) throw new ArgumentException("Choose 7, 30 or 90 days.");
        lock (gate) { EnsureLoaded(); var next = Bound(nodes, days); Write(next, days); nodes = next; retentionDays = days; }
        Notify();
    }
    public void RemoveHistoryRange(DateTimeOffset from, DateTimeOffset to)
    {
        if (from > to) throw new ArgumentException("Invalid history range.");
        Interlocked.Increment(ref clearGeneration);
        lock (gate)
        {
            EnsureLoaded(); var next = MarkMissing(nodes.Where(node => node.At < from || node.At > to).ToList());
            Write(next, retentionDays); nodes = next;
        }
        Notify();
    }
    internal void RemoveSession(string sessionId)
    {
        Interlocked.Increment(ref clearGeneration);
        lock (gate) { EnsureLoaded(); var next = MarkMissing(nodes.Where(node => node.SessionId != sessionId).ToList()); Write(next, retentionDays); nodes = next; }
        Notify();
    }
    internal void SetKnownQueryReferences(IReadOnlySet<string> remaining) => Volatile.Write(ref knownQueries, remaining);

    internal void QueueQueryLinkRemoval(IReadOnlySet<string> remaining)
    {
        Volatile.Write(ref knownQueries, remaining);
        var revision = Interlocked.Increment(ref queryRevision);
        var generation = ClearGeneration;
        _ = Task.Run(() =>
        {
            lock (gate)
            {
                if (generation != clearGeneration || revision != Interlocked.Read(ref queryRevision)) return;
                try { RemoveQueryLinks(remaining); }
                catch (Exception error) { SaveError = "Query references could not be pruned. " + error.Message; Notify(); }
            }
        });
    }
    private void RemoveQueryLinks(IReadOnlySet<string> remaining)
    {
        lock (gate)
        {
            EnsureLoaded(); var next = nodes.Select(node => node.SearchEntryId is { } id && !remaining.Contains(id) ? node with { SearchEntryId = null } : node).ToList();
            if (next.SequenceEqual(nodes)) return;
            Write(next, retentionDays); nodes = next;
        }
        Notify();
    }
    internal void Clear()
    {
        Interlocked.Increment(ref clearGeneration);
        lock (gate)
        {
            try { EnsureLoaded(); }
            catch (InvalidOperationException) when (readError is not null)
            {
                ProfilePaths.AssertNoLinks(filePath);
                if (File.Exists(filePath))
                {
                    var backup = ProfilePaths.FilePath("research-trails-preserved-" + Guid.NewGuid().ToString("N") + ".json");
                    using var source = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
                    using var target = new FileStream(backup, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    source.CopyTo(target); target.Flush(true);
                }
            }
            Write([], retentionDays); nodes = []; loaded = true; readError = null;
        }
        Notify();
    }
    internal static bool TryAddress(string? address, out string normalized)
    {
        if (!StudySessionStore.TryNormalizeAddress(address, out normalized, out _) || normalized == StudySessionStore.NewTabAddress) return false;
        var uri = new Uri(normalized);
        var path = Uri.UnescapeDataString(uri.AbsolutePath).ToLowerInvariant();
        if (path.Split('/', StringSplitOptions.RemoveEmptyEntries).Any(segment =>
            segment.Split('.')[0] is "login" or "signin" or "sign-in" or "log-in" or "callback" or "oauth" or "oauth2" or "authorize" or "logout" or "signout")) return false;
        // Nested redirect destinations and raw JWT fragments can carry credentials too.
        var decoded = WebUtility.UrlDecode(WebUtility.UrlDecode(normalized));
        return !Regex.IsMatch(decoded, @"(?:[?&#;]|^)(?:access[_-]?token|id[_-]?token|refresh[_-]?token|token|password|passwd|secret|api[_-]?key|credential|assertion|code|state|session[_-]?id)=[^&#;]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) &&
            !Regex.IsMatch(decoded, @"eyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+", RegexOptions.CultureInvariant);
    }
    internal static string CleanTitle(string? title, string fallback)
    {
        var clean = title is null ? "" : new string(title.Where(c => !char.IsControl(c)).Take(512).ToArray());
        return string.IsNullOrWhiteSpace(clean) ? fallback[..Math.Min(512, fallback.Length)] : clean;
    }
    private static bool ValidId(string? id) => Guid.TryParseExact(id, "N", out var value) && value != Guid.Empty;
    private static List<TrailNode> MarkMissing(List<TrailNode> next)
    {
        var ids = next.Select(node => node.Id).ToHashSet(StringComparer.Ordinal);
        return next.Select(node => node.ParentNodeId is { } parent && !ids.Contains(parent) ? node with { ParentNodeId = null, EarlierStepMissing = true } : node).ToList();
    }
    private static List<TrailNode> Bound(List<TrailNode> source, int days)
    {
        var cutoff = DateTimeOffset.UtcNow.AddDays(-days);
        var next = source.Where(node => node.At >= cutoff).OrderBy(node => node.At).TakeLast(MaximumNodes).ToList();
        next = MarkMissing(next);
        while (JsonSerializer.SerializeToUtf8Bytes(new StoreDocument(1, days, next), JsonOptions).Length > MaximumBytes)
            next = MarkMissing(next.Skip(Math.Max(1, next.Count / 20)).ToList());
        return next;
    }
    private void EnsureLoaded()
    {
        if (loaded) { if (readError is not null) throw new InvalidOperationException("Research trails could not be read. Original bytes are preserved; explicitly clear history to reset them.", readError); return; }
        try
        {
            ProfilePaths.AssertNoLinks(filePath);
            if (!File.Exists(filePath)) { loaded = true; return; }
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > MaximumBytes) throw new InvalidDataException("Research trails exceed 16 MiB.");
            var bytes = new byte[checked((int)stream.Length)]; stream.ReadExactly(bytes);
            if (stream.ReadByte() != -1) throw new InvalidDataException("Research trails changed while reading.");
            var document = JsonSerializer.Deserialize<StoreDocument>(bytes, JsonOptions);
            if (document is null || document.SchemaVersion != 1 || document.RetentionDays is not (7 or 30 or 90) || document.Nodes is null || document.Nodes.Count > MaximumNodes)
                throw new InvalidDataException("Invalid research trail schema.");
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var node in document.Nodes)
                if (node is null || !ValidId(node.Id) || !ids.Add(node.Id) || !ValidId(node.SessionId) ||
                    node.ParentNodeId is not null && !ValidId(node.ParentNodeId) || node.SearchEntryId is not null && !ValidId(node.SearchEntryId) ||
                    node.Title is null || node.Title.Length > 512 || node.Title.Any(char.IsControl) || node.At == default ||
                    node.Kind is not ("direct" or "link" or "form" or "opener" or "navigation" or "search") || !TryAddress(node.Address, out var address) || address != node.Address)
                    throw new InvalidDataException("Invalid research trail node.");
            var byId = document.Nodes.ToDictionary(node => node.Id, StringComparer.Ordinal);
            var complete = new HashSet<string>(StringComparer.Ordinal);
            foreach (var node in document.Nodes)
            {
                var seen = new HashSet<string>(StringComparer.Ordinal); var current = node;
                while (current is not null && !complete.Contains(current.Id))
                {
                    if (!seen.Add(current.Id)) throw new InvalidDataException("Research trails contain a cycle.");
                    current = current.ParentNodeId is { } parent && byId.TryGetValue(parent, out var ancestor) ? ancestor : null;
                }
                complete.UnionWith(seen);
            }
            nodes = MarkMissing(document.Nodes); retentionDays = document.RetentionDays; loaded = true;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException or OverflowException)
        { loaded = true; readError = error; throw new InvalidOperationException("Research trails could not be read. Original bytes are preserved. " + error.Message, error); }
    }
    private void Write(List<TrailNode> next, int days)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new StoreDocument(1, days, next), JsonOptions);
        if (bytes.Length > MaximumBytes) throw new InvalidOperationException("Research trails would exceed 16 MiB.");
        ProfilePaths.AssertNoLinks(filePath); Directory.CreateDirectory(ProfilePaths.DataDirectory);
        var temporary = ProfilePaths.FilePath(".research-trails-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { stream.Write(bytes); stream.Flush(true); }
            ProfilePaths.AssertNoLinks(filePath);
            if (File.Exists(filePath)) File.Replace(temporary, filePath, null); else File.Move(temporary, filePath);
            SaveError = null;
        }
        catch (Exception error) { SaveError = "Research trails could not be saved. " + error.Message; throw; }
        finally { try { File.Delete(temporary); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { } }
    }
    private void Notify()
    {
        if (Changed is not { } changed) return;
        foreach (Action handler in changed.GetInvocationList()) try { handler(); } catch (Exception error) { CrashLog.Write("Research trail observer failed", error); }
    }
    private sealed record StoreDocument(int SchemaVersion, int RetentionDays, List<TrailNode> Nodes);
}
