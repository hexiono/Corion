using System.Text.Json;
using Corion.Shell;

var root = Path.Combine(Path.GetTempPath(), "Corion-workspaces-tests-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
var passed = 0;
void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
void Reject(Action action, string message)
{
    try { action(); } catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return; }
    throw new Exception(message);
}
SavedWorkspace Sample(string name = "Research") => new(Guid.NewGuid().ToString("N"), name, DateTimeOffset.UtcNow,
    [new("https://example.com/a", "First", true), new("https://example.net/b", "Second", false, true),
     new("https://example.org/c", "Third", GroupKey: "group-a", GroupName: "Reading", GroupCollapsed: true),
     new("https://example.org/d", "Fourth", GroupKey: "group-a", GroupName: "Reading", GroupCollapsed: true)],
     ActiveIndex: 1, SplitLeft: 0, SplitRight: 1, SplitRatio: .35, VerticalSidebarOpen: true);
void Test(string name, Action action) { action(); passed++; Console.WriteLine("PASS " + name); }
try
{
    Test("durable arrangement roundtrip, rename and delete", () =>
    {
        var path = Path.Combine(root, "roundtrip.json"); var store = new WorkspaceStore(path); var value = Sample();
        Check(store.List().Count == 0, "New library should be empty"); store.Save(value);
        var loaded = new WorkspaceStore(path).List().Single();
        Check(loaded.Name == value.Name && loaded.Tabs.SequenceEqual(value.Tabs), "Tab metadata lost");
        Check(loaded.ActiveIndex == 1 && loaded.SplitLeft == 0 && loaded.SplitRight == 1 && loaded.SplitRatio == .35 && loaded.VerticalSidebarOpen, "Arrangement lost");
        store.Rename(value.Id, "  Renamed  "); Check(store.List()[0].Name == "Renamed", "Rename failed");
        store.Delete(value.Id); Check(new WorkspaceStore(path).List().Count == 0, "Delete failed");
        Check(!Directory.GetFiles(root, "*.tmp").Any(), "Temporary file leaked");
    });
    Test("reject credential, auth, local and oversized URLs", () =>
    {
        foreach (var url in new[] { "http://localhost/admin", "http://192.168.1.1/", "https://service.internal/", "https://user:pass@example.com/", "https://example.com/login", "https://example.com/?access_token=x",
            "https://example.com/#password=x", "https://example.com/?%2574oken=x", "file:///C:/notes.txt", "corion://start", "about:blank", "javascript:alert(1)", "https://example.com/\n", "https://example.com/" + new string('x', 8192) })
            Check(!WorkspaceStore.TryNormalizeAddress(url, out _), "Unsafe URL accepted: " + url);
        Check(WorkspaceStore.TryNormalizeAddress("HTTPS://EXAMPLE.COM/read?q=book", out var normalized) && normalized.StartsWith("https://example.com/"), "Website rejected");
    });
    Test("validate bounded names, tabs and split indices", () =>
    {
        var value = Sample();
        Reject(() => WorkspaceStore.Validate(value with { Name = "\t" }), "Empty name accepted");
        Reject(() => WorkspaceStore.Validate(value with { Name = new string('x', 81) }), "Long name accepted");
        Reject(() => WorkspaceStore.Validate(value with { Tabs = [] }), "Empty tabs accepted");
        Reject(() => WorkspaceStore.Validate(value with { Tabs = Enumerable.Repeat(value.Tabs[0], 101).ToArray() }), "101 tabs accepted");
        Reject(() => WorkspaceStore.Validate(value with { ActiveIndex = 10 }), "Bad active index accepted");
        Reject(() => WorkspaceStore.Validate(value with { SplitRight = null }), "Partial split accepted");
        Reject(() => WorkspaceStore.Validate(value with { SplitRight = 0 }), "Duplicate split accepted");
        Reject(() => WorkspaceStore.Validate(value with { SplitRatio = double.NaN }), "NaN split accepted");
        Reject(() => WorkspaceStore.Validate(value with { SplitRatio = 2 }), "Unbounded split accepted");
    });
    Test("validate group consistency and titles", () =>
    {
        var value = Sample(); var tabs = value.Tabs.ToArray(); tabs[3] = tabs[3] with { GroupName = "Conflicting" };
        Reject(() => WorkspaceStore.Validate(value with { Tabs = tabs }), "Conflicting group accepted");
        tabs = value.Tabs.ToArray(); tabs[0] = tabs[0] with { Title = "Bad\nTitle" };
        Reject(() => WorkspaceStore.Validate(value with { Tabs = tabs }), "Control title accepted");
        tabs[0] = tabs[0] with { Title = "Safe", GroupKey = "a", GroupName = "Pinned group" };
        Reject(() => WorkspaceStore.Validate(value with { Tabs = tabs }), "Pinned group accepted");
    });
    Test("corrupt and oversized files are preserved on every mutation", () =>
    {
        foreach (var content in new[] { "{bad json", "null", "{\"schemaVersion\":2,\"workspaces\":[]}", new string('x', WorkspaceStore.MaximumBytes + 1) })
        {
            var path = Path.Combine(root, Guid.NewGuid().ToString("N") + ".json"); File.WriteAllText(path, content);
            var before = File.ReadAllBytes(path); var store = new WorkspaceStore(path);
            Reject(() => store.List(), "Invalid library accepted"); Reject(() => store.Save(Sample()), "Invalid library overwritten");
            Reject(() => store.Rename("missing", "Name"), "Invalid rename allowed"); Reject(() => store.Delete("missing"), "Invalid delete allowed");
            Check(File.ReadAllBytes(path).SequenceEqual(before), "Original damaged bytes changed");
        }
    });
    Test("malformed saved records reject entire document without data loss", () =>
    {
        var value = Sample();
        foreach (var items in new[] { new[] { value, value }, new[] { value with { Tabs = [new("https://example.com/?token=secret", "Unsafe")] } }, new[] { value with { SplitRight = 99 } } })
        {
            var path = Path.Combine(root, Guid.NewGuid().ToString("N") + ".json");
            var bytes = JsonSerializer.SerializeToUtf8Bytes(new { schemaVersion = 1, workspaces = items }, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
            File.WriteAllBytes(path, bytes); Reject(() => new WorkspaceStore(path).Save(Sample()), "Malformed records overwritten");
            Check(File.ReadAllBytes(path).SequenceEqual(bytes), "Malformed record bytes changed");
        }
    });
    Test("50 workspace limit and duplicate IDs", () =>
    {
        var store = new WorkspaceStore(Path.Combine(root, "limits.json")); var original = store.Save(Sample());
        Reject(() => store.Save(original), "Duplicate ID accepted");
        for (var i = 1; i < 50; i++) store.Save(Sample("Workspace " + i));
        Reject(() => store.Save(Sample()), "51 workspaces accepted"); Check(store.List().Count == 50, "Count damaged");
    });
    Test("multiple window stores serialize writes without dropping data", () =>
    {
        var path = Path.Combine(root, "concurrent.json");
        Parallel.For(0, 30, i => new WorkspaceStore(path).Save(Sample("Window " + i)));
        Check(new WorkspaceStore(path).List().Count == 30, "Concurrent save lost data");
    });
    Test("serialized size limit preserves the previous valid library", () =>
    {
        var path = Path.Combine(root, "write-limit.json"); var store = new WorkspaceStore(path);
        var hugeTab = new WorkspaceTab("https://example.com/" + new string('x', 7900), new string('t', 500));
        var huge = Sample() with { Tabs = Enumerable.Repeat(hugeTab, 100).ToArray() };
        var rejected = false;
        for (var i = 0; i < 10; i++)
        {
            var before = File.Exists(path) ? File.ReadAllBytes(path) : [];
            try { store.Save(huge with { Id = Guid.NewGuid().ToString("N") }); }
            catch (InvalidOperationException)
            {
                Check(File.ReadAllBytes(path).SequenceEqual(before), "Rejected write modified the valid library");
                rejected = true; break;
            }
        }
        Check(rejected && new FileInfo(path).Length <= WorkspaceStore.MaximumBytes, "Serialized cap was not enforced");
        Check(store.List().Count > 0, "Valid preceding saves were lost");
    });
    Console.WriteLine($"{passed} workspace storage tests passed.");
}
finally { Directory.Delete(root, recursive: true); }
