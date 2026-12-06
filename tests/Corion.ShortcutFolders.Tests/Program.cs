using System.Text;
using System.IO;
using System.Text.Json;
using Corion.Shell;

var tests = new (string Name, Action Run)[]
{
    ("v1 migrates in memory and preserves the original before its first durable save", () => InProfile(() => {
        var original = Encoding.UTF8.GetBytes("{\"schemaVersion\":1,\"revision\":7,\"links\":[{\"id\":\"kept-link\",\"name\":\"Saved site\",\"url\":\"https://example.com/path?q=kept\",\"deckId\":\"work\",\"appearance\":{\"kind\":\"icon\"}}],\"decks\":[{\"id\":\"work\",\"name\":\"Work\"}],\"selectedDeck\":\"work\"}");
        File.WriteAllBytes(ProfilePaths.FilePath("home-shortcuts.json"), original);
        var store = new HomeShortcutStore(); var migrated = store.Read()!;
        Check(migrated.SchemaVersion == 2, "v1 was not upgraded");
        Check(File.ReadAllBytes(ProfilePaths.FilePath("home-shortcuts.json")).SequenceEqual(original), "Read rewrote the original");
        Check(migrated.Revision == 7 && migrated.Links.Single().Id == "kept-link" && migrated.Links[0].Url == "https://example.com/path?q=kept" && migrated.Decks.Single().Id == "work", "migration changed saved data");
        store.Save(migrated, 7);
        Check(File.ReadAllBytes(ProfilePaths.FilePath("home-shortcuts.v1-backup.json")).SequenceEqual(original), "backup is not the original bytes");
        Check(new HomeShortcutStore().Read()!.Revision == 8, "save did not persist the revision");
    })),
    ("folder structure and pin survive an atomic save and reopen", () => InProfile(() => {
        var store = new HomeShortcutStore(); store.Migrate(null);
        var saved = store.Save(Document("\"folders\":[{\"id\":\"folder-a\",\"name\":\"Research\",\"deckId\":\"default\",\"showInSidebar\":true}],\"links\":[{\"id\":\"link-a\",\"name\":\"Example\",\"url\":\"https://example.com/\",\"folderId\":\"folder-a\"}]"), 1);
        var reopened = JsonSerializer.Serialize(new HomeShortcutStore().Read(), HomeShortcutStore.Json);
        Check(reopened.Contains("\"folderId\":\"folder-a\"") && reopened.Contains("\"showInSidebar\":true") && saved.Revision == 2, "folder structure was lost");
    })),
    ("failed migrated save keeps original bytes and cached revision for a lossless retry", () => InProfile(() => {
        var original = Encoding.UTF8.GetBytes("{\"schemaVersion\":1,\"revision\":7}"); File.WriteAllBytes(ProfilePaths.FilePath("home-shortcuts.json"), original);
        var store = new HomeShortcutStore(); var document = store.Read()!;
        using (var locked = new FileStream(ProfilePaths.FilePath("home-shortcuts.json"), FileMode.Open, FileAccess.Read, FileShare.Read)) Reject(() => store.Save(document, 7));
        Check(File.ReadAllBytes(ProfilePaths.FilePath("home-shortcuts.json")).SequenceEqual(original) && store.Read()!.Revision == 7, "failed migration changed original or cache");
        Check(File.ReadAllBytes(ProfilePaths.FilePath("home-shortcuts.v1-backup.json")).SequenceEqual(original), "failed save lost recovery copy");
        Check(store.Save(document, 7).Revision == 8, "lossless retry failed");
    })),
    ("an earlier migration recovery copy is retained when a different v1 original is restored", () => InProfile(() => {
        var previous = Encoding.UTF8.GetBytes("previous recovery data"); File.WriteAllBytes(ProfilePaths.FilePath("home-shortcuts.v1-backup.json"), previous);
        var original = Encoding.UTF8.GetBytes("{\"schemaVersion\":1,\"revision\":3}"); File.WriteAllBytes(ProfilePaths.FilePath("home-shortcuts.json"), original);
        var store = new HomeShortcutStore(); store.Save(store.Read()!, 3);
        Check(File.ReadAllBytes(ProfilePaths.FilePath("home-shortcuts.v1-backup.json")).SequenceEqual(previous), "previous recovery copy was replaced");
        Check(Directory.GetFiles(ProfilePaths.DirectoryName, "home-shortcuts.v1-backup-*.json").Single() is { } backup && File.ReadAllBytes(backup).SequenceEqual(original), "restored original lacks a recovery copy");
    })),
    ("missing folder references and cross-deck membership preserve the saved document", () => InProfile(() => {
        var store = new HomeShortcutStore(); store.Migrate(null); var before = File.ReadAllBytes(ProfilePaths.FilePath("home-shortcuts.json"));
        Reject(() => store.Save(Document("\"links\":[{\"id\":\"link-a\",\"name\":\"Example\",\"url\":\"https://example.com/\",\"folderId\":\"missing\"}]"), 1));
        Reject(() => store.Save(Document("\"decks\":[{\"id\":\"default\",\"name\":\"Quick links\"},{\"id\":\"work\",\"name\":\"Work\"}],\"folders\":[{\"id\":\"folder-a\",\"name\":\"Research\",\"deckId\":\"work\"}],\"links\":[{\"id\":\"link-a\",\"name\":\"Example\",\"url\":\"https://example.com/\",\"folderId\":\"folder-a\"}]"), 1));
        Check(File.ReadAllBytes(ProfilePaths.FilePath("home-shortcuts.json")).SequenceEqual(before), "invalid save changed the file");
    })),
    ("colliding IDs, invalid folder names and limits are rejected", () => InProfile(() => {
        var store = new HomeShortcutStore(); store.Migrate(null);
        Reject(() => store.Save(Document("\"folders\":[{\"id\":\"same\",\"name\":\"Folder\"}],\"links\":[{\"id\":\"same\",\"name\":\"Example\",\"url\":\"https://example.com/\"}]"), 1));
        Reject(() => store.Save(Document("\"folders\":[{\"id\":\"folder\",\"name\":\" \"}]"), 1));
        Reject(() => store.Save(Document("\"folders\":[{\"id\":\"folder\",\"name\":\"Folder\"},{\"id\":\"folder\",\"name\":\"Other\"}]"), 1));
        Reject(() => store.Save(Document("\"folders\":[{\"id\":\"folder\",\"name\":\"Folder\",\"deckId\":\"missing\"}]"), 1));
        Reject(() => store.Save(Document("\"folders\":null"), 1));
        var folders = string.Join(',', Enumerable.Range(0, 13).Select(i => "{\"id\":\"folder-" + i + "\",\"name\":\"Folder\"}"));
        Reject(() => store.Save(Document("\"folders\":[" + folders + "]"), 1));
        var links = string.Join(',', Enumerable.Range(0, 29).Select(i => "{\"id\":\"link-" + i + "\",\"name\":\"Example\",\"url\":\"https://example.com/\"}"));
        Reject(() => store.Save(Document("\"links\":[" + links + "]"), 1));
        Reject(() => store.Save(Document("\"links\":[{\"id\":\"link\",\"name\":\"Example\",\"url\":\"javascript:alert(1)\"}]"), 1));
    })),
    ("stale revisions retain the newest document", () => InProfile(() => {
        var store = new HomeShortcutStore(); var original = store.Migrate(null); store.Save(original, 1);
        var before = File.ReadAllBytes(ProfilePaths.FilePath("home-shortcuts.json"));
        Reject(() => store.Save(original, 1)); Check(File.ReadAllBytes(ProfilePaths.FilePath("home-shortcuts.json")).SequenceEqual(before), "stale save changed the file");
    })),
    ("folder artwork and hidden child references are counted and validated", () => InProfile(() => {
        var store = new HomeShortcutStore(); var baseline = store.Migrate(null); var id = new string('a', 64);
        store.AssetResolver = assetId => assetId == id ? new(id, "image", 100, 100, 0, 500, "cover.png") : null;
        var appearance = new ShortcutAppearance { Kind = "image", AssetId = id };
        var document = baseline with { Folders = [new() { Id = "folder", Name = "Folder", Appearance = appearance }], Links = [new() { Id = "child", Name = "Child", Url = "https://example.com/", FolderId = "folder", Appearance = appearance }] };
        store.Save(document, baseline.Revision); Check(store.UseCount(id) == 2 && store.IsReferenced(id), "folder or child artwork was not retained");
        Reject(() => store.Save(document with { Folders = [document.Folders[0] with { Appearance = appearance with { AssetId = new string('b', 64) } }] }, 2));
        Reject(() => store.Save(document with { Folders = [document.Folders[0] with { Appearance = appearance with { Zoom = double.NaN } }] }, 2));
    })),
    ("sidebar expansion is accessible and local, opens only clicked children and inherits privacy", SidebarChecks.Run),
    ("invalid v1 and oversized native files remain recoverable", () => InProfile(() => {
        var original = Encoding.UTF8.GetBytes("{\"schemaVersion\":1,\"links\":[{\"id\":\"broken\",\"name\":\"Broken\",\"url\":\"file:///C:/private\"}]}");
        File.WriteAllBytes(ProfilePaths.FilePath("home-shortcuts.json"), original);
        Reject(() => new HomeShortcutStore().Read()); Check(File.ReadAllBytes(ProfilePaths.FilePath("home-shortcuts.json")).SequenceEqual(original), "invalid migration rewrote input");
        File.WriteAllBytes(ProfilePaths.FilePath("home-shortcuts.json"), new byte[HomeShortcutStore.MaximumBytes + 1]);
        Reject(() => new HomeShortcutStore().Read()); Check(new FileInfo(ProfilePaths.FilePath("home-shortcuts.json")).Length == HomeShortcutStore.MaximumBytes + 1, "oversized file was lost");
    }))
};
var failures = 0;
foreach (var test in tests) { try { test.Run(); Console.WriteLine("PASS: " + test.Name); } catch (Exception error) { failures++; Console.WriteLine("FAIL: " + test.Name + " — " + error.Message); } }
Console.WriteLine($"{tests.Length - failures}/{tests.Length} shortcut folder checks passed."); return failures == 0 ? 0 : 1;
static HomeShortcutDocument Document(string fields) => JsonSerializer.Deserialize<HomeShortcutDocument>("{\"schemaVersion\":2,\"revision\":1," + fields + "}", HomeShortcutStore.Json)!;
static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
static void Reject(Action action) { try { action(); } catch (Exception error) when (error is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException) { return; } throw new Exception("Invalid operation was accepted"); }
static void InProfile(Action run) { var path = Path.Combine(Path.GetTempPath(), "Corion-folder-tests-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(path); ProfilePaths.DirectoryName = path; try { run(); } finally { Directory.Delete(path, true); } }
