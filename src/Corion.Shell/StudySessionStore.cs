using System.IO;
using System.Net;
using System.Text.Json;

namespace Corion.Shell;

/// <summary>Deliberate link collections. Normal captures only; no browser or credential state.</summary>
internal sealed class StudySessionStore
{
    internal const string NewTabAddress = "corion://start";
    internal const int MaximumCollections = 100;
    internal const int MaximumTabs = 100;
    private const int MaximumBytes = 5 * 1024 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        MaxDepth = 12
    };
    private readonly object gate = new();
    // Per-file validation happens on use; a damaged library cannot prevent a fresh tab from opening.
    private readonly string filePath = Path.Combine(ProfilePaths.DataDirectory, "study-sessions.json");
    private List<StudyCollection> collections = [];
    private Exception? readError;
    private bool loaded;
    private int clearGeneration;

    internal event Action? Changed;
    internal int ClearGeneration { get { lock (gate) return clearGeneration; } }

    public IReadOnlyList<StudyCollection> List()
    {
        lock (gate) { EnsureLoaded(); return collections.ToArray(); }
    }

    public StudyCollection Save(string name, IReadOnlyList<CapturedStudyTab> tabs, string? existingId)
    {
        var validName = ValidateName(name);
        var validTabs = ValidateTabs(tabs);
        StudyCollection saved;
        lock (gate)
        {
            EnsureLoaded();
            var index = existingId is null ? -1 : FindIndex(existingId);
            if (index < 0 && collections.Count >= MaximumCollections)
                throw new InvalidOperationException("The library has 100 collections. Delete a collection before saving another.");
            saved = new StudyCollection(index < 0 ? Guid.NewGuid().ToString("N") : collections[index].Id,
                validName, DateTimeOffset.UtcNow, validTabs);
            var next = collections.ToList();
            if (index < 0) next.Add(saved); else next[index] = saved;
            Write(next);
            collections = next;
        }
        NotifyChanged();
        return saved;
    }

    public void Rename(string id, string name)
    {
        var validName = ValidateName(name);
        lock (gate)
        {
            EnsureLoaded();
            var index = FindIndex(id);
            var next = collections.ToList();
            next[index] = next[index] with { Name = validName, ModifiedAt = DateTimeOffset.UtcNow };
            Write(next);
            collections = next;
        }
        NotifyChanged();
    }

    public void Delete(string id)
    {
        lock (gate)
        {
            EnsureLoaded();
            var next = collections.ToList();
            next.RemoveAt(FindIndex(id));
            Write(next);
            collections = next;
        }
        NotifyChanged();
    }

    /// <summary>Explicit clearing can replace an invalid file only after preserving its original bytes.</summary>
    public void Clear()
    {
        lock (gate)
        {
            try { EnsureLoaded(); }
            catch (Exception) when (readError is not null)
            {
                ProfilePaths.AssertNoLinks(filePath);
                if (File.Exists(filePath))
                {
                    var preserved = ProfilePaths.FilePath("study-sessions-preserved-" + Guid.NewGuid().ToString("N") + ".json");
                    using var source = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
                    using var target = new FileStream(preserved, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    source.CopyTo(target);
                    target.Flush(flushToDisk: true);
                }
            }
            Write([]);
            collections = [];
            readError = null;
            loaded = true;
            clearGeneration++;
        }
        NotifyChanged();
    }

    internal void Reload()
    {
        lock (gate) { loaded = false; readError = null; EnsureLoaded(); }
        NotifyChanged();
    }

    internal void RestoreDeleted(StudyCollection collection, int position, int expectedClearGeneration)
    {
        lock (gate)
        {
            EnsureLoaded();
            if (clearGeneration != expectedClearGeneration)
                throw new InvalidOperationException("The library was cleared. This deletion can no longer be undone.");
            if (collections.Any(item => item.Id == collection.Id))
                throw new InvalidOperationException("This collection has already been restored.");
            if (collections.Count >= MaximumCollections)
                throw new InvalidOperationException("The library is full. Delete another collection before undoing.");
            var next = collections.ToList();
            next.Insert(Math.Clamp(position, 0, next.Count), collection);
            Write(next);
            collections = next;
        }
        NotifyChanged();
    }

    internal static string ValidateName(string? name)
    {
        var trimmed = name?.Trim() ?? string.Empty;
        if (trimmed.Length is < 1 or > 80 || trimmed.Any(char.IsControl))
            throw new ArgumentException("Enter a collection name of 1–80 characters without control characters.");
        return trimmed;
    }

    internal static bool TryNormalizeAddress(string? address, out string normalized, out string reason)
    {
        normalized = string.Empty;
        reason = "Unsupported page";
        if (string.Equals(address?.TrimEnd('/'), NewTabAddress, StringComparison.OrdinalIgnoreCase))
        { normalized = NewTabAddress; return true; }
        if (string.IsNullOrWhiteSpace(address) || address.Length > 8192 || address.Any(char.IsControl) ||
            !Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") ||
            string.IsNullOrWhiteSpace(uri.Host)) return false;
        if (!string.IsNullOrEmpty(uri.UserInfo)) { reason = "Link contains credentials"; return false; }
        var path = Uri.UnescapeDataString(uri.AbsolutePath).ToLowerInvariant();
        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Any(segment => segment is "login" or "log-in" or "signin" or "sign-in" or "signon" or "sign-on" or
                "auth" or "authentication" or "sso" or "oauth" or "oauth2" or
                "authorize" or "authorization" or "callback" || segment.StartsWith("signin-", StringComparison.Ordinal) ||
                segment.StartsWith("oauth-", StringComparison.Ordinal)) ||
            path.Contains("/auth/callback", StringComparison.Ordinal))
        { reason = "Sign-in or authentication page"; return false; }
        if (HasSensitiveParameters(uri.Query) || HasSensitiveParameters(uri.Fragment))
        { reason = "Link contains authentication or access tokens"; return false; }
        normalized = uri.AbsoluteUri;
        return true;
    }

    private static bool HasSensitiveParameters(string text)
    {
        foreach (var parameter in text.TrimStart('?', '#').Split(['&', ';'], StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = parameter.IndexOf('=');
            var key = WebUtility.UrlDecode(WebUtility.UrlDecode(separator < 0 ? parameter : parameter[..separator]));
            key = new string(key.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
            if (key is "code" or "state" or "token" or "accesstoken" or "idtoken" or "refreshtoken" or "auth" or
                "authorization" or "jwt" or "assertion" or "credential" or "credentials" or "password" or "passwd" or
                "secret" or "apikey" or "signature" or "sig" or "session" or "sessionid" or "sid" or "sastoken" ||
                key.StartsWith("xamz", StringComparison.Ordinal) || key.StartsWith("xgoog", StringComparison.Ordinal) ||
                key.EndsWith("token", StringComparison.Ordinal)) return true;
        }
        return false;
    }

    private static IReadOnlyList<CapturedStudyTab> ValidateTabs(IReadOnlyList<CapturedStudyTab>? tabs)
    {
        if (tabs is null || tabs.Count is < 1 or > MaximumTabs)
            throw new ArgumentException("Save between 1 and 100 eligible tabs.");
        var result = new List<CapturedStudyTab>(tabs.Count);
        var keyedGroups = new Dictionary<string, (string Name, bool Collapsed)>(StringComparer.Ordinal);
        foreach (var tab in tabs)
        {
            if (tab is null) throw new ArgumentException("A tab cannot be saved. Missing tab.");
            if (!TryNormalizeAddress(tab.Address, out var address, out var reason))
                throw new ArgumentException("A tab cannot be saved. " + reason + ".");
            if (tab.Title is null || tab.Title.Length > 512 || tab.Title.Any(char.IsControl))
                throw new ArgumentException("A tab title is invalid or longer than 512 characters.");
            var group = tab.GroupName;
            if (group is not null && (group.Length is < 1 or > 40 || group.Any(char.IsControl)))
                throw new ArgumentException("A saved group name is invalid.");
            var groupKey = tab.GroupKey;
            if (groupKey is not null && (groupKey.Length is < 1 or > 80 || groupKey.Any(char.IsControl)))
                throw new ArgumentException("A saved group key is invalid.");
            if (tab.IsPinned || tab.IsVertical) group = null;
            if (group is null) groupKey = null;
            if (groupKey is not null)
            {
                var metadata = (group!, tab.GroupCollapsed);
                if (keyedGroups.TryGetValue(groupKey, out var previous) && previous != metadata)
                    throw new ArgumentException("A saved group key contains conflicting group names or collapse states.");
                keyedGroups[groupKey] = metadata;
            }
            result.Add(tab with { Address = address, GroupName = group, GroupKey = groupKey,
                GroupCollapsed = group is not null && tab.GroupCollapsed });
        }
        return Array.AsReadOnly(result.ToArray());
    }

    private int FindIndex(string id)
    {
        var index = collections.FindIndex(item => item.Id == id);
        if (index < 0) throw new InvalidOperationException("This collection was deleted or is no longer available.");
        return index;
    }

    private void EnsureLoaded()
    {
        if (loaded)
        {
            if (readError is not null) throw new InvalidOperationException(
                "The study library could not be read. The original file has been preserved. Retry after repairing it, or explicitly clear the library in Settings.", readError);
            return;
        }
        try
        {
            ProfilePaths.AssertNoLinks(filePath);
            if (!File.Exists(filePath)) { collections = []; loaded = true; return; }
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > MaximumBytes) throw new InvalidDataException("The study library exceeds 5 MiB.");
            var bytes = new byte[checked((int)stream.Length)];
            stream.ReadExactly(bytes);
            if (stream.ReadByte() != -1) throw new InvalidDataException("The study library changed while it was being read.");
            var document = JsonSerializer.Deserialize<StoreDocument>(bytes, JsonOptions);
            if (document is null || document.SchemaVersion != 1 || document.Collections is null || document.Collections.Count > MaximumCollections)
                throw new InvalidDataException("The study library schema or collection count is invalid.");
            var ids = new HashSet<string>(StringComparer.Ordinal);
            var valid = new List<StudyCollection>();
            foreach (var collection in document.Collections)
            {
                if (collection is null || !Guid.TryParseExact(collection.Id, "N", out var id) || id == Guid.Empty ||
                    !ids.Add(id.ToString("N")) || collection.ModifiedAt == default)
                    throw new InvalidDataException("The study library contains an invalid or duplicate collection ID.");
                valid.Add(collection with { Id = id.ToString("N"), Name = ValidateName(collection.Name), Tabs = ValidateTabs(collection.Tabs) });
            }
            collections = valid;
            loaded = true;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException or OverflowException)
        {
            loaded = true;
            readError = error;
            throw new InvalidOperationException("The study library could not be read. Its original file has been preserved. " + error.Message, error);
        }
    }

    private void Write(List<StudyCollection> next)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new StoreDocument(1, next), JsonOptions);
        if (bytes.Length > MaximumBytes) throw new InvalidOperationException("The study library would exceed 5 MiB. Remove tabs or collections first.");
        ProfilePaths.AssertNoLinks(filePath);
        Directory.CreateDirectory(ProfilePaths.DataDirectory);
        var temporary = ProfilePaths.FilePath(".study-sessions-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { stream.Write(bytes); stream.Flush(flushToDisk: true); }
            ProfilePaths.AssertNoLinks(filePath);
            if (File.Exists(filePath)) File.Replace(temporary, filePath, null);
            else File.Move(temporary, filePath);
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    private void NotifyChanged()
    {
        if (Changed is not { } changed) return;
        foreach (Action handler in changed.GetInvocationList())
            try { handler(); }
            catch (Exception error) { CrashLog.Write("Study library view refresh failed", error); }
    }

    private sealed record StoreDocument(int SchemaVersion, List<StudyCollection> Collections);
}

internal enum StudyOpenEntryState { Opened, Skipped, Cancelled, Failed }
internal sealed record StudyOpenEntryResult(int Index, StudyOpenEntryState State, string? Error = null);
internal sealed record StudyOpenProgress(int Completed, int Total, string Message);
