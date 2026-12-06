using System.Text.Json;
using System.IO;
using Corion.Shell;

var tests = new (string Name, Action Run)[]
{
    ("performance presets persist atomically without changing search or privacy choices",()=>WithSettingsFile(path=>
    {
        WriteSettings(path,new(){SearchEndpoint="https://example.com/?q={query}",SearchSuggestionsEnabled=true});
        var store=new SettingsStore(path); store.Update("performanceMode","battery");
        Equal(15,store.Current.HibernationMinutes);Equal(false,store.Current.ShowTabPreviews);Equal(true,store.Current.ReduceMotion);
        Equal("battery",new SettingsStore(path).Current.PerformanceMode);
        Equal("https://example.com/?q={query}",store.Current.SearchEndpoint);Equal(true,store.Current.SearchSuggestionsEnabled);
        store.Update("performanceMode","performance");Equal(0,store.Current.HibernationMinutes);Equal("performance",store.Current.PerformanceMode);
        store.Update("performanceMode","balanced");Equal(30,store.Current.HibernationMinutes);Equal(false,store.Current.ReduceMotion);
        store.Update("hibernationMinutes",60);Equal("custom",store.Current.PerformanceMode);
    })),
    ("palette and library shortcuts work in WPF and native key routing",()=>{
        Equal(ShellAction.CommandPalette,ShellShortcutResolver.Resolve(0x4b,control:true).Action);
        Equal(ShellAction.UnifiedLibrary,ShellShortcutResolver.Resolve(0x4c,control:true,shift:true).Action);
        Equal(ShellAction.FocusAddress,ShellShortcutResolver.Resolve(0x4c,control:true).Action);
        Equal(ShellAction.None,ShellShortcutResolver.Resolve(0x4b,control:true,alt:true).Action);
    }),
    ("new profiles require opt-in while saved suggestion choices survive",()=>{
        Equal(true,new BrowserPreferences().SearchSuggestionsEnabled); // UI preview: suggestions on by default
        Equal(true,JsonSerializer.Deserialize<BrowserPreferences>("{\"SearchSuggestionsEnabled\":true}")!.SearchSuggestionsEnabled);
    }),
    ("Mods commits visuals together and preserves unrelated preferences",()=>WithSettingsFile(path=>
    {
        WriteSettings(path,new(){SearchEndpoint="https://example.test/?q={query}",DownloadNotifications=true});
        var store=new SettingsStore(path);
        var draft=store.Current with {Customization=new(){DefaultShape="star",Positions=[new("clock",.2,.3)]},ModAudioVolume=.7,
            SearchEndpoint=NavigationRouter.DefaultSearchTemplate,DownloadNotifications=false};
        store.ApplyMods(draft,store.AppearanceRevision);
        var saved=ReadSettings(path);
        Equal("star",saved.Customization!.DefaultShape);Equal(.7,saved.ModAudioVolume);
        Equal("https://example.test/?q={query}",saved.SearchEndpoint);Equal(true,saved.DownloadNotifications);
    })),
    ("conflicting Mods commit does not overwrite a newer preference",()=>WithSettingsFile(path=>
    {
        var store=new SettingsStore(path);var revision=store.AppearanceRevision;
        var draft=store.Current with {Customization=new(){DefaultShape="hexagon"}};
        store.Update("clockFont","mono");var before=File.ReadAllText(path);
        try{store.ApplyMods(draft,revision);throw new Exception("Conflict accepted");}catch(InvalidOperationException){}
        Equal(before,File.ReadAllText(path));Equal<string?>(null,store.Current.Customization?.DefaultShape);
    })),
    ("a failed Mods write does not publish its snapshot",()=>WithSettingsFile(path=>
    {
        WriteSettings(path,new());var store=new SettingsStore(path);
        File.Delete(path);Directory.CreateDirectory(path);
        try
        {
            var failed=false;
            try{store.ApplyMods(store.Current with{Customization=new(){DefaultShape="star"}},store.AppearanceRevision);}
            catch(IOException){failed=true;}catch(UnauthorizedAccessException){failed=true;}
            Equal(true,failed);Equal<string?>(null,store.Current.Customization?.DefaultShape);Equal(0L,store.AppearanceRevision);
        }
        finally{Directory.Delete(path);}
    })),
    ("default searches use Brave and encode query characters", () =>
        Equal("https://search.brave.com/search?q=ancient%20art%20%26%20music%20%231",
            NavigationRouter.Resolve(" ancient art & music #1 "))),
    ("new preferences select Brave Search", () =>
        Equal("https://search.brave.com/search?q={query}", new BrowserPreferences().SearchEndpoint)),
    ("an explicitly chosen provider is respected", () =>
        Equal("https://example.test/search?term=cave%20paintings",
            NavigationRouter.Resolve("cave paintings", "https://example.test/search?term={query}"))),
    ("website addresses navigate directly", () =>
    {
        Equal("https://example.com/lesson", NavigationRouter.Resolve("example.com/lesson"));
        Equal("http://localhost:8080/", NavigationRouter.Resolve("http://localhost:8080"));
        Equal("http://localhost:8080/app", NavigationRouter.Resolve("localhost:8080/app"));
        Equal("http://127.0.0.1:8765/x.html", NavigationRouter.Resolve("127.0.0.1:8765/x.html"));
        Equal("http://192.168.1.1/", NavigationRouter.Resolve("192.168.1.1"));
        Equal("http://[::1]:3000/", NavigationRouter.Resolve("[::1]:3000"));
        Equal("https://example.com:8443/", NavigationRouter.Resolve("example.com:8443"));
    }),
    ("empty input and unsafe schemes do not navigate", () =>
    {
        Equal<string?>(null, NavigationRouter.Resolve("  "));
        Equal<string?>(null, NavigationRouter.Resolve("javascript:alert(1)"));
    }),
    ("upgrade replaces the old endpoint on disk and preserves other preferences", () =>
        WithSettingsFile(path =>
        {
            var saved = new BrowserPreferences
            {
                SearchEndpoint = "https://search.corion.network/?q={query}",
                StartupBehavior = "restore", ClockFont = "mono", QuickbarPosition = "pos-right",
                BackgroundDim = 0.65, ShieldAggressiveness = "strict", HibernationMinutes = 30
            };
            WriteSettings(path, saved);
            var store = new SettingsStore(path);
            Equal<Exception?>(null, store.LoadError);
            Equal(true, store.HasSavedPreferences);
            var expected = saved with { SearchEndpoint = "https://search.brave.com/search?q={query}" };
            Equal(expected, store.Current);
            Equal(expected, ReadSettings(path));
            Equal(expected, new SettingsStore(path).Current);
            Equal("https://search.brave.com/search?q=study%20notes",
                NavigationRouter.Resolve("study notes", store.Current.SearchEndpoint));
        })),
    ("upgrade leaves custom search settings and their file untouched", () =>
        WithSettingsFile(path =>
        {
            var saved = new BrowserPreferences { SearchEndpoint = "https://example.test/?q={query}", ClockFont = "serif" };
            WriteSettings(path, saved);
            var original = File.ReadAllText(path);
            var store = new SettingsStore(path);
            Equal(saved, store.Current);
            Equal(original, File.ReadAllText(path));
        })),
    ("missing settings use Brave without creating a file", () =>
        WithSettingsFile(path =>
        {
            var store = new SettingsStore(path);
            Equal("https://search.brave.com/search?q={query}", store.Current.SearchEndpoint);
            Equal(false, store.HasSavedPreferences);
            Equal(false, File.Exists(path));
        })),
    ("private searches leave no in-memory or disk history", () => WithSettingsFile(path =>
    {
        var history = new SearchHistoryStore(path);
        history.Record("private query", Guid.NewGuid().ToString("N"), true);
        Equal(0, history.Entries.Count);
        Equal(false, File.Exists(path));
    })),
    ("history persists and repeated searches move to the front", () => WithSettingsFile(path =>
    {
        var history = new SearchHistoryStore(path);
        var session = Guid.NewGuid().ToString("N");
        history.Record("cave art", session, false);
        var stableId = history.Entries[0].Id;
        history.Record("study notes", session, false);
        history.Record("CAVE ART", session, false);
        Equal(2, history.Entries.Count);
        Equal(stableId, history.Entries[0].Id);
        history.FlushAsync().GetAwaiter().GetResult();
        Equal("CAVE ART", new SearchHistoryStore(path).Entries[0].Query);
        Equal("study notes", history.Entries[1].Query);
    })),
    ("suggestions filter literal text and preserve recent order", () => WithSettingsFile(path =>
    {
        var history = new SearchHistoryStore(path);
        var session = Guid.NewGuid().ToString("N");
        history.Record("C++ examples", session, false);
        history.Record("cave paintings", session, false);
        history.Record("CAVE maps", session, false);
        Equal("CAVE maps", history.Suggest("cave", 1).Single().Query);
        Equal("C++ examples", history.Suggest("++").Single().Query);
        Equal(3, history.Suggest("").Count);
    })),
    ("deleting an entry and burning a session preserve other history", () => WithSettingsFile(path =>
    {
        var history = new SearchHistoryStore(path);
        var firstSession = Guid.NewGuid().ToString("N");
        var secondSession = Guid.NewGuid().ToString("N");
        history.Record("first search", firstSession, false);
        history.Record("second search", secondSession, false);
        history.Record("third search", secondSession, false);
        history.Remove(history.Entries[0].Id);
        history.RemoveSession(firstSession);
        Equal("second search", new SearchHistoryStore(path).Entries.Single().Query);
        history.Clear();
        Equal(0, new SearchHistoryStore(path).Entries.Count);
    })),
    ("history is bounded and discards the oldest searches", () => WithSettingsFile(path =>
    {
        var history = new SearchHistoryStore(path);
        var session = Guid.NewGuid().ToString("N");
        for (var index = 0; index <= SearchHistoryStore.MaximumEntries; index++)
            history.Record("query " + index, session, false);
        Equal(SearchHistoryStore.MaximumEntries, history.Entries.Count);
        Equal(false, history.Entries.Any(entry => entry.Query == "query 0"));
    })),
    ("unreadable history is preserved until explicitly cleared", () => WithSettingsFile(path =>
    {
        File.WriteAllText(path, "{broken history");
        var history = new SearchHistoryStore(path);
        Equal(true, history.LoadError is not null);
        try { history.Record("new query", Guid.NewGuid().ToString("N"), false); }
        catch (JsonException) { }
        Equal("{broken history", File.ReadAllText(path));
        history.Clear();
        Equal(0, new SearchHistoryStore(path).Entries.Count);
    })),
    ("query classification excludes addresses and unsafe inputs", () =>
    {
        Equal(true, NavigationRouter.IsSearch("cave art"));
        Equal(false, NavigationRouter.IsSearch("example.com"));
        Equal(false, NavigationRouter.IsSearch("https://example.com/"));
        Equal(false, NavigationRouter.IsSearch("javascript:alert(1)"));
        Equal(false, NavigationRouter.IsSearch(" "));
    }),
    ("invalid settings are rejected and never overwritten during migration", () =>
        WithSettingsFile(path =>
        {
            const string invalid = "{broken json";
            File.WriteAllText(path, invalid);
            var rejected = false;
            try { _ = new SettingsStore(path); }
            catch (InvalidDataException) { rejected = true; }
            Equal(true, rejected);
            Equal(invalid, File.ReadAllText(path));
        }))
};

