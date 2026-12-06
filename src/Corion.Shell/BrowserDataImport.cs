using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Corion.Shell;

/// <summary>
/// Import at install (30 Nov 2026): picking a browser in setup brings in its bookmarks and saved logins. Setup writes import-request.json next to Corion.exe with the browsers ticked;
/// the first Corion window reads it once (then deletes it) and brings in bookmarks and saved logins.
/// Everything is read locally, read only, from copies of the files (works while the other browser is open);
/// nothing is sent anywhere. Chromium logins are decrypted with the Windows account key the browser itself uses
/// (DPAPI + AES-GCM, "v10"). Chrome's newer app-bound logins ("v20") can only be opened by Chrome itself: those are
/// counted and the person is told they stayed behind (login CSV import is in Beta-Additions). Firefox: bookmarks only (its logins need its own NSS).
/// NOTE for merging with Corion-5.0-Beta-Additions/BrowserImport.cs (another session, same day): that file also
/// finds Chromium bookmark files; keep one finder when both land.
/// </summary>
internal static class BrowserDataImport
{
    internal const string RequestFileName = "import-request.json";

    internal sealed class Result
    {
        public string Browser = "";
        public string Id = "";
        public List<BookmarkEntry> Bookmarks = [];
        public List<(string Origin, string Username, string Password)> Logins = [];
        public int LockedLogins;   // Chrome app-bound ("v20"): only Chrome can open them
        public int SkippedLogins;  // unreadable rows
        /// <summary>Most used pages and the browser's own new-tab favourites (favourites get a big count so they lead).</summary>
        public List<(string Url, string Title, int Count)> TopSites = [];
        public string? Problem;
    }

    /// <summary>Every browser Corion can bring things from, and whether it is on this PC (welcome step, 2 Dec 2026).</summary>
    internal static (string Id, string Name, bool Found)[] Available()
    {
        var list = new List<(string, string, bool)>
        {
            ("corion4", "Corion 4", File.Exists(Path.Combine(Local, "Corion", "Shell", "bookmarks.json")) || File.Exists(Path.Combine(Local, "Corion", "Shell", "logins.bin"))),
        };
        foreach (var known in Chromium)
            list.Add((known.Id, known.Name, Directory.Exists(Path.Combine(known.Roaming ? Roaming : Local, known.Folder))));
        list.Insert(2, ("firefox", "Firefox", Directory.Exists(Path.Combine(Roaming, @"Mozilla\Firefox\Profiles"))));
        return list.ToArray();
    }

    private static readonly (string Id, string Name, bool Roaming, string Folder)[] Chromium =
    {
        ("chrome", "Google Chrome", false, @"Google\Chrome\User Data"),
        ("edge", "Microsoft Edge", false, @"Microsoft\Edge\User Data"),
        ("brave", "Brave", false, @"BraveSoftware\Brave-Browser\User Data"),
        ("vivaldi", "Vivaldi", false, @"Vivaldi\User Data"),
        ("opera", "Opera", true, @"Opera Software\Opera Stable"),
        ("operagx", "Opera GX", true, @"Opera Software\Opera GX Stable"),
    };

    private static string Local => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    private static string Roaming => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

