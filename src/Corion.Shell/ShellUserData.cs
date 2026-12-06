using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Corion.Shell;

public sealed record BookmarkEntry(string Title, string Address,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Folder = null);

internal static class ShellUserData
{
    private static string DirectoryPath => ProfilePaths.DataDirectory;

    public static List<BookmarkEntry> ReadBookmarks()
    {
        try
        {
            var file = Path.Combine(DirectoryPath, "bookmarks.json");
            var entries = File.Exists(file)
                ? JsonSerializer.Deserialize<List<BookmarkEntry>>(File.ReadAllText(file)) ?? [] : [];
            return entries.Where(entry => entry is not null &&
                Uri.TryCreate(entry.Address, UriKind.Absolute, out var uri) &&
                (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
                .Select(entry => new BookmarkEntry(
                    string.IsNullOrWhiteSpace(entry.Title) ? entry.Address : entry.Title, entry.Address,
                    string.IsNullOrWhiteSpace(entry.Folder) ? null : entry.Folder.Trim()))
                .ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return []; }
    }

    public static void WriteBookmarks(IEnumerable<BookmarkEntry> entries)
        => WriteJson("bookmarks.json", entries);

    // Empty folders need their own list so creating a folder does not require
    // a placeholder bookmark or change the bookmarks.json array contract.
    public static List<string> ReadBookmarkFolders()
    {
        try
        {
            var file = Path.Combine(DirectoryPath, "bookmark-folders.json");
            var folders = File.Exists(file)
                ? JsonSerializer.Deserialize<List<string>>(File.ReadAllText(file)) ?? [] : [];
            return folders.Where(folder => !string.IsNullOrWhiteSpace(folder))
                .Select(folder => folder.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return []; }
    }

    public static void WriteBookmarkFolders(IEnumerable<string> folders)
        => WriteJson("bookmark-folders.json", folders);

    private static void WriteJson<T>(string filename, T value)
    {
        Directory.CreateDirectory(DirectoryPath);
        var file = Path.Combine(DirectoryPath, filename);
        var temporary = Path.Combine(DirectoryPath, ".bookmarks-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, value);
                stream.Flush(flushToDisk: true);
            }
            // Keep the previously saved list intact if writing the new list fails.
            File.Move(temporary, file, overwrite: true);
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    public static string ReadNotes()
    {
        try
        {
            var file = Path.Combine(DirectoryPath, "notes.txt");
            return File.Exists(file) ? File.ReadAllText(file) : string.Empty;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return string.Empty; }
    }

    public static void WriteNotes(string notes)
    {
        Directory.CreateDirectory(DirectoryPath);
        File.WriteAllText(Path.Combine(DirectoryPath, "notes.txt"), notes);
    }
}
