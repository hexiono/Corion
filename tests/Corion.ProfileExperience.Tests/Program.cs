using System.IO.Compression;
using System.Text;
using Corion.Shell;

var root = Path.Combine(Path.GetTempPath(), "corion-backup-test-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
var source = Path.Combine(root, "source"); Directory.CreateDirectory(source);
File.WriteAllText(Path.Combine(source, "bookmarks.json"), "[{\"Title\":\"Example\",\"Address\":\"https://example.org/\"}]");
File.WriteAllText(Path.Combine(source, "cookies"), "private-cookie");
var archive = Path.Combine(root, "test.corionbackup");
int passed = 0;
void Check(bool value, string message) { if (!value) throw new Exception(message); passed++; }
void Reject(Action action, string name) { try { action(); } catch (Exception e) when (e is InvalidDataException or System.Text.Json.JsonException) { passed++; return; } throw new Exception("Accepted " + name); }
void Malicious(string name, string content, string manifest = "{\"schemaVersion\":1,\"files\":[\"bookmarks.json\"]}")
{
    using var file = File.Create(archive); using var zip = new ZipArchive(file, ZipArchiveMode.Create);
    using (var writer = new StreamWriter(zip.CreateEntry("manifest.json").Open())) writer.Write(manifest);
    using (var writer = new StreamWriter(zip.CreateEntry(name).Open())) writer.Write(content);
}
try
{
    ProfileBackupArchive.Export(source, archive, ["bookmarks"]);
    var recovered = ProfileBackupArchive.Restore(archive, Path.Combine(root, "recovery"));
    Check(File.ReadAllText(Path.Combine(recovered, "bookmarks.json")) == "[{\"Title\":\"Example\",\"Address\":\"https://example.org/\"}]", "roundtrip");
    Check(!File.Exists(Path.Combine(recovered, "cookies")), "cookies excluded");
    Reject(() => ProfileBackupArchive.Export(source, Path.Combine(source, "bookmarks.json"), ["bookmarks"]), "export over active profile");
    Check(File.ReadAllText(Path.Combine(source, "cookies")) == "private-cookie", "original preserved");
    BackupFixtures.WriteAll(source);
    ProfileBackupArchive.Export(source, archive, ["bookmarks", "workspaces", "reading", "notes"]);
    var full = ProfileBackupArchive.Restore(archive, Path.Combine(root, "full-recovery"));
    foreach (var file in new[] { "bookmarks.json", "bookmark-folders.json", "workspaces.json", "reading-library.json", "page-annotations.json" })
        Check(File.ReadAllText(Path.Combine(full, file)) == File.ReadAllText(Path.Combine(source, file)), "all-category roundtrip " + file);
    Check(new ReadingLibraryStore(Path.Combine(full, "reading-library.json")).List().Single().Title == "Saved article", "production reading reader accepts recovery");
    Check(new WorkspaceStore(Path.Combine(full, "workspaces.json")).List().Single().Name == "School", "production workspace reader accepts recovery");
    using (var noteDocument = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(Path.Combine(full, "page-annotations.json"))))
    {
        var options = new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase };
        var note = System.Text.Json.JsonSerializer.Deserialize<PageAnnotation>(noteDocument.RootElement.GetProperty("annotations")[0].GetRawText(), options);
        Check(PageAnnotationStore.Validate(note).Note == "Remember this", "production note validator accepts recovery");
    }
    ProfileBackupArchive.Export(source, archive, ["reading"]);
    var readingOnly = ProfileBackupArchive.Restore(archive, Path.Combine(root, "selected-recovery"));
    Check(Directory.GetFiles(readingOnly).Select(Path.GetFileName).SequenceEqual(new[] { "reading-library.json" }), "only selected category exported");
    var readingFile = Path.Combine(source, "reading-library.json");
    File.WriteAllText(readingFile, File.ReadAllText(readingFile).Replace("paragraph", "script"));
    Reject(() => ProfileBackupArchive.Export(source, archive, ["reading"]), "unreadable reading block type");
    BackupFixtures.WriteAll(source);
    using (var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(readingFile)))
    {
        var first = doc.RootElement.GetProperty("items")[0].GetRawText();
        var second = first.Replace("22222222222222222222222222222222", "55555555555555555555555555555555");
        File.WriteAllText(readingFile, "{\"schemaVersion\":1,\"items\":[" + first + "," + second + "]}");
    }
    Reject(() => ProfileBackupArchive.Export(source, archive, ["reading"]), "duplicate reading source");
    BackupFixtures.WriteAll(source);
    var notesFile = Path.Combine(source, "page-annotations.json");
    File.WriteAllText(notesFile, File.ReadAllText(notesFile).Replace("\"author\":null", "\"author\":\"unsupported metadata\""));
    Reject(() => ProfileBackupArchive.Export(source, archive, ["notes"]), "unsupported note metadata");
    BackupFixtures.WriteAll(source);
    Reject(() => ProfileBackupArchive.Export(source, archive, ["cookies"]), "unknown export category");
    Malicious("bookmarks.json", "[]", "{\"schemaVersion\":1,\"files\":[\"workspaces.json\"]}"); Reject(() => ProfileBackupArchive.Restore(archive, root), "manifest mismatch");
    Malicious("bookmarks.json", "[{\"Title\":\"one\",\"Title\":\"two\",\"Address\":\"https://example.org/\"}]"); Reject(() => ProfileBackupArchive.Restore(archive, root), "duplicate properties");
    Malicious("bookmarks.json", "[{\"Title\":\"x\",\"Address\":\"https://user:password@example.org/\"}]"); Reject(() => ProfileBackupArchive.Restore(archive, root), "URL credentials");
    Malicious("bookmarks.json", "[]", "{\"schemaVersion\":1,\"files\":[\"bookmarks.json\"]}");
    using (var file = File.Open(archive, FileMode.Open)) using (var zip = new ZipArchive(file, ZipArchiveMode.Update)) { using var writer = new StreamWriter(zip.CreateEntry("cookies").Open()); writer.Write("secret"); }
    Reject(() => ProfileBackupArchive.Restore(archive, root), "unknown credentials file");
    Malicious("bookmarks.json", "[" + new string(' ', 4 * 1024 * 1024) + "]"); Reject(() => ProfileBackupArchive.Restore(archive, root), "compression ratio");
    Malicious("../bookmarks.json", "[]"); Reject(() => ProfileBackupArchive.Restore(archive, root), "traversal");
    Malicious("bookmarks.json", "broken"); Reject(() => ProfileBackupArchive.Restore(archive, root), "corrupt JSON");
    Malicious("bookmarks.json", "[{}]"); Reject(() => ProfileBackupArchive.Restore(archive, root), "invalid bookmark schema");
    Malicious("bookmarks.json", "[]", "{\"schemaVersion\":99,\"files\":[\"bookmarks.json\"]}"); Reject(() => ProfileBackupArchive.Restore(archive, root), "unknown manifest version");
    Malicious("bookmarks.json", "[]", "{\"schemaVersion\":1,\"files\":[\"bookmarks.json\"],\"extra\":true}"); Reject(() => ProfileBackupArchive.Restore(archive, root), "unknown manifest field");
    Malicious("bookmarks.json", "[" + new string(' ', 5 * 1024 * 1024) + "]"); Reject(() => ProfileBackupArchive.Restore(archive, root), "expanded limit");
    Malicious("bookmarks.json", "[{\"Title\":\"x\",\"Address\":\"javascript:alert(1)\"}]"); Reject(() => ProfileBackupArchive.Restore(archive, root), "unsafe URL");
    Malicious("bookmarks.json", "[]", "{\"schemaVersion\":1,\"files\":[\"bookmarks.json\",\"bookmarks.json\"]}"); Reject(() => ProfileBackupArchive.Restore(archive, root), "duplicate manifest files");
    File.WriteAllText(archive, "not a zip"); Reject(() => ProfileBackupArchive.Restore(archive, root), "corrupt zip");
    Check(!Directory.GetDirectories(root).Any(p => Path.GetFileName(p).StartsWith("restored-")), "invalid archives do not create restore folders");
    Check(BrowserSetupState.ShouldOffer(Path.Combine(root, "brand-new")), "new profile offered setup");
    Check(!BrowserSetupState.ShouldOffer(source), "existing profile not prompted");
    var fresh = Path.Combine(root, "empty"); Directory.CreateDirectory(fresh);
    Check(BrowserSetupState.ShouldOffer(fresh), "empty profile offered setup");
    BrowserSetupState.Complete(fresh, true);
    Check(!BrowserSetupState.ShouldOffer(fresh), "skip marker persists");
    Check(File.ReadAllText(Path.Combine(source, "cookies")) == "private-cookie", "setup leaves active content intact");
    var bootstrap = Path.Combine(root, "fresh-bootstrap");
    BrowserSetupState.PreserveEligibility(bootstrap);
    File.WriteAllText(Path.Combine(bootstrap, "crash.log"), "taskbar bootstrap");
    Check(BrowserSetupState.ShouldOffer(bootstrap), "taskbar bootstrap preserves first-run setup eligibility");
    BrowserSetupState.Complete(bootstrap, false);
    Check(!BrowserSetupState.ShouldOffer(bootstrap), "finished setup overrides pending eligibility");
    BrowserSetupState.PreserveEligibility(source);
    Check(!File.Exists(Path.Combine(source, BrowserSetupState.PendingName)), "existing profile does not acquire a setup pending marker");
    Console.WriteLine($"PASS {passed} profile backup/setup checks");
}
finally { Directory.Delete(root, true); }





