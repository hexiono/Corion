using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;

namespace Corion.Shell;

// Brings in the browsers ticked in Corion Setup (BrowserDataImport.cs), once, on the first normal window.
public partial class MainWindow
{
    private bool setupImportChecked;

    private static string Count(int n, string thing) => $"{n:N0} {thing}{(n == 1 ? "" : "s")}";

    private async void RunSetupImportRequest()
    {
        if (setupImportChecked || IsPrivateWindow) return;
        setupImportChecked = true;
        var ids = BrowserDataImport.TakeRequest();
        if (ids.Length == 0) return;
        var outcome = await ImportBrowsersAsync(ids);
        if (outcome is not var (lines, results) || closed) return;

        // First-run setup or the update notes may be open: tell the result once they are closed.
        while (!closed && (clearingBrowsingData || OwnedWindows.Cast<Window>().Any(window => window.IsVisible))) await Task.Delay(500);
        if (closed) return;
        var text = new StringBuilder("Corion brought in what you picked in setup.\n\n").AppendJoin("\n", lines);
        var locked = results.Where(r => r.LockedLogins > 0).Select(r => (r.Id, r.LockedLogins)).ToArray();
        if (locked.Length == 0)
        {
            CorionMessageBox.Show(this, text.ToString(), "Brought in from your old browser", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        text.Append("\n\nBring those logins too? It takes one export in that browser.");
        if (CorionMessageBox.Show(this, text.ToString(), "Brought in from your old browser", MessageBoxButton.YesNo, MessageBoxImage.Information, MessageBoxResult.Yes) == MessageBoxResult.Yes && !closed)
            OpenLoginImport(locked);
    }

    /// <summary>
    /// Brings bookmarks, saved logins and most used sites from the given browsers (setup request or the welcome step).
    /// One line per browser for the person. Null when reading failed as a whole.
    /// </summary>
    internal async Task<(List<string> Lines, BrowserDataImport.Result[] Results)?> ImportBrowsersAsync(string[] ids)
    {
        BrowserDataImport.Result[] results;
        try { results = await Task.Run(() => ids.Select(BrowserDataImport.Read).ToArray()); }
        catch (Exception error) { CrashLog.Write("Browser import failed", error); return null; }
        if (closed) return null;

        // Bookmarks: same merge rules as Import bookmarks (no duplicate address in the same folder).
        var next = bookmarks.ToList();
        var folders = GetBookmarkFolders().ToList();
        var knownFolders = new HashSet<string>(folders, StringComparer.OrdinalIgnoreCase);
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var b in next) known.Add(b.Address + "\n" + (b.Folder ?? ""));
        var lines = new List<string>();
        foreach (var result in results)
        {
            var addedBookmarks = 0;
            foreach (var b in result.Bookmarks)
            {
                if (!known.Add(b.Address + "\n" + (b.Folder ?? ""))) continue;
                next.Add(b);
                addedBookmarks++;
                if (b.Folder is { } folder && knownFolders.Add(folder)) folders.Add(folder);
            }
            var addedLogins = 0;
            var have = services.Logins.Summaries.Select(l => l.Origin + "\n" + l.Username).ToHashSet(StringComparer.Ordinal);
            var skipped = result.SkippedLogins;
            foreach (var (origin, username, password) in result.Logins)
            {
                if (have.Contains(origin + "\n" + username.Trim())) continue; // Corion's own password may be newer: never replace it
                try { services.Logins.Save(origin, username, password); addedLogins++; }
                catch (Exception e) when (e is ArgumentException or InvalidOperationException or IOException or CryptographicException) { skipped++; }
            }
            result.Logins.Clear(); // drop the plain passwords now
            var addedSites = 0;
            if (result.TopSites.Count > 0)
                try { addedSites = services.Taskbar.SeedVisits(result.TopSites); }
                catch (Exception e) when (TaskbarStore.IsStorageFailure(e) || e is InvalidOperationException) { }
            var line = result.Browser + ": " + (result.Problem is { } problem && addedBookmarks == 0 && addedLogins == 0 && addedSites == 0
                ? "nothing brought in (" + problem + ")"
                : addedBookmarks == 0 && addedLogins == 0 && addedSites == 0 ? "nothing new to bring in"
                : Count(addedBookmarks, "bookmark") + ", " + Count(addedLogins, "login") + ", " + Count(addedSites, "favourite site"));
            if (result.LockedLogins > 0) line += $"\n    {Count(result.LockedLogins, "login")} can only be opened by {result.Browser}";
            if (skipped > 0) line += $"\n    {Count(skipped, "login")} skipped (no username, not HTTPS or unreadable)";
            lines.Add(line);
        }
        if (next.Count != bookmarks.Count || folders.Count != GetBookmarkFolders().Count) SaveBookmarksAndFolders(next, folders);
        foreach (var tab in tabs.Where(tab => IsNormalStartPage(tab.Browser.Address)).ToArray()) ApplyDashboardAppearance(tab);
        return (lines, results);
    }
}
