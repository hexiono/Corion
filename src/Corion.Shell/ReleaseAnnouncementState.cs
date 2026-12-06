using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Corion.Shell;

/// <summary>Contains release acknowledgements only, under the selected profile's data directory.</summary>
internal sealed class ReleaseAnnouncementStore
{
    private const int MaximumBytes = 16 * 1024;
    private const int MaximumVersions = 128;
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, MaxDepth = 4,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };
    private sealed record Envelope([property: JsonRequired] int SchemaVersion, [property: JsonRequired] string[] SeenVersions);
    private readonly string path;
    private readonly Action<string>? validatePath;
    private readonly object gate = new();
    private string[]? seen;

    internal ReleaseAnnouncementStore(string path, Action<string>? validatePath = null)
    { this.path = Path.GetFullPath(path); this.validatePath = validatePath; }

    internal bool HasSeen(string version)
    { lock (gate) { Load(); return seen!.Contains(NormalizeVersion(version), StringComparer.Ordinal); } }

    internal void MarkSeen(string version)
    {
        var normalized = NormalizeVersion(version);
        lock (gate)
        {
            Load();
            if (seen!.Contains(normalized, StringComparer.Ordinal)) return;
            var next = seen!.Append(normalized).TakeLast(MaximumVersions).ToArray();
            var bytes = JsonSerializer.SerializeToUtf8Bytes(new Envelope(1, next), Json);
            if (bytes.Length > MaximumBytes) throw new InvalidDataException("Release acknowledgement state exceeds its limit.");
            validatePath?.Invoke(path);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                { output.Write(bytes); output.Flush(flushToDisk: true); }
                validatePath?.Invoke(path);
                File.Move(temporary, path, overwrite: true);
                seen = next;
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
    }

    private void Load()
    {
        if (seen is not null) return;
        validatePath?.Invoke(path);
        if (!File.Exists(path)) { seen = []; return; }
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (input.Length > MaximumBytes) throw new InvalidDataException("Release acknowledgement state exceeds its limit. Original bytes retained.");
        var document = JsonSerializer.Deserialize<Envelope>(input, Json);
        if (document is null || document.SchemaVersion != 1 || document.SeenVersions is null || document.SeenVersions.Length > MaximumVersions)
            throw new InvalidDataException("Invalid release acknowledgement state. Original bytes retained.");
        var normalized = document.SeenVersions.Select(NormalizeVersion).ToArray();
        if (normalized.Distinct(StringComparer.Ordinal).Count() != normalized.Length)
            throw new InvalidDataException("Duplicate release acknowledgements. Original bytes retained.");
        seen = normalized;
    }

    internal static string NormalizeVersion(string version)
    {
        if (string.IsNullOrWhiteSpace(version) || version.Length > 40 || !System.Version.TryParse(version, out var parsed) ||
            version.Any(character => character != '.' && !char.IsAsciiDigit(character)))
            throw new ArgumentException("Invalid release version.", nameof(version));
        return new System.Version(parsed.Major, parsed.Minor, Math.Max(0, parsed.Build), Math.Max(0, parsed.Revision)).ToString(4);
    }
}

/// <summary>A modal claim is temporary; only an actual visible first frame acknowledges a release.</summary>
internal sealed class ReleaseAnnouncementTracker(ReleaseAnnouncementStore store)
{
    private readonly HashSet<string> shownThisRun = new(StringComparer.Ordinal);
    private string? presenting;

    internal bool HasSeen(string version)
    {
        var normalized = ReleaseAnnouncementStore.NormalizeVersion(version);
        return shownThisRun.Contains(normalized) || store.HasSeen(normalized);
    }

    internal bool TryBegin(string version, bool isPrivate, bool startupSucceeded, bool shellReady)
    {
        // These gates must precede every read or write of normal profile metadata.
        if (isPrivate || !startupSucceeded || !shellReady || presenting is not null) return false;
        var normalized = ReleaseAnnouncementStore.NormalizeVersion(version);
        if (HasSeen(normalized)) return false;
        presenting = normalized;
        return true;
    }

    internal bool RecordPresented(string version, bool isActuallyPresented)
    {
        if (!isActuallyPresented || presenting != ReleaseAnnouncementStore.NormalizeVersion(version)) return false;
        // Retain the in-process acknowledgement even if the disk is unavailable.
        shownThisRun.Add(presenting);
        store.MarkSeen(presenting);
        return true;
    }

    internal void EndPresentation() => presenting = null;
}
