using System.IO;
using System.Text.Json;
using System.Collections.Concurrent;

namespace Corion.Shell;

internal sealed record WorkspaceTab(string Address, string Title, bool IsPinned = false, bool IsVertical = false,
    string? GroupKey = null, string? GroupName = null, bool GroupCollapsed = false);
internal sealed record SavedWorkspace(string Id, string Name, DateTimeOffset ModifiedAt, IReadOnlyList<WorkspaceTab> Tabs,
    int ActiveIndex = 0, int? SplitLeft = null, int? SplitRight = null, double SplitRatio = .5, bool VerticalSidebarOpen = false);

/// <summary>Explicit profile-local arrangements. Never stores browser sessions, notes, cookies or private tabs.</summary>
internal sealed class WorkspaceStore
{
    internal const int MaximumWorkspaces = 50;
    internal const int MaximumTabs = 100;
    internal const int MaximumBytes = 5 * 1024 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, MaxDepth = 12, WriteIndented = true };
    private readonly string filePath;
    private static readonly ConcurrentDictionary<string, object> Gates = new(StringComparer.OrdinalIgnoreCase);
    private readonly object gate;

    internal WorkspaceStore() : this(ProfilePaths.FilePath("workspaces.json")) { }
    internal WorkspaceStore(string path)
    {
        filePath = Path.GetFullPath(path);
        gate = Gates.GetOrAdd(filePath, _ => new object());
    }

    // Read fresh on explicit use. Invalid files are never replaced by a new empty library.
    internal IReadOnlyList<SavedWorkspace> List()
    {
        lock (gate) return Read().ToArray();
    }

    internal SavedWorkspace Save(SavedWorkspace workspace)
    {
        var valid = Validate(workspace);
        lock (gate)
        {
            var next = Read();
            if (next.Count >= MaximumWorkspaces) throw new InvalidOperationException("You have 50 workspaces. Delete one before saving another.");
            if (next.Any(item => item.Id == valid.Id)) throw new InvalidOperationException("This workspace already exists. Save a new capture instead.");
            next.Add(valid); Write(next); return valid;
        }
    }

    internal void Rename(string id, string name)
    {
        var validName = ValidateName(name);
        lock (gate)
        {
            var next = Read(); var index = Find(next, id);
            next[index] = next[index] with { Name = validName, ModifiedAt = DateTimeOffset.UtcNow };
            Write(next);
        }
    }

    internal void Delete(string id)
    {
        lock (gate) { var next = Read(); next.RemoveAt(Find(next, id)); Write(next); }
    }

    private static int Find(List<SavedWorkspace> list, string id)
    {
        var index = list.FindIndex(item => item.Id == id);
        return index < 0 ? throw new InvalidOperationException("This workspace is no longer available.") : index;
    }

    internal static string ValidateName(string? name)
    {
        var text = name?.Trim() ?? "";
        if (text.Length is < 1 or > 80 || text.Any(char.IsControl)) throw new ArgumentException("Enter a name of 1–80 characters without control characters.");
        return text;
    }

    internal static bool TryNormalizeAddress(string? address, out string normalized)
    {
        normalized = "";
        // The shared collection validator also excludes auth paths and credential/token parameters.
        return TranslationRequest.IsPublicWebAddress(address) &&
            StudySessionStore.TryNormalizeAddress(address, out normalized, out _);
    }

    internal static SavedWorkspace Validate(SavedWorkspace value)
    {
        if (value is null || !Guid.TryParseExact(value.Id, "N", out var id) || id == Guid.Empty || value.ModifiedAt == default)
            throw new ArgumentException("Invalid workspace identity or date.");
        if (value.Tabs is null || value.Tabs.Count is < 1 or > MaximumTabs) throw new ArgumentException("Save between 1 and 100 eligible website tabs.");
        if (value.ActiveIndex < 0 || value.ActiveIndex >= value.Tabs.Count || !double.IsFinite(value.SplitRatio) || value.SplitRatio is < .1 or > .9)
            throw new ArgumentException("Invalid workspace selection or split ratio.");
        if (value.SplitLeft.HasValue != value.SplitRight.HasValue || value.SplitLeft is { } left &&
            (left < 0 || left >= value.Tabs.Count || value.SplitRight < 0 || value.SplitRight >= value.Tabs.Count || left == value.SplitRight))
            throw new ArgumentException("Invalid workspace split pair.");
        var groups = new Dictionary<string, (string, bool)>(StringComparer.Ordinal);
        var tabs = new List<WorkspaceTab>();
        foreach (var tab in value.Tabs)
        {
            if (tab is null || !TryNormalizeAddress(tab.Address, out var address)) throw new ArgumentException("A workspace link is unsupported or contains authentication information.");
            if (tab.Title is null || tab.Title.Length > 512 || tab.Title.Any(char.IsControl)) throw new ArgumentException("A workspace title is invalid.");
            if (tab.GroupKey is null != (tab.GroupName is null) || tab.GroupKey is { } key &&
                (key.Length is < 1 or > 80 || key.Any(char.IsControl) || tab.GroupName!.Length is < 1 or > 40 || tab.GroupName.Any(char.IsControl)))
                throw new ArgumentException("A workspace group is invalid.");
            if ((tab.IsPinned || tab.IsVertical) && tab.GroupKey is not null) throw new ArgumentException("Pinned and vertical tabs cannot belong to groups.");
            if (tab.GroupKey is { } groupKey)
            {
                var details = (tab.GroupName!, tab.GroupCollapsed);
                if (groups.TryGetValue(groupKey, out var previous) && previous != details) throw new ArgumentException("A workspace group has inconsistent details.");
                groups[groupKey] = details;
            }
            tabs.Add(tab with { Address = address, GroupCollapsed = tab.GroupKey is not null && tab.GroupCollapsed });
        }
        return value with { Id = id.ToString("N"), Name = ValidateName(value.Name), Tabs = Array.AsReadOnly(tabs.ToArray()) };
    }

    private List<SavedWorkspace> Read()
    {
        try
        {
            ProfilePaths.AssertNoLinks(filePath);
            if (!File.Exists(filePath)) return [];
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > MaximumBytes) throw new InvalidDataException("Workspace file exceeds 5 MiB.");
            var bytes = new byte[checked((int)stream.Length)]; stream.ReadExactly(bytes);
            if (stream.ReadByte() != -1) throw new InvalidDataException("Workspace file changed during reading.");
            var doc = JsonSerializer.Deserialize<Document>(bytes, JsonOptions);
            if (doc is null || doc.SchemaVersion != 1 || doc.Workspaces is null || doc.Workspaces.Count > MaximumWorkspaces)
                throw new InvalidDataException("Invalid workspace schema or count.");
            var valid = doc.Workspaces.Select(Validate).ToList();
            if (valid.Select(item => item.Id).Distinct(StringComparer.Ordinal).Count() != valid.Count) throw new InvalidDataException("Duplicate workspace IDs.");
            return valid;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException or OverflowException)
        { throw new InvalidOperationException("Workspaces could not be read. The original file is untouched. Repair it and retry. " + error.Message, error); }
    }

    private void Write(List<SavedWorkspace> next)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new Document(1, next), JsonOptions);
        if (bytes.Length > MaximumBytes) throw new InvalidOperationException("Workspaces would exceed 5 MiB. Remove a workspace first.");
        ProfilePaths.AssertNoLinks(filePath);
        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        var temporary = filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { output.Write(bytes); output.Flush(true); }
            ProfilePaths.AssertNoLinks(filePath);
            if (File.Exists(filePath)) File.Replace(temporary, filePath, null); else File.Move(temporary, filePath);
        }
        finally { try { File.Delete(temporary); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { } }
    }
    private sealed record Document(int SchemaVersion, List<SavedWorkspace> Workspaces);
}
