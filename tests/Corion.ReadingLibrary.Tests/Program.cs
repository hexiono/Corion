using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Corion.Shell;

internal static class Program
{
    private static int checks;
    private static void Until(Func<bool> ready)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (!ready())
        {
            if (watch.Elapsed > TimeSpan.FromSeconds(10)) throw new TimeoutException("Reading library did not finish loading.");
            var frame = new System.Windows.Threading.DispatcherFrame();
            System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background,
                new Action(() => frame.Continue = false));
            System.Windows.Threading.Dispatcher.PushFrame(frame);
            Thread.Sleep(10);
        }
    }
    private static void Check(bool condition, string description) { checks++; if (!condition) throw new Exception(description); }
    private static void Reject(Action action, string description)
    {
        try { action(); } catch (Exception error) when (error is InvalidDataException or ArgumentException) { checks++; return; }
        throw new Exception(description);
    }
    [STAThread]
    private static int Main()
    {
        Directory.CreateDirectory(ProfilePaths.DataDirectory);
        try
        {
            var now = DateTimeOffset.Parse("2026-11-08T12:00:00Z");
            var path = ProfilePaths.FilePath("library.json"); var store = new ReadingLibraryStore(path);
            var changes = 0; store.Changed += () => changes++;
            var article = new ReaderArticle("https://www.wikipedia.org/article?part=one&two=2", "Article <script>alert(1)</script>", "A writer", "Example site",
                [new("heading", "A heading"), new("paragraph", "Readable offline text with café and Bosnian čćđšž. <img src='https://tracking.example/image'>")]);
            var item = store.Save(article, now);
            Check(item.Id.Length == 32 && new ReadingLibraryStore(path).List().Single().Title == article.Title, "Round trip persists text and metadata");
            Check(store.Search("CAFÉ").Single().Id == item.Id, "Case-insensitive body search");
            Check(store.Search("wikipedia").Count == 1 && store.Search("missing").Count == 0, "Source search and empty results");
            var revised = store.Save(article with { Title = "Updated article" }, now.AddMinutes(1));
            Check(revised.Id == item.Id && store.List().Count == 1 && revised.SavedUtc > item.SavedUtc, "Saving same URL updates one copy");
            Check(changes == 2, "Successful saves notify library subscribers");
            var copy = store.List().Single(); copy.Blocks[0] = new("heading", "Tampered");
            Check(store.List().Single().Blocks[0].Text == "A heading", "Returned arrays cannot mutate storage");
            Reject(() => store.Save(article with { Blocks = [new("html", "bad")] }, now), "Markup block must be rejected");
            Reject(() => store.Save(article with { SourceUrl = "file:///C:/secret.txt" }, now), "Local article must be rejected");
            Reject(() => store.Save(article with { Blocks = Enumerable.Repeat(new ReaderBlock("paragraph", new string('x', 20000)), 16).ToArray() }, now), "Article total must be bounded");
            Reject(() => store.Save(article with { Blocks = [new("paragraph", new string('x', 20001))] }, now), "Individual block must be bounded");
            foreach (var url in new[] { "http://127.0.0.1/x", "http://2130706433/x", "http://0x7f000001", "https://10.0.1.2", "http://172.31.1.1", "https://192.168.0.1", "http://169.254.169.254", "http://100.64.0.1", "http://[::1]", "http://[::ffff:192.168.1.1]", "http://[fc00::1]", "http://[fe80::1]", "http://localhost.", "https://service.internal", "https://my-printer.local", "http://router", "http://office.home.arpa", "https://name:secret@public.org", "javascript:alert(1)", "file:///C:/private" })
                Check(!TranslationRequest.IsPublicWebAddress(url), "Reject unsafe URL: " + url);
            foreach (var url in new[] { "https://www.wikipedia.org/a", "https://example.com/", "https://8.8.8.8/", "https://[2606:4700:4700::1111]/", "https://bücher.de/" })
                Check(TranslationRequest.IsPublicWebAddress(url), "Accept public URL: " + url);
            var translated = TranslationRequest.Create(article.SourceUrl, "bs", false);
            Check(translated.StartsWith("https://translate.google.com/", StringComparison.Ordinal) && translated.Contains("tl=bs") && translated.Contains(Uri.EscapeDataString(article.SourceUrl)), "Page URL and Bosnian destination escaped into provider UI");
            var selection = "Hello & čć? # <script>"; var selected = TranslationRequest.Create(selection, "en", true);
            Check(selected.Contains("text=" + Uri.EscapeDataString(selection)) && !selected.Contains("&u="), "Only selected text goes into text translation");
            Reject(() => TranslationRequest.Create("", "en", true), "Empty selection rejected");
            Reject(() => TranslationRequest.Create(new string('a', 4001), "en", true), "Oversized selection rejected");
            Reject(() => TranslationRequest.Create(article.SourceUrl, "bad&injected=1", false), "Language injection rejected");
            Reject(() => TranslationRequest.Create("http://localhost/", "en", false), "Internal translation rejected");
            var boundedPath = ProfilePaths.FilePath("bounded.json"); var bounded = new ReadingLibraryStore(boundedPath);
            for (var index = 0; index < ReadingLibraryStore.MaximumItems; index++) bounded.Save(article with { SourceUrl = "https://example.org/" + index }, now);
            var before = File.ReadAllBytes(boundedPath);
            Reject(() => bounded.Save(article with { SourceUrl = "https://example.org/overflow" }, now), "Item count bounded");
            Check(before.SequenceEqual(File.ReadAllBytes(boundedPath)), "Failed save preserves file");
            var totalPath = ProfilePaths.FilePath("total.json"); var total = new ReadingLibraryStore(totalPath);
            var large = article with { Blocks = Enumerable.Repeat(new ReaderBlock("paragraph", new string('漢', 20000)), 15).ToArray() };
            var stopped = false;
            for (var index = 0; index < 100; index++)
            {
                before = File.Exists(totalPath) ? File.ReadAllBytes(totalPath) : [];
                try { total.Save(large with { SourceUrl = "https://example.org/" + index }, now); }
                catch (InvalidDataException) { stopped = true; Check(before.SequenceEqual(File.ReadAllBytes(totalPath)), "Total byte limit preserves last valid file"); break; }
            }
            Check(stopped && new FileInfo(totalPath).Length <= ReadingLibraryStore.MaximumBytes, "UTF-8 serialized library size bounded");
            var corruptPath = ProfilePaths.FilePath("corrupt.json");
            foreach (var corrupt in new[] { "{bad", "{\"schemaVersion\":2,\"items\":[]}", "{\"schemaVersion\":1,\"items\":[null]}",
                JsonSerializer.Serialize(new { schemaVersion = 1, items = new[] { item with { Blocks = null! } } }, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }) })
            {
                File.WriteAllText(corruptPath, corrupt); var bad = new ReadingLibraryStore(corruptPath);
                Reject(() => bad.List(), "Corruption must be detected"); Reject(() => bad.Save(article, now), "Corrupt library cannot be overwritten");
                Check(File.ReadAllText(corruptPath) == corrupt, "Corrupt source preserved exactly");
            }
            store.Delete(item.Id); Check(new ReadingLibraryStore(path).List().Count == 0, "Deletion persists");
            Check(changes == 3, "Deletion notifies; rejected mutations do not");
            store.Save(article, now); store.Clear();
            Check(changes == 5 && new ReadingLibraryStore(path).List().Count == 0, "Clear persists and notifies");
            // Native UI construction/rendering exercises real controls without a browser or network.
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            var owner = new Window { Width = 200, Height = 100 }; owner.Show();
            store.Save(article, now);
            var library = new ReadingLibraryWindow(owner, store, _ => { }); library.Show(); library.UpdateLayout();
            Until(() => ((TextBox)library.FindName("ReadingLibraryText")).Text.Contains("<img src="));
            Check(((TextBox)library.FindName("ReadingLibraryText")).Text.Contains("<img src="), "Untrusted markup rendered literally as text");
            ((TextBox)library.FindName("ReadingLibrarySearch")).Text = "No match";
            Until(() => ((TextBlock)library.FindName("ReadingLibraryStatus")).Text.Contains("No articles match"));
            Check(((TextBlock)library.FindName("ReadingLibraryStatus")).Text.Contains("No articles match"), "Native search empty state");
            ((TextBox)library.FindName("ReadingLibrarySearch")).Text = "";
            Until(() => ((TextBox)library.FindName("ReadingLibraryText")).Text.Contains("<img src="));
            var screenshot = Path.Combine(Path.GetTempPath(), "Corion-ReadingLibrary-preview.png"); Capture(library, screenshot); library.Close();
            var consent = new TranslationConsentWindow(owner, selection, true, true); consent.Show(); consent.UpdateLayout();
            Check(consent.TargetLanguage is null, "Showing disclosure never authorizes transmission"); consent.Close();
            owner.Close(); app.Shutdown();
            Console.WriteLine($"{checks} reading and translation checks passed. Native screenshot: {screenshot}"); return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        finally { Directory.Delete(ProfilePaths.DataDirectory, true); }
    }
    private static void Capture(Window window, string path)
    {
        var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window); var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var output = File.Create(path); encoder.Save(output);
    }
}
namespace Corion.Shell
{
    internal class MainWindow : Window { internal void RestoreStudyToolFocus(System.Windows.IInputElement? opener) { } }
    internal static class ProfilePaths
    {
        internal static string DataDirectory { get; } = Path.Combine(Path.GetTempPath(), "Corion-Reading-Test-" + Guid.NewGuid().ToString("N"));
        internal static string FilePath(string name) => Path.Combine(DataDirectory, name);
        internal static void AssertNoLinks(string path) { }
    }
    internal static class CrashLog { internal static void Write(string message, string? details = null) { Console.Error.WriteLine(message + ": " + details); } }
}
