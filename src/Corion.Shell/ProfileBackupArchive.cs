using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Corion.Shell;

/// <summary>Portable, deliberately narrow content backups. CEF, credentials and settings are never enumerated.</summary>
internal static class ProfileBackupArchive
{
    private const long MaximumArchive = 64 * 1024 * 1024, MaximumTotal = 56 * 1024 * 1024;
    private static readonly Dictionary<string, string[]> Categories = new(StringComparer.Ordinal)
    {
        ["bookmarks"] = ["bookmarks.json", "bookmark-folders.json"],
        ["workspaces"] = ["workspaces.json"], ["reading"] = ["reading-library.json"], ["notes"] = ["page-annotations.json"]
    };
    private static readonly Dictionary<string, int> Limits = new(StringComparer.Ordinal)
    {
        ["bookmarks.json"] = 5 * 1024 * 1024, ["bookmark-folders.json"] = 1024 * 1024,
        ["workspaces.json"] = 5 * 1024 * 1024, ["reading-library.json"] = 24 * 1024 * 1024, ["page-annotations.json"] = 16 * 1024 * 1024
    };
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
    private sealed record Manifest([property: JsonRequired] int SchemaVersion, [property: JsonRequired] string[] Files);

    internal static void Export(string source, string destination, IEnumerable<string> categories)
    {
        var sourceRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
        var destinationPath = Path.GetFullPath(destination);
        if (destinationPath.Equals(sourceRoot, StringComparison.OrdinalIgnoreCase) ||
            destinationPath.StartsWith(sourceRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw Invalid("Save backups outside the active profile directory.");
        var selected = categories.Distinct(StringComparer.Ordinal).ToArray();
        if (selected.Length == 0 || selected.Any(key => !Categories.ContainsKey(key))) throw Invalid("Choose at least one supported content category.");
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        long total = 0;
        foreach (var name in selected.SelectMany(key => Categories[key]))
        {
            var path = Path.Combine(source, name); AssertNoLinks(path);
            if (!File.Exists(path)) continue;
            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var bytes = ReadBounded(input, Limits[name]); Validate(name, bytes);
            total += bytes.Length; if (total > MaximumTotal) throw Invalid("Selected content exceeds 56 MiB.");
            files.Add(name, bytes);
        }
        if (files.Count == 0) throw Invalid("There is no saved content in the selected categories yet.");
        AssertNoLinks(destination);
        var temporary = Path.GetFullPath(destination) + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var zip = new ZipArchive(output, ZipArchiveMode.Create))
            {
                using (var manifest = zip.CreateEntry("manifest.json").Open()) JsonSerializer.Serialize(manifest, new Manifest(1, files.Keys.ToArray()), Json);
                foreach (var (name, bytes) in files) { using var entry = zip.CreateEntry(name, CompressionLevel.Optimal).Open(); entry.Write(bytes); }
            }
            AssertNoLinks(destination); File.Move(temporary, destination, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    /// <summary>Validate everything before creating a unique recovery directory. Never accepts a live target directory.</summary>
    internal static string Restore(string archive, string parent)
    {
        AssertNoLinks(archive); AssertNoLinks(parent);
        using var input = new FileStream(archive, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (input.Length > MaximumArchive) throw Invalid("Backup exceeds 64 MiB.");
        using var zip = new ZipArchive(input, ZipArchiveMode.Read);
        if (zip.Entries.Count is < 2 or > 6) throw Invalid("Invalid backup entry count.");
        var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
        long total = 0;
        foreach (var entry in zip.Entries)
        {
            var name = entry.FullName;
            if (name != "manifest.json" && !Limits.ContainsKey(name) || !entries.TryAdd(name, entry)) throw Invalid("Backup contains an unknown, duplicate or unsafe path.");
            var limit = name == "manifest.json" ? 4096 : Limits[name];
            if (entry.Length < 0 || entry.Length > limit || entry.Length > Math.Max(4096L, entry.CompressedLength * 1000L)) throw Invalid("Backup content exceeds expansion limits.");
            total += entry.Length; if (total > MaximumTotal) throw Invalid("Backup exceeds 56 MiB expanded.");
        }
        if (!entries.TryGetValue("manifest.json", out var manifestEntry)) throw Invalid("Backup manifest is missing.");
        Manifest manifest;
        using (var content = manifestEntry.Open())
        {
            var bytes = ReadBounded(content, 4096); RejectDuplicates(bytes);
            manifest = JsonSerializer.Deserialize<Manifest>(bytes, Json) ?? throw Invalid("Invalid manifest.");
        }
        if (manifest.SchemaVersion != 1 || manifest.Files is null || manifest.Files.Length is < 1 or > 5 ||
            manifest.Files.Any(name => name is null || !Limits.ContainsKey(name)) || manifest.Files.Distinct(StringComparer.Ordinal).Count() != manifest.Files.Length ||
            !manifest.Files.Order().SequenceEqual(entries.Keys.Where(name => name != "manifest.json").Order())) throw Invalid("Unsupported manifest schema or file list.");
        var validated = new Dictionary<string, byte[]>();
        foreach (var name in manifest.Files)
        {
            using var content = entries[name].Open(); var bytes = ReadBounded(content, Limits[name]);
            if (bytes.LongLength != entries[name].Length) throw Invalid("Truncated archive entry.");
            Validate(name, bytes); validated.Add(name, bytes);
        }
        var target = Path.Combine(Path.GetFullPath(parent), "restored-" + Guid.NewGuid().ToString("N"));
        AssertNoLinks(target); Directory.CreateDirectory(target);
        try
        {
            foreach (var (name, bytes) in validated)
            { using var output = new FileStream(Path.Combine(target, name), FileMode.CreateNew, FileAccess.Write, FileShare.None); output.Write(bytes); output.Flush(true); }
            return target;
        }
        catch { Directory.Delete(target, true); throw; }
    }

    private static byte[] ReadBounded(Stream input, int maximum)
    {
        using var output = new MemoryStream(); var buffer = new byte[8192]; int count;
        while ((count = input.Read(buffer, 0, buffer.Length)) > 0)
        { if (output.Length + count > maximum) throw Invalid("Content exceeds its size limit."); output.Write(buffer, 0, count); }
        return output.ToArray();
    }
    internal static void AssertNoLinks(string path)
    {
        for (string? cursor = Path.GetFullPath(path); cursor is not null; cursor = Path.GetDirectoryName(cursor))
        {
            try { if ((File.GetAttributes(cursor) & FileAttributes.ReparsePoint) != 0) throw Invalid("Linked backup/profile paths are unsupported."); }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { }
        }
    }
    private static InvalidDataException Invalid(string message) => new(message);
    private static void RejectDuplicates(byte[] bytes)
    {
        using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 16 });
        Walk(document.RootElement);
        static void Walk(JsonElement value)
        {
            if (value.ValueKind == JsonValueKind.Object)
            { var names = new HashSet<string>(StringComparer.Ordinal); foreach (var p in value.EnumerateObject()) { if (!names.Add(p.Name)) throw Invalid("Duplicate JSON property."); Walk(p.Value); } }
            else if (value.ValueKind == JsonValueKind.Array) foreach (var item in value.EnumerateArray()) Walk(item);
        }
    }
    private static void Validate(string name, byte[] bytes)
    {
        RejectDuplicates(bytes); using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 16 }); var root = document.RootElement;
        if (name == "bookmark-folders.json") { foreach (var item in Array(root, 10000)) Text(item, 8192); return; }
        if (name == "bookmarks.json")
        {
            foreach (var item in Array(root, 10000)) { Object(item, "Title Address", "Folder"); Text(item.GetProperty("Title"), 8192); Url(item.GetProperty("Address")); OptionalText(item, "Folder", 8192); } return;
        }
        var collection = name switch { "workspaces.json" => "workspaces", "reading-library.json" => "items", "page-annotations.json" => "annotations", _ => throw Invalid("Unsupported content.") };
        Object(root, "schemaVersion " + collection);
        if (!root.GetProperty("schemaVersion").TryGetInt32(out var schema) || schema != 1) throw Invalid("Unsupported content schema.");
        var maximum = name == "workspaces.json" ? 50 : name == "reading-library.json" ? 100 : 2000;
        var ids = new HashSet<string>();
        var readingSources = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in Array(root.GetProperty(collection), maximum))
        {
            // Use the production validators as the final semantic authority so a
            // successfully restored file can actually be opened by its library.
            try
            {
                if (name == "workspaces.json") WorkspaceStore.Validate(item.Deserialize<SavedWorkspace>(Json) ?? throw Invalid("Invalid workspace."));
                else if (name == "page-annotations.json") PageAnnotationStore.Validate(item.Deserialize<PageAnnotation>(Json));
                else if (name == "reading-library.json")
                {
                    var article = item.Deserialize<SavedReadingArticle>(Json) ?? throw Invalid("Invalid article.");
                    if (!readingSources.Add(article.SourceUrl)) throw Invalid("Duplicate reading source.");
                    ReadingLibraryStore.ValidateArticle(new ReaderArticle(article.SourceUrl, article.Title, article.Byline, article.SiteName, article.Blocks));
                }
            }
            catch (ArgumentException error) { throw Invalid(error.Message); }
            if (name == "workspaces.json")
            {
                Object(item, "id name modifiedAt tabs", "activeIndex splitLeft splitRight splitRatio verticalSidebarOpen"); Identity(item, ids); Text(item.GetProperty("name"), 80); Date(item.GetProperty("modifiedAt"));
                var tabs = Array(item.GetProperty("tabs"), 100).ToArray(); if (tabs.Length == 0) throw Invalid("Empty workspace.");
                foreach (var tab in tabs)
                {
                    Object(tab, "address title", "isPinned isVertical groupKey groupName groupCollapsed"); Url(tab.GetProperty("address")); Text(tab.GetProperty("title"), 512);
                    OptionalText(tab, "groupKey", 80); OptionalText(tab, "groupName", 40); Bool(tab, "isPinned"); Bool(tab, "isVertical"); Bool(tab, "groupCollapsed");
                }
                foreach (var key in new[] { "activeIndex", "splitLeft", "splitRight" })
                    if (item.TryGetProperty(key, out var n) && n.ValueKind != JsonValueKind.Null && (!n.TryGetInt32(out var index) || index < 0 || index >= tabs.Length)) throw Invalid("Invalid workspace tab selection.");
                if (item.TryGetProperty("splitRatio", out var ratio) && (!ratio.TryGetDouble(out var r) || !double.IsFinite(r) || r < .1 || r > .9)) throw Invalid("Invalid workspace split.");
                Bool(item, "verticalSidebarOpen");
            }
            else if (name == "reading-library.json")
            {
                Object(item, "id sourceUrl title byline siteName savedUtc blocks"); Identity(item, ids); Url(item.GetProperty("sourceUrl")); Date(item.GetProperty("savedUtc"));
                if (!TranslationRequest.IsPublicWebAddress(item.GetProperty("sourceUrl").GetString())) throw Invalid("Unsupported reading URL.");
                if (string.IsNullOrWhiteSpace(Text(item.GetProperty("title"), 512))) throw Invalid("Empty article title.");
                Text(item.GetProperty("byline"), 512); Text(item.GetProperty("siteName"), 256);
                int characters = 0;
                var blocks = Array(item.GetProperty("blocks"), 800).ToArray(); if (blocks.Length == 0) throw Invalid("Empty reading article.");
                foreach (var block in blocks)
                {
                    Object(block, "kind text");
                    if (Text(block.GetProperty("kind"), 30) is not ("heading" or "paragraph" or "list" or "quote" or "code")) throw Invalid("Unsupported reading block.");
                    var text = Text(block.GetProperty("text"), 20000); if (string.IsNullOrWhiteSpace(text)) throw Invalid("Empty reading block."); characters += text.Length;
                }
                if (characters > 300000) throw Invalid("Reading article is too long.");
            }
            else
            {
                Object(item, "id source anchor note modifiedAt"); Identity(item, ids); Text(item.GetProperty("note"), 8000); Date(item.GetProperty("modifiedAt"));
                var source = item.GetProperty("source"); Object(source, "id address title accessedAt", "author publishedDate");
                if (!Guid.TryParseExact(Text(source.GetProperty("id"), 32), "N", out var sourceId) || sourceId == Guid.Empty) throw Invalid("Invalid note source ID.");
                Url(source.GetProperty("address")); var address = source.GetProperty("address").GetString()!;
                if (!PageAnnotationStore.TryAddress(address, out var normalized) || normalized != address) throw Invalid("Unsupported note URL.");
                if (Text(source.GetProperty("title"), 512).Any(char.IsControl)) throw Invalid("Invalid note title."); Date(source.GetProperty("accessedAt"));
                foreach (var key in new[] { "author", "publishedDate" }) if (source.TryGetProperty(key, out var metadata) && metadata.ValueKind != JsonValueKind.Null) throw Invalid("Unsupported note metadata.");
                var anchor = item.GetProperty("anchor"); Object(anchor, "exact prefix suffix startOffset");
                if (string.IsNullOrWhiteSpace(Text(anchor.GetProperty("exact"), 4000))) throw Invalid("Empty note quote.");
                Text(anchor.GetProperty("prefix"), 64); Text(anchor.GetProperty("suffix"), 64);
                var start = anchor.GetProperty("startOffset"); if (start.ValueKind != JsonValueKind.Null && (!start.TryGetInt32(out var position) || position < 0 || position > 2000000)) throw Invalid("Invalid note anchor.");
            }
        }
    }
    private static void Object(JsonElement value, string required, string optional = "")
    {
        if (value.ValueKind != JsonValueKind.Object) throw Invalid("Expected a content object.");
        var keys = required.Split(' ', StringSplitOptions.RemoveEmptyEntries); var allowed = keys.Concat(optional.Split(' ', StringSplitOptions.RemoveEmptyEntries)).ToHashSet(StringComparer.Ordinal);
        if (keys.Any(key => !value.TryGetProperty(key, out _)) || value.EnumerateObject().Any(p => !allowed.Contains(p.Name))) throw Invalid("Unknown or missing content field.");
    }
    private static IEnumerable<JsonElement> Array(JsonElement value, int maximum)
    { if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() > maximum) throw Invalid("Invalid content count."); return value.EnumerateArray(); }
    private static string Text(JsonElement value, int maximum)
    { if (value.ValueKind != JsonValueKind.String || value.GetString() is not { } text || text.Length > maximum || text.Contains('\0')) throw Invalid("Invalid content text."); return text; }
    private static void OptionalText(JsonElement item, string key, int maximum)
    { if (item.TryGetProperty(key, out var value) && value.ValueKind != JsonValueKind.Null) Text(value, maximum); }
    private static void Bool(JsonElement item, string key)
    { if (item.TryGetProperty(key, out var value) && value.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) throw Invalid("Invalid content flag."); }
    private static void Date(JsonElement value)
    { if (value.ValueKind != JsonValueKind.String || !value.TryGetDateTimeOffset(out var date) || date == default) throw Invalid("Invalid content date."); }
    private static void Identity(JsonElement item, HashSet<string> ids)
    { var id = Text(item.GetProperty("id"), 32); if (!Guid.TryParseExact(id, "N", out var parsed) || parsed == Guid.Empty || id != parsed.ToString("N") || !ids.Add(id)) throw Invalid("Invalid or duplicate content ID."); }
    private static void Url(JsonElement value)
    { var text = Text(value, 16384); if (!Uri.TryCreate(text, UriKind.Absolute, out var url) || url.Scheme is not ("https" or "http") || url.UserInfo.Length != 0 || !ResearchTrailStore.TryAddress(text, out _)) throw Invalid("Unsupported or authenticated content URL. Remove login/token links before exporting."); }
}
