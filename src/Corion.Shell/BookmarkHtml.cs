using System.IO;
using System.Net;
using System.Text;

namespace Corion.Shell;

// Netscape exports are HTML, not XML: DT/P closing tags are usually omitted.
// A bounded tokenizer avoids both XML assumptions and executing any source HTML.
internal static class BookmarkHtml
{
    internal const int MaximumFileBytes = 5 * 1024 * 1024;
    private const int MaximumEntries = 10_000;
    private const int MaximumDepth = 64;
    private const int MaximumTextLength = 8_192;

    internal sealed record ImportResult(IReadOnlyList<BookmarkEntry> Bookmarks,
        IReadOnlyList<string> Folders, int Skipped, bool FlattenedFolders, int RenamedFolders);
    private sealed record Tag(string Name, bool Closing, Dictionary<string, string> Attributes);

    internal static ImportResult Read(string filename)
    {
        // Read no more than the limit even if the selected file grows after inspection.
        using var stream = new FileStream(filename, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length > MaximumFileBytes) throw Invalid("Choose a bookmark HTML file smaller than 5 MiB.");
        using var memory = new MemoryStream();
        var buffer = new byte[8192];
        int count;
        while ((count = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (memory.Length + count > MaximumFileBytes) throw Invalid("The bookmark file exceeds 5 MiB.");
            memory.Write(buffer, 0, count);
        }
        memory.Position = 0;
        using var reader = new StreamReader(memory, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: true);
        return Parse(reader.ReadToEnd());
    }

    private static ImportResult Parse(string html)
    {
        var bookmarks = new List<BookmarkEntry>();
        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var folderSuffixes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var paths = new Stack<string?>();
        var text = new StringBuilder();
        string? capture = null, address = null, pendingFolder = null;
        var sawHeader = false;
        var sawRoot = false;
        var anchors = 0;
        var folderCount = 0;
        var skipped = 0;
        var flattenedFolders = false;
        var renamedFolders = 0;
        var index = 0;
        while (index < html.Length)
        {
            if (html[index] != '<')
            {
                var end = html.IndexOf('<', index);
                if (end < 0) end = html.Length;
                if (capture is not null)
                {
                    if (text.Length + end - index > MaximumTextLength) throw Invalid("A bookmark name is too long.");
                    text.Append(html, index, end - index);
                }
                index = end;
                continue;
            }
            if (html.AsSpan(index).StartsWith("<!--", StringComparison.Ordinal))
            {
                var end = html.IndexOf("-->", index + 4, StringComparison.Ordinal);
                if (end < 0) throw Invalid("The HTML contains an unfinished comment.");
                index = end + 3;
                continue;
            }
            var tagEnd = FindTagEnd(html, index + 1);
            var raw = html[(index + 1)..tagEnd].Trim();
            index = tagEnd + 1;
            if (raw.StartsWith("!DOCTYPE", StringComparison.OrdinalIgnoreCase))
            {
                sawHeader |= raw.Contains("NETSCAPE-Bookmark-file-1", StringComparison.OrdinalIgnoreCase);
                continue;
            }
            if (raw.StartsWith('!') || raw.StartsWith('?')) continue;
            var tag = ParseTag(raw);
            if (tag.Name is "script" or "style")
            {
                if (!tag.Closing)
                {
                    var close = html.IndexOf("</" + tag.Name, index, StringComparison.OrdinalIgnoreCase);
                    if (close < 0) throw Invalid("The HTML contains an unfinished element.");
                    index = FindTagEnd(html, close + 2) + 1;
                }
                continue;
            }
            if (tag.Name is "a" or "h3")
            {
                if (!tag.Closing)
                {
                    if (capture is not null || paths.Count == 0) throw Invalid("The bookmark structure is incomplete.");
                    if (pendingFolder is not null) throw Invalid("A folder is missing its bookmark list.");
                    capture = tag.Name;
                    text.Clear();
                    address = tag.Attributes.GetValueOrDefault("href");
                    if (tag.Name == "a" && ++anchors > MaximumEntries) throw Invalid("Import at most 10,000 bookmarks at a time.");
                    if (tag.Name == "h3" && ++folderCount > MaximumEntries) throw Invalid("Import at most 10,000 folders at a time.");
                }
                else
                {
                    if (capture != tag.Name) throw Invalid("A bookmark or folder name is unfinished.");
                    var title = WebUtility.HtmlDecode(text.ToString()).Trim();
                    if (tag.Name == "h3")
                    {
                        if (title.Length == 0) throw Invalid("A bookmark folder has no name.");
                        pendingFolder = title;
                    }
                    else if (TryCanonicalAddress(WebUtility.HtmlDecode(address ?? string.Empty), out var canonical))
                        bookmarks.Add(new BookmarkEntry(title.Length == 0 ? canonical : title, canonical, paths.Peek()));
                    else skipped++;
                    capture = null;
                    address = null;
                }
                continue;
            }
            if (tag.Name != "dl") continue;
            if (capture is not null) throw Invalid("A bookmark or folder name is unfinished.");
            if (tag.Closing)
            {
                if (paths.Count == 0 || pendingFolder is not null) throw Invalid("The folder lists are unbalanced.");
                paths.Pop();
            }
            else
            {
                if (paths.Count >= MaximumDepth) throw Invalid("Bookmark folders are nested too deeply.");
                string? path;
                if (paths.Count == 0)
                {
                    if (sawRoot || pendingFolder is not null) throw Invalid("The HTML has more than one root bookmark list.");
                    path = null;
                    sawRoot = true;
                }
                else
                {
                    if (pendingFolder is null) throw Invalid("A nested bookmark list has no folder name.");
                    path = paths.Peek() is { } parent ? parent + " / " + pendingFolder : pendingFolder;
                    flattenedFolders |= paths.Count > 1;
                    // The saved model has flat, case-insensitive folder labels.
                    // Keep different source folders distinct even when a literal
                    // name collides with a flattened path, or differs only by case.
                    var unique = UniqueFolderLabel(path, folders, folderSuffixes);
                    if (unique != path) renamedFolders++;
                    path = unique;
                    if (path.Length > MaximumTextLength) throw Invalid("A bookmark folder path is too long.");
                }
                paths.Push(path);
                pendingFolder = null;
            }
        }
        if (!sawHeader || !sawRoot || paths.Count != 0 || capture is not null || pendingFolder is not null)
            throw Invalid("Choose a complete Netscape bookmark HTML export from Brave, Chrome or Firefox.");
        return new ImportResult(bookmarks, folders.ToArray(), skipped, flattenedFolders, renamedFolders);
    }

    private static string UniqueFolderLabel(string label, HashSet<string> folders, Dictionary<string, int> suffixes)
    {
        if (folders.Add(label)) return label;
        var suffix = suffixes.GetValueOrDefault(label, 2);
        string candidate;
        do { candidate = label + " (" + suffix++ + ")"; } while (!folders.Add(candidate));
        suffixes[label] = suffix;
        return candidate;
    }

    private static int FindTagEnd(string html, int start)
    {
        char quote = '\0';
        for (var index = start; index < html.Length; index++)
        {
            var character = html[index];
            if (quote != '\0') { if (character == quote) quote = '\0'; }
            else if (character is '\'' or '"') quote = character;
            else if (character == '>') return index;
        }
        throw Invalid("The HTML contains an unfinished tag.");
    }

    private static Tag ParseTag(string raw)
    {
        var index = 0;
        var closing = raw.StartsWith('/');
        if (closing) index++;
        var nameStart = index;
        while (index < raw.Length && !char.IsWhiteSpace(raw[index]) && raw[index] != '/') index++;
        var name = raw[nameStart..index].ToLowerInvariant();
        var attributes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        while (index < raw.Length)
        {
            while (index < raw.Length && (char.IsWhiteSpace(raw[index]) || raw[index] == '/')) index++;
            var start = index;
            while (index < raw.Length && !char.IsWhiteSpace(raw[index]) && raw[index] is not '=' and not '/') index++;
            if (index == start) { index++; continue; }
            var key = raw[start..index];
            while (index < raw.Length && char.IsWhiteSpace(raw[index])) index++;
            var value = string.Empty;
            if (index < raw.Length && raw[index] == '=')
            {
                index++;
                while (index < raw.Length && char.IsWhiteSpace(raw[index])) index++;
                if (index < raw.Length && (raw[index] is '\'' or '"'))
                {
                    var quote = raw[index++];
                    start = index;
                    while (index < raw.Length && raw[index] != quote) index++;
                    if (index == raw.Length) throw Invalid("The HTML contains an unfinished attribute.");
                    value = raw[start..index++];
                }
                else
                {
                    start = index;
                    while (index < raw.Length && !char.IsWhiteSpace(raw[index])) index++;
                    value = raw[start..index];
                }
            }
            // Browser exports may carry large ICON data and many attributes.
            // Only retain the one attribute used by bookmark interchange.
            if (key.Equals("href", StringComparison.OrdinalIgnoreCase)) attributes.TryAdd(key, value);
        }
        return new Tag(name, closing, attributes);
    }

    internal static bool TryCanonicalAddress(string address, out string canonical)
    {
        canonical = string.Empty;
        address = address.Trim();
        if (address.Length == 0 || address.Length > MaximumTextLength ||
            (!address.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !address.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) ||
            address.Any(character => char.IsControl(character) || char.IsWhiteSpace(character)) ||
            !Uri.TryCreate(address, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            uri.UserInfo.Length != 0 || uri.Host.Length == 0) return false;
        try { canonical = new UriBuilder(uri) { Host = uri.IdnHost }.Uri.AbsoluteUri; }
        catch (UriFormatException) { return false; }
        return true;
    }

    internal static string Export(IEnumerable<BookmarkEntry> bookmarks, IEnumerable<string> folders, out int skipped)
    {
        var root = new FolderNode(string.Empty);
        foreach (var folder in folders) AddFolder(root, folder);
        skipped = 0;
        foreach (var bookmark in bookmarks)
        {
            if (!TryCanonicalAddress(bookmark.Address, out var address)) { skipped++; continue; }
            var folder = string.IsNullOrWhiteSpace(bookmark.Folder) ? root : AddFolder(root, bookmark.Folder);
            folder.Bookmarks.Add(bookmark with { Address = address });
        }
        var output = new StringBuilder("<!DOCTYPE NETSCAPE-Bookmark-file-1>\n<!-- Exported by Corion -->\n<META HTTP-EQUIV=\"Content-Type\" CONTENT=\"text/html; charset=UTF-8\">\n<TITLE>Bookmarks</TITLE>\n<H1>Bookmarks</H1>\n");
        WriteFolder(root, output, 0);
        return output.ToString();
    }

    private sealed class FolderNode(string name)
    {
        internal string Name { get; } = name;
        internal List<BookmarkEntry> Bookmarks { get; } = [];
        internal Dictionary<string, FolderNode> Children { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private static FolderNode AddFolder(FolderNode root, string name)
    {
        // Folder strings have always been literal names. In particular, slashes
        // and backslashes in existing names never imply hierarchy or escaping.
        if (!root.Children.TryGetValue(name, out var folder))
            root.Children.Add(name, folder = new FolderNode(name));
        return folder;
    }

    private static void WriteFolder(FolderNode folder, StringBuilder output, int depth)
    {
        var indent = new string(' ', depth * 4);
        output.Append(indent).Append("<DL><p>\n");
        foreach (var bookmark in folder.Bookmarks)
            output.Append(indent).Append("    <DT><A HREF=\"").Append(WebUtility.HtmlEncode(bookmark.Address))
                .Append("\">").Append(WebUtility.HtmlEncode(bookmark.Title)).Append("</A>\n");
        foreach (var child in folder.Children.Values)
        {
            output.Append(indent).Append("    <DT><H3>").Append(WebUtility.HtmlEncode(child.Name)).Append("</H3>\n");
            WriteFolder(child, output, depth + 1);
        }
        output.Append(indent).Append("</DL><p>\n");
    }

    private static InvalidDataException Invalid(string message) => new(message);
}
