using System.IO;
using System.Text;
using System.Windows;
using Microsoft.Win32;

namespace Corion.Shell;

public partial class MainWindow
{
    internal void ImportBookmarks()
    {
        if (closed || clearingBrowsingData) return;
        CloseAllPopups();
        var owner = bookmarkManager ?? (Window)this;
        var dialog = new OpenFileDialog
        {
            Title = "Import bookmarks", Filter = "Bookmark HTML (*.html;*.htm)|*.html;*.htm",
            CheckFileExists = true, Multiselect = false
        };
        if (dialog.ShowDialog(owner) != true) return;
        try
        {
            var imported = BookmarkHtml.Read(dialog.FileName);
            var next = bookmarks.ToList();
            var folders = GetBookmarkFolders().ToList();
            var knownFolders = new HashSet<string>(folders, StringComparer.OrdinalIgnoreCase);
            var known = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            bool Remember(string address, string? folder)
            {
                if (!known.TryGetValue(address, out var names))
                    known.Add(address, names = new HashSet<string>(StringComparer.OrdinalIgnoreCase));
                return names.Add(folder ?? string.Empty);
            }
            foreach (var bookmark in next)
                if (BookmarkHtml.TryCanonicalAddress(bookmark.Address, out var address))
                    Remember(address, bookmark.Folder);
            var duplicates = 0;
            foreach (var bookmark in imported.Bookmarks)
            {
                if (Remember(bookmark.Address, bookmark.Folder)) next.Add(bookmark);
                else duplicates++;
            }
            foreach (var folder in imported.Folders)
                if (knownFolders.Add(folder)) folders.Add(folder);
            var added = next.Count - bookmarks.Count;
            var addedFolders = folders.Count - GetBookmarkFolders().Count;
            var summary = $"Add {added:N0} bookmarks and {addedFolders:N0} folders to your collection?";
            if (imported.FlattenedFolders) summary += "\nNested folders will use flat labels such as Parent / Child.";
            if (imported.RenamedFolders > 0) summary += $"\n{imported.RenamedFolders:N0} colliding folder labels will have a number added to keep their bookmarks separate.";
            if (duplicates > 0) summary += $"\n{duplicates:N0} duplicate bookmarks will be skipped.";
            if (imported.Skipped > 0) summary += $"\n{imported.Skipped:N0} addresses will be skipped because they are not valid HTTP or HTTPS websites without credentials.";
            if (added == 0 && addedFolders == 0)
            {
                CorionMessageBox.Show(owner, "No new bookmarks or folders were found." +
                    (imported.Skipped > 0 ? $"\n{imported.Skipped:N0} unsupported addresses were skipped." : string.Empty),
                    "Import bookmarks", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (CorionMessageBox.Show(owner, summary, "Import bookmarks", MessageBoxButton.YesNo, MessageBoxImage.Question,
                MessageBoxResult.No) != MessageBoxResult.Yes) return;
            if (SaveBookmarksAndFolders(next, folders))
                CorionMessageBox.Show(owner, $"Imported {added:N0} bookmarks and {addedFolders:N0} folders.",
                    "Import bookmarks", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or DecoderFallbackException)
        {
            CorionMessageBox.Show(owner, "The bookmarks could not be imported. " + error.Message,
                "Import bookmarks", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    internal void ExportBookmarks()
    {
        if (closed || clearingBrowsingData) return;
        CloseAllPopups();
        var owner = bookmarkManager ?? (Window)this;
        var dialog = new SaveFileDialog
        {
            Title = "Export bookmarks", Filter = "Bookmark HTML (*.html)|*.html", FileName = "Corion-bookmarks.html",
            DefaultExt = ".html", AddExtension = true, OverwritePrompt = true
        };
        if (dialog.ShowDialog(owner) != true) return;
        string? temporary = null;
        try
        {
            var html = BookmarkHtml.Export(bookmarks, GetBookmarkFolders(), out var skipped);
            var destination = Path.GetFullPath(dialog.FileName);
            temporary = Path.Combine(Path.GetDirectoryName(destination)!, ".corion-bookmarks-" + Guid.NewGuid().ToString("N") + ".tmp");
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                var bytes = new UTF8Encoding(false).GetBytes(html);
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, destination, overwrite: true);
            CorionMessageBox.Show(owner, "Bookmarks exported." + (skipped > 0 ?
                $"\n{skipped:N0} unsupported addresses were omitted." : string.Empty),
                "Export bookmarks", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            CorionMessageBox.Show(owner, "The bookmarks could not be exported. " + error.Message,
                "Export bookmarks", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            if (temporary is not null)
                try { File.Delete(temporary); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }
}