    /// <summary>The browsers setup asked for, or empty. The request file is removed so this runs once.</summary>
    internal static string[] TakeRequest()
    {
        var file = Path.Combine(AppContext.BaseDirectory, RequestFileName);
        if (!File.Exists(file)) return [];
        try
        {
            using var json = JsonDocument.Parse(File.ReadAllText(file));
            return json.RootElement.TryGetProperty("browsers", out var list) && list.ValueKind == JsonValueKind.Array
                ? list.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!.ToLowerInvariant()).Distinct().Take(10).ToArray()
                : [];
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return []; }
        finally { try { File.Delete(file); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
    }

    internal static Result Read(string id)
    {
        var result = new Result { Browser = id, Id = id };
        try
        {
            if (id == "firefox") { result.Browser = "Firefox"; ReadFirefox(result); return result; }
            if (id is "corion4" or "corion") { result.Browser = "Corion 4"; ReadCorion4(result); return result; }
            var known = Chromium.FirstOrDefault(b => b.Id == id);
            if (known.Id is null) { result.Problem = "unknown browser"; return result; }
            result.Browser = known.Name;
            var root = Path.Combine(known.Roaming ? Roaming : Local, known.Folder);
            if (!Directory.Exists(root)) { result.Problem = "not found on this PC"; return result; }
            // Opera keeps its profile in the root; the others in the last-used profile (Default unless Local State says otherwise).
            var profile = known.Roaming ? root : Path.Combine(root, LastUsedProfile(root));
            ReadChromiumBookmarks(Path.Combine(profile, "Bookmarks"), result);
            ReadChromiumLogins(root, Path.Combine(profile, "Login Data"), result);
            ReadChromiumTopSites(profile, result);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or CryptographicException or InvalidDataException)
        {
            result.Problem = e.Message;
        }
        return result;
    }

    private static string LastUsedProfile(string root)
    {
        try
        {
            using var state = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "Local State")));
            if (state.RootElement.TryGetProperty("profile", out var p) && p.TryGetProperty("last_used", out var last) &&
                last.GetString() is { Length: > 0 } name && Directory.Exists(Path.Combine(root, name)) && !name.Contains("..")) return name;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException or InvalidOperationException) { }
        return "Default";
    }

    // ---- Bookmarks ----

    private static void ReadChromiumBookmarks(string file, Result result)
    {
        if (!File.Exists(file) || new FileInfo(file).Length > 20 * 1024 * 1024) return;
        using var json = JsonDocument.Parse(File.ReadAllText(file));
        if (!json.RootElement.TryGetProperty("roots", out var roots)) return;
        foreach (var (key, label) in new[] { ("bookmark_bar", (string?)null), ("other", "Other bookmarks"), ("synced", "Mobile bookmarks") })
            if (roots.TryGetProperty(key, out var node)) WalkChromium(node, label, result.Bookmarks, 0);
    }

    private static void WalkChromium(JsonElement node, string? folder, List<BookmarkEntry> into, int depth)
    {
        if (depth > 12 || into.Count >= 10_000 || !node.TryGetProperty("children", out var children)) return;
        foreach (var child in children.EnumerateArray())
        {
            var type = child.TryGetProperty("type", out var t) ? t.GetString() : null;
            var name = child.TryGetProperty("name", out var n) ? n.GetString()?.Trim() ?? "" : "";
            if (type == "url" && child.TryGetProperty("url", out var u) && BookmarkHtml.TryCanonicalAddress(u.GetString() ?? "", out var address))
                into.Add(new BookmarkEntry(name.Length == 0 ? address : name, address, folder));
            else if (type == "folder")
                WalkChromium(child, folder is null ? (name.Length == 0 ? null : name) : folder + " / " + name, into, depth + 1);
        }
    }

    // ---- Most used pages and new-tab favourites ----

    private static void ReadChromiumTopSites(string profile, Result result)
    {
        // The browser's own new-tab shortcuts (Chrome "custom links") are what the person picked: they lead.
        try
        {
            var preferences = Path.Combine(profile, "Preferences");
            if (File.Exists(preferences) && new FileInfo(preferences).Length < 20 * 1024 * 1024)
            {
                using var json = JsonDocument.Parse(File.ReadAllText(preferences));
                if (json.RootElement.TryGetProperty("custom_links", out var custom) && custom.TryGetProperty("list", out var links) && links.ValueKind == JsonValueKind.Array)
                    foreach (var link in links.EnumerateArray().Take(20))
                        if (link.TryGetProperty("url", out var u) && BookmarkHtml.TryCanonicalAddress(u.GetString() ?? "", out var address))
                            result.TopSites.Add((address, link.TryGetProperty("title", out var t) ? t.GetString() ?? "" : "", 500));
            }
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException or InvalidOperationException) { }
        var history = Path.Combine(profile, "History");
        if (!File.Exists(history)) return;
        try
        {
            using var db = Sqlite.OpenCopy(history);
            foreach (var row in db.Query("SELECT url, title, visit_count FROM urls WHERE hidden = 0 AND visit_count > 1 ORDER BY visit_count DESC LIMIT 60", 3))
                if (BookmarkHtml.TryCanonicalAddress(row[0] ?? "", out var address) && int.TryParse(row[2], out var count))
                    result.TopSites.Add((address, row[1] ?? "", Math.Min(count, 400)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { }
    }

    private static void ReadFirefox(Result result)
    {
        var profiles = Path.Combine(Roaming, @"Mozilla\Firefox\Profiles");
        if (!Directory.Exists(profiles)) { result.Problem = "not found on this PC"; return; }
        // The most recently used profile has the newest places.sqlite.
        var places = Directory.GetDirectories(profiles).Select(d => Path.Combine(d, "places.sqlite")).Where(File.Exists)
            .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
        if (places is null) return;
        // Firefox logins need Firefox's own code to open: only count them, the person exports them there.
        var logins = Path.Combine(Path.GetDirectoryName(places)!, "logins.json");
        if (File.Exists(logins) && new FileInfo(logins).Length < 20 * 1024 * 1024)
            try
            {
                using var json = JsonDocument.Parse(File.ReadAllText(logins));
                if (json.RootElement.TryGetProperty("logins", out var list) && list.ValueKind == JsonValueKind.Array) result.LockedLogins = list.GetArrayLength();
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
        using var db = Sqlite.OpenCopy(places);
        foreach (var row in db.Query("SELECT url, title, visit_count FROM moz_places WHERE hidden = 0 AND visit_count > 1 ORDER BY frecency DESC LIMIT 60", 3))
            if (BookmarkHtml.TryCanonicalAddress(row[0] ?? "", out var visited) && int.TryParse(row[2], out var count))
                result.TopSites.Add((visited, row[1] ?? "", Math.Min(count, 400)));
        foreach (var row in db.Query("SELECT b.title, p.url, f.title, f.parent FROM moz_bookmarks b JOIN moz_places p ON p.id = b.fk " +
                                     "LEFT JOIN moz_bookmarks f ON f.id = b.parent WHERE b.type = 1 LIMIT 10000", 4))
        {
            if (!BookmarkHtml.TryCanonicalAddress(row[1] ?? "", out var address)) continue;
            // Firefox's own top folders (toolbar, menu, other, mobile) have parent 1; anything deeper is the person's folder.
            var folder = row[3] == "1" ? null : row[2];
            result.Bookmarks.Add(new BookmarkEntry(string.IsNullOrWhiteSpace(row[0]) ? address : row[0]!, address, string.IsNullOrWhiteSpace(folder) ? null : folder));
        }
    }

    private static void ReadCorion4(Result result)
    {
        var shell = Path.Combine(Local, "Corion", "Shell");
        if (string.Equals(Path.GetFullPath(shell).TrimEnd('\\'), Path.GetFullPath(ProfilePaths.DataDirectory).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
        { result.Problem = "this is the same profile"; return; }
        var bookmarks = Path.Combine(shell, "bookmarks.json");
        if (File.Exists(bookmarks))
            foreach (var entry in JsonSerializer.Deserialize<List<BookmarkEntry>>(File.ReadAllText(bookmarks)) ?? [])
                if (entry is not null && BookmarkHtml.TryCanonicalAddress(entry.Address, out var address))
                    result.Bookmarks.Add(new BookmarkEntry(string.IsNullOrWhiteSpace(entry.Title) ? address : entry.Title, address, string.IsNullOrWhiteSpace(entry.Folder) ? null : entry.Folder));
        var logins = Path.Combine(shell, "logins.bin");
        if (!File.Exists(logins)) return;
        var vault = new LoginVault(logins);
        foreach (var login in vault.Summaries)
        {
            try { result.Logins.Add((login.Origin, login.Username, vault.ReadPassword(login.Id))); }
            catch (Exception e) when (e is CryptographicException or InvalidOperationException or IOException) { result.SkippedLogins++; }
        }
    }

    // ---- Chromium logins ----

    private static void ReadChromiumLogins(string root, string file, Result result)
    {
        if (!File.Exists(file)) return;
        byte[]? key = null;
        try
        {
            using var state = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "Local State")));
            var wrapped = Convert.FromBase64String(state.RootElement.GetProperty("os_crypt").GetProperty("encrypted_key").GetString() ?? "");
            if (wrapped.Length > 5 && Encoding.ASCII.GetString(wrapped, 0, 5) == "DPAPI")
                key = ProtectedData.Unprotect(wrapped[5..], null, DataProtectionScope.CurrentUser);
        }
        catch (Exception e) when (e is IOException or JsonException or KeyNotFoundException or FormatException or CryptographicException or InvalidOperationException) { }
        using var db = Sqlite.OpenCopy(file);
        foreach (var row in db.QueryWithBlob("SELECT origin_url, username_value, password_value FROM logins WHERE blacklisted_by_user = 0 LIMIT 10000"))
        {
            var origin = LoginVault.Origin(row.Text0);
            if (origin is null || row.Blob is not { Length: > 0 } blob) { result.SkippedLogins++; continue; }
            var prefix = blob.Length >= 3 ? Encoding.ASCII.GetString(blob, 0, 3) : "";
            string? password = null;
            try
            {
                if (prefix is "v10" or "v11" && key is { Length: 32 } && blob.Length > 3 + 12 + 16)
                {
                    var nonce = blob.AsSpan(3, 12);
                    var cipher = blob.AsSpan(15, blob.Length - 15 - 16);
                    var tag = blob.AsSpan(blob.Length - 16);
                    var plain = new byte[cipher.Length];
                    using var aes = new AesGcm(key, 16);
                    aes.Decrypt(nonce, cipher, tag, plain);
                    password = Encoding.UTF8.GetString(plain);
                    CryptographicOperations.ZeroMemory(plain);
                }
                else if (prefix == "v20") { result.LockedLogins++; continue; }
                else password = Encoding.UTF8.GetString(ProtectedData.Unprotect(blob, null, DataProtectionScope.CurrentUser)); // very old Chromium
            }
            catch (CryptographicException) { result.SkippedLogins++; continue; }
            if (string.IsNullOrEmpty(password)) { result.SkippedLogins++; continue; }
            result.Logins.Add((origin, row.Text1 ?? "", password));
        }
        if (key is not null) CryptographicOperations.ZeroMemory(key);
    }

    // ---- Minimal read-only SQLite through Windows' own winsqlite3.dll (no extra download) ----

    private sealed class Sqlite : IDisposable
    {
        private IntPtr db;
        private readonly string copy;

        private Sqlite(string copy) { this.copy = copy; }

        /// <summary>Copies the database (browsers keep it locked) and opens the copy read only.</summary>
        internal static Sqlite OpenCopy(string file)
        {
            var copy = Path.Combine(Path.GetTempPath(), "corion-import-" + Guid.NewGuid().ToString("N") + ".db");
            var s = new Sqlite(copy);
            try
            {
                CopyShared(file, copy);
                // Newest changes (a bookmark added a minute ago) can still be in the write-ahead file.
                if (File.Exists(file + "-wal")) CopyShared(file + "-wal", copy + "-wal");
            }
            catch { s.Dispose(); throw; }
            if (sqlite3_open_v2(Encoding.UTF8.GetBytes(copy + "\0"), out s.db, 0x00000001 /* READONLY */, IntPtr.Zero) != 0)
            { s.Dispose(); throw new InvalidDataException("The browser's data file could not be opened."); }
            return s;
        }

        private static void CopyShared(string from, string to)
        {
            using var source = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var target = File.Create(to);
            source.CopyTo(target);
        }

        internal IEnumerable<string?[]> Query(string sql, int columns)
        {
            foreach (var row in Rows(sql))
            {
                var values = new string?[columns];
                for (var i = 0; i < columns; i++) values[i] = Text(row, i);
                yield return values;
            }
        }

        internal IEnumerable<(string? Text0, string? Text1, byte[]? Blob)> QueryWithBlob(string sql)
        {
            foreach (var row in Rows(sql))
            {
                byte[]? blob = null;
                var size = sqlite3_column_bytes(row, 2);
                var pointer = sqlite3_column_blob(row, 2);
                if (size > 0 && size < 1 << 20 && pointer != IntPtr.Zero) { blob = new byte[size]; Marshal.Copy(pointer, blob, 0, size); }
                yield return (Text(row, 0), Text(row, 1), blob);
            }
        }

        private IEnumerable<IntPtr> Rows(string sql)
        {
            if (sqlite3_prepare_v2(db, Encoding.UTF8.GetBytes(sql + "\0"), -1, out var statement, IntPtr.Zero) != 0) throw new InvalidDataException("The browser's data file has an unexpected layout.");
            try { while (sqlite3_step(statement) == 100 /* ROW */) yield return statement; }
            finally { sqlite3_finalize(statement); }
        }

        private static string? Text(IntPtr statement, int column)
        {
            var pointer = sqlite3_column_text(statement, column);
            return pointer == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(pointer);
        }

        public void Dispose()
        {
            if (db != IntPtr.Zero) { sqlite3_close(db); db = IntPtr.Zero; }
            foreach (var suffix in new[] { "", "-wal", "-shm", "-journal" }) // never leave login data behind in Temp
                try { File.Delete(copy + suffix); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }

        private const string Lib = "winsqlite3.dll";
        [DllImport(Lib)] private static extern int sqlite3_open_v2(byte[] filename, out IntPtr db, int flags, IntPtr vfs);
        [DllImport(Lib)] private static extern int sqlite3_close(IntPtr db);
        [DllImport(Lib)] private static extern int sqlite3_prepare_v2(IntPtr db, byte[] sql, int bytes, out IntPtr statement, IntPtr tail);
        [DllImport(Lib)] private static extern int sqlite3_step(IntPtr statement);
        [DllImport(Lib)] private static extern int sqlite3_finalize(IntPtr statement);
        [DllImport(Lib)] private static extern IntPtr sqlite3_column_text(IntPtr statement, int column);
        [DllImport(Lib)] private static extern IntPtr sqlite3_column_blob(IntPtr statement, int column);
        [DllImport(Lib)] private static extern int sqlite3_column_bytes(IntPtr statement, int column);
    }
}