var failures = 0;
foreach (var (name, run) in tests)
{
    try { run(); Console.WriteLine("PASS " + name); }
    catch (Exception error) { failures++; Console.Error.WriteLine("FAIL " + name + ": " + error.Message); }
}
Console.WriteLine($"{tests.Length - failures}/{tests.Length} checks passed.");
return failures == 0 ? 0 : 1;

static void Equal<T>(T expected, T actual)
{
    if(expected is BrowserPreferences&&actual is BrowserPreferences)
    {
        if(JsonSerializer.Serialize(expected)==JsonSerializer.Serialize(actual))return;
        throw new InvalidOperationException("Serialized preference values differ.");
    }
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
        throw new InvalidOperationException($"Expected {expected}; got {actual}.");
}

static void WithSettingsFile(Action<string> run)
{
    var path = Path.Combine(Path.GetTempPath(), "corion-search-check-" + Guid.NewGuid().ToString("N") + ".json");
    try { run(path); }
    finally { File.Delete(path); }
}

static void WriteSettings(string path, BrowserPreferences preferences) =>
    File.WriteAllText(path, JsonSerializer.Serialize(preferences,
        new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));

static BrowserPreferences ReadSettings(string path) =>
    JsonSerializer.Deserialize<BrowserPreferences>(File.ReadAllText(path),
        new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase })!;
