using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Corion.Shell;

/// <summary>Native authoritative shortcut metadata, shared by windows in one profile.</summary>
internal sealed class HomeShortcutStore
{
    internal const int MaximumBytes = 1024 * 1024;
    internal static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, MaxDepth = 16 };
    internal object Gate { get; } = new();
    internal Func<string, ShortcutAsset?>? AssetResolver { get; set; }
    private string PathName => ProfilePaths.FilePath("home-shortcuts.json");
    private HomeShortcutDocument? cached;
    private byte[]? pendingV1Backup;
    public event Action? Changed;

    public HomeShortcutDocument? Read()
    {
        lock (Gate)
        {
            if (cached is not null) return Clone(cached);
            if (!File.Exists(PathName)) return null;
            if (new FileInfo(PathName).Length is 0 or > MaximumBytes) throw new IOException("The shortcut store is too large or empty. Your existing file has been preserved.");
            var bytes = File.ReadAllBytes(PathName);
            if (bytes.Length is 0 or > MaximumBytes) throw new IOException("The shortcut store is too large or empty. Your existing file has been preserved.");
            var loaded = JsonSerializer.Deserialize<HomeShortcutDocument>(bytes, Json) ?? throw new IOException("The shortcut store is invalid.");
            if (loaded.SchemaVersion == 1)
            {
                if (loaded.Folders is null || loaded.Folders.Length != 0 || loaded.Links is null || loaded.Links.Any(link => link is null || link.FolderId is not null))
                    throw new ArgumentException("The old shortcut file contains invalid folder data. It has been preserved.");
                loaded = Validate(loaded with { SchemaVersion = 2, Folders = [] }, false);
                pendingV1Backup = bytes;
            }
            else loaded = Validate(loaded, false);
            cached = loaded;
            return Clone(cached);
        }
    }

    public HomeShortcutDocument Migrate(string? legacy)
    {
        HomeShortcutDocument saved;
        lock (Gate)
        {
            if (Read() is { } existing) return existing;
            HomeShortcutDocument candidate;
            if (legacy is null) candidate = Defaults();
            else
            {
                if (Encoding.UTF8.GetByteCount(legacy) > MaximumBytes) throw new ArgumentException("The old shortcuts exceed the migration limit. They have been preserved.");
                // Keep even a malformed bounded snapshot recoverable before
                // offering a deliberate reset in the native editor.
                AtomicWrite(ProfilePaths.FilePath("home-shortcuts.legacy-backup.json"), Encoding.UTF8.GetBytes(legacy));
                using var input = JsonDocument.Parse(legacy, new JsonDocumentOptions { MaxDepth = 16 });
                var root = input.RootElement;
                if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("shortcutVersion", out var version) || !version.TryGetInt32(out var number) || number != 2 ||
                    !root.TryGetProperty("links", out var links) || links.ValueKind != JsonValueKind.Array)
                    throw new ArgumentException("The old shortcut snapshot is invalid. Export or recover it before choosing Reset shortcuts.");
                candidate = new HomeShortcutDocument { Links = JsonSerializer.Deserialize<HomeShortcut[]>(links.GetRawText(), Json) ?? throw new ArgumentException("The old shortcuts are invalid.") };
                candidate = Validate(candidate, false);
                // Only a durable main file marks success; failed migration is
                // safe to retry and never changes the legacy page snapshot.
            }
            saved = candidate with { Revision = 1 };
            AtomicWrite(PathName, JsonSerializer.SerializeToUtf8Bytes(saved, Json));
            cached = saved;
        }
        Changed?.Invoke();
        return Clone(saved);
    }

    public HomeShortcutDocument Save(HomeShortcutDocument candidate, long expectedRevision)
    {
        HomeShortcutDocument saved;
        lock (Gate)
        {
            var current = Read() ?? throw new InvalidOperationException("Load or migrate your shortcuts first.");
            if (current.Revision != expectedRevision) throw new InvalidOperationException("Shortcuts changed in another window. Review the latest state and try again.");
            if (current.Revision >= 9007199254740990) throw new IOException("The shortcut revision limit has been reached.");
            saved = Validate(candidate, true) with { Revision = current.Revision + 1 };
            BackupV1BeforeSave();
            AtomicWrite(PathName, JsonSerializer.SerializeToUtf8Bytes(saved, Json));
            cached = saved;
            pendingV1Backup = null;
        }
        Changed?.Invoke();
        return Clone(saved);
    }

    public HomeShortcutDocument Reset()
    {
        HomeShortcutDocument saved;
        lock (Gate)
        {
            var revision = cached?.Revision ?? 0;
            if (File.Exists(PathName))
            {
                if (new FileInfo(PathName).Length > MaximumBytes) throw new IOException("The existing shortcut file exceeds 1 MB and has been preserved. Recover that file before resetting shortcuts.");
                File.Copy(PathName, ProfilePaths.FilePath("home-shortcuts.reset-backup.json"), true);
            }
            BackupV1BeforeSave();
            saved = Defaults() with { Revision = revision + 1 };
            AtomicWrite(PathName, JsonSerializer.SerializeToUtf8Bytes(saved, Json)); cached = saved;
            pendingV1Backup = null;
        }
        Changed?.Invoke(); return Clone(saved);
    }

    internal bool IsReferenced(string id) => UseCount(id) > 0;
    internal int UseCount(string id) => Read() is { } document
        ? document.Links.Count(link => link.Appearance.AssetId == id) + document.Folders.Count(folder => folder.Appearance.AssetId == id) : 0;

    private void BackupV1BeforeSave()
    {
        if (pendingV1Backup is not { } original) return;
        var backup = ProfilePaths.FilePath("home-shortcuts.v1-backup.json");
        // Preserve an earlier recovery copy when another original was placed
        // back in the profile. Never replace an unrelated migration backup.
        if (File.Exists(backup))
        {
            if (new FileInfo(backup).Length <= MaximumBytes && File.ReadAllBytes(backup).SequenceEqual(original)) return;
            backup = ProfilePaths.FilePath("home-shortcuts.v1-backup-" + Guid.NewGuid().ToString("N") + ".json");
        }
        AtomicWrite(backup, original);
    }

    private HomeShortcutDocument Validate(HomeShortcutDocument value, bool requireAssets)
    {
        if (value.SchemaVersion != 2 || value.Revision is < 0 or > 9007199254740991 || value.Links is null || value.Links.Length > 28 ||
            value.Folders is null || value.Folders.Length > 12 ||
            value.Decks is null || value.Decks.Length is < 1 or > 6 || value.Decks.Any(deck => deck is null || !ValidId(deck.Id) || !ValidName(deck.Name)) ||
            value.Decks.Select(deck => deck.Id).Distinct(StringComparer.Ordinal).Count() != value.Decks.Length || !value.Decks.Any(deck => deck.Id == value.SelectedDeck) ||
            value.Size is not ("small" or "regular" or "large") || value.Shape is not ("square" or "soft" or "circle") ||
            value.Spacing is not ("compact" or "regular" or "roomy") ||
            value.Labels is not ("below" or "overlay" or "hidden") || value.Playback is not ("automatic" or "hover" or "still") ||
            value.BatteryPlayback is not ("hover" or "still") || value.Concurrency is < 0 or > 28)
            throw new ArgumentException("The shortcut layout is invalid or exceeds its limits.");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var folders = new Dictionary<string, HomeShortcutFolder>(StringComparer.Ordinal);
        foreach (var folder in value.Folders)
        {
            if (folder is null || !ValidId(folder.Id) || !ids.Add(folder.Id) || !ValidName(folder.Name) || !value.Decks.Any(deck => deck.Id == folder.DeckId))
                throw new ArgumentException("Each folder needs a unique ID, name and existing deck.");
            ValidateAppearance(folder.Appearance, requireAssets);
            folders.Add(folder.Id, folder);
        }
        foreach (var link in value.Links)
        {
            if (link is null || !ValidId(link.Id) || !ids.Add(link.Id) || !ValidName(link.Name) || link.Url is null || link.Url.Length > 2048 || link.Url.Contains('\\') || link.Url.Any(char.IsControl) ||
                !Uri.TryCreate(link.Url, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http") || uri.Host.Length == 0 || uri.UserInfo.Length != 0 ||
                !value.Decks.Any(deck => deck.Id == link.DeckId)) throw new ArgumentException("Each shortcut needs a unique ID, name and HTTP(S) website address.");
            if (link.FolderId is { } folderId && (!folders.TryGetValue(folderId, out var folder) || folder.DeckId != link.DeckId))
                throw new ArgumentException("A shortcut's folder must exist in the same deck.");
            if (link.Icon is not null && (link.Icon is not ("youtube" or "discord" or "github" or "reddit") ||
                uri.Host.Replace("www.", "", StringComparison.OrdinalIgnoreCase) != link.Icon + ".com"))
                throw new ArgumentException("The shortcut's bundled website icon does not match its address.");
            if (link.IconData is not null && (link.IconData.Length > 32768 || !Regex.IsMatch(link.IconData, "^data:image/png;base64,[A-Za-z0-9+/]+={0,2}$", RegexOptions.CultureInvariant) ||
                link.IconOrigin != uri.GetLeftPart(UriPartial.Authority))) throw new ArgumentException("The website icon is invalid.");
            ValidateAppearance(link.Appearance, requireAssets);
        }
        if (JsonSerializer.SerializeToUtf8Bytes(value, Json).Length > MaximumBytes) throw new ArgumentException("Shortcut metadata exceeds 1 MB.");
        return value;
    }

    private void ValidateAppearance(ShortcutAppearance? appearance, bool requireAssets)
    {
            if (appearance is null || appearance.Kind is not ("icon" or "image" or "animation") ||
                !double.IsFinite(appearance.FocalX) || appearance.FocalX is < 0 or > 1 || !double.IsFinite(appearance.FocalY) || appearance.FocalY is < 0 or > 1 ||
                !double.IsFinite(appearance.Zoom) || appearance.Zoom is < 1 or > 3 || appearance.Playback is not ("automatic" or "hover" or "still") ||
                appearance.Kind == "icon" && appearance.AssetId is not null || appearance.Kind != "icon" && !ShortcutMediaStore.ValidAssetId(appearance.AssetId))
                throw new ArgumentException("The shortcut artwork or crop is invalid.");
            if (requireAssets && appearance.AssetId is { } assetId && (AssetResolver?.Invoke(assetId) is not { } asset || asset.Kind != appearance.Kind))
                throw new IOException("The chosen artwork is missing or damaged. Choose another cover or reset artwork.");
    }

    private static bool ValidId(string? id) => id is not null && Regex.IsMatch(id, "^[A-Za-z0-9-]{1,80}$", RegexOptions.CultureInvariant);
    private static bool ValidName(string? name) => name is not null && name.Length is > 0 and <= 40 && name.Trim() == name && !name.Any(char.IsControl);
    private static HomeShortcutDocument Clone(HomeShortcutDocument value) => value with { Links = value.Links.ToArray(), Folders = value.Folders.ToArray(), Decks = value.Decks.ToArray() };
    internal static void AtomicWrite(string target, byte[] bytes)
    {
        if (bytes.Length > MaximumBytes) throw new IOException("The shortcut document exceeds 1 MB.");
        ProfilePaths.AssertNoLinks(target); Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { output.Write(bytes); output.Flush(true); }
            ProfilePaths.AssertNoLinks(target); File.Move(temporary, target, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    internal static HomeShortcutDocument Defaults() => new() { Links = [
        new() { Id = "builtin-youtube", Name = "YouTube", Url = "https://www.youtube.com/", Icon = "youtube" },
        new() { Id = "builtin-discord", Name = "Discord", Url = "https://discord.com/app", Icon = "discord" },
        new() { Id = "builtin-github", Name = "GitHub", Url = "https://github.com/", Icon = "github" },
        new() { Id = "builtin-reddit", Name = "Reddit", Url = "https://www.reddit.com/", Icon = "reddit" }
    ] };
}
