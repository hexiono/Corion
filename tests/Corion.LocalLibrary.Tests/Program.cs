using Corion.Shell;
internal static class Program {
[STAThread] private static void Main() {


var now = DateTimeOffset.UtcNow;
LocalSearchItem Row(string id, string title, string source = "Bookmark", string detail = "", string body = "", int age = 0) =>
    new(id, title, source, detail, body, now.AddDays(-age));
void Check(bool condition, string description) { if (!condition) throw new Exception(description); Console.WriteLine("PASS " + description); }
Check(LocalLibrarySearch.Find([Row("1", "Biology"), Row("2", "Field notes", body: "Biology")], "biology")[0].Id == "1", "Title matches outrank body matches");
Check(LocalLibrarySearch.Find([Row("1", "Astronomy", body: "black holes")], "ASTRONOMY holes").Count == 1, "Terms match case independently across fields");
Check(LocalLibrarySearch.Find([Row("1", "Astronomy", body: "black holes")], "astronomy stars").Count == 0, "All query terms are required");
Check(LocalLibrarySearch.Find([Row("1", "Shared", "Research"), Row("2", "Shared")], "shared", "Bookmark").Single().Id == "2", "Source filters cannot leak other categories");
Check(LocalLibrarySearch.Find(Enumerable.Range(0, 200).Select(index => Row(index.ToString(), "Saved item")), "", limit: int.MaxValue).Count == 80, "Results have a hard upper bound");
Check(LocalLibrarySearch.Find([Row("1", "Old", age: 1), Row("2", "New")], " \t ")[0].Id == "2", "Empty query shows recent content first");
Check(LocalLibrarySearch.Find([Row("1", "notes")], "", limit: -1).Count == 0, "Negative limit safely returns no results");
Check(LocalLibrarySearch.Find([Row("1", "a")], string.Join(" ", Enumerable.Repeat("a", 16)) + " missing").Count == 0, "Long queries do not silently ignore trailing terms");
Check(LocalLibrarySearch.Find([Row("1", "Patterns", "Page note", body: "quoted passage"), Row("2", "Saved")], "passage").Single().Id == "1", "Quote and note contents are searchable");
Check(!Row("1", "Title\nsecond line", detail: new string('x', 8000)).DisplayTitle.Contains('\n') && Row("1", "Title", detail: new string('x', 8000)).DisplayDetail.Length <= 261, "Multiline and large note snippets stay compact");
var owner = new MainWindow();
new System.Windows.Interop.WindowInteropHelper(owner).EnsureHandle();
var palette = new CommandPaletteWindow(owner, "Command palette", "Search actions", () => true, _ => Task.CompletedTask);
Check(palette.FindName("CommandPaletteQuery") is System.Windows.Controls.TextBox, "Palette constructs native named search input");
palette.Close();
var closingPalette = new CommandPaletteWindow(owner, "Closing palette", "Search actions", () => true, _ => Task.CompletedTask);
new System.Windows.Interop.WindowInteropHelper(closingPalette).EnsureHandle();
var closingCalls = 0;
closingPalette.Closing += (_, _) => { closingCalls++; closingPalette.CloseForOwnerChange(); };
closingPalette.Close();
closingPalette.CloseForOwnerChange();
Check(closingCalls == 1 && closingPalette.Retired, "Owner-change close during native closing retires once without reentering Window.Close");
var library = new CommandPaletteWindow(owner, "Your library", "Search local content", () => true, _ => Task.CompletedTask, library: true);
Check(library.FindName("UnifiedLibraryResults") is System.Windows.Controls.ListBox, "Library constructs source filter and result template");
library.Close(); owner.Close();
Console.WriteLine("13 local library checks passed.");


} }
namespace Corion.Shell {
public class MainWindow : System.Windows.Window { internal void RestoreStudyToolFocus(System.Windows.IInputElement? opener) { } internal Uri? CorionLettersPicture() => null; }
internal static class CrashLog { internal static string? Write(string message, Exception? exception = null, string? details = null) { Console.Error.WriteLine(message + ": " + (exception?.Message ?? details)); return null; } }
}



