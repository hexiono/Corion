using Corion.Shell;

internal static class Program
{
    [STAThread]
    private static int Main()
    {
        _ = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
        var tests = new (string Name, Action Run)[]
        {
            ("address first YouTube choice opens the canonical website", () =>
            {
                var shell = new MainWindow();
                var rows = shell.AddressRows("youtube");
                shell.ClickAddress(rows[0]);
                Equal("https://www.youtube.com/", shell.LastNavigation);
                Equal(0, shell.SavedSearches.Count);
            }),
            ("address explicit query choice still searches YouTube", () =>
            {
                var shell = new MainWindow();
                var row = shell.AddressRows("youtube").Single(row => row.Id.StartsWith("search:", StringComparison.Ordinal));
                shell.ClickAddress(row);
                Equal("https://search.brave.com/search?q=youtube", shell.LastNavigation);
                Equal("youtube", shell.SavedSearches.Single());
            }),
            ("a website choice clears the preceding search attribution", () =>
            {
                var shell = new MainWindow(); var row = shell.AddressRows("youtube").First(row => row.IsWebsite);
                shell.PendingSearchIntent = "previous-search"; shell.ClickAddress(row);
                Equal<string?>(null, shell.PendingSearchIntent);
            }),
            ("address Enter accepts the typed site destination", () =>
            {
                var shell = new MainWindow();
                var row = shell.AddressRows("youtube").First(row => row.IsWebsite);
                Equal(true, shell.EnterAddress(row));
                Equal("https://www.youtube.com/", shell.LastNavigation);
                Equal(0, shell.SavedSearches.Count);
            }),
            ("address provider phrases remain searches", () =>
            {
                var shell = new MainWindow();
                var row = shell.AddressRows("youtube", new("youtube music"))
                    .Single(row => row.Query == "youtube music");
                shell.ClickAddress(row);
                Equal("https://search.brave.com/search?q=youtube%20music", shell.LastNavigation);
            }),
            ("address provider URL text remains an explicit search", () =>
            {
                var shell = new MainWindow();
                var row = shell.AddressRows("youtube", new("youtube.com"))
                    .Single(row => row.Query == "youtube.com");
                shell.ClickAddress(row);
                Equal("https://search.brave.com/search?q=youtube.com", shell.LastNavigation);
            }),
            ("homepage ranks canonical site above its explicit search", () =>
            {
                var shell = new MainWindow();
                var rows = shell.HomeRows("youtube");
                Equal("website", rows[0].Kind);
                shell.SubmitHome(rows[0].Id);
                Equal("https://www.youtube.com/", shell.LastNavigation);
                Equal(0, shell.SavedSearches.Count);
            }),
            ("homepage explicit query and provider phrases retain search intent", () =>
            {
                var shell = new MainWindow();
                shell.HomeRows("youtube");
                shell.SubmitHome("query");
                Equal("https://search.brave.com/search?q=youtube", shell.LastNavigation);
                var rows = shell.HomeRows("youtube", new("youtube music"));
                shell.SubmitHome(rows.Single(row => row.Text == "youtube music").Id);
                Equal("https://search.brave.com/search?q=youtube%20music", shell.LastNavigation);
            }),
            ("homepage URL-shaped provider choice still searches", () =>
            {
                var shell = new MainWindow();
                var rows = shell.HomeRows("youtube", new("youtube.com"));
                shell.SubmitHome(rows.Single(row => row.Text == "youtube.com").Id);
                Equal("https://search.brave.com/search?q=youtube.com", shell.LastNavigation);
            }),
            ("homepage stale selection identity is rejected", () =>
            {
                var shell = new MainWindow();
                shell.HomeRows("youtube");
                shell.SubmitHome("website-youtube.com", requestId: "stale");
                Equal<string?>(null, shell.LastNavigation);
            }),
            ("single-character site names and established aliases are direct choices", () =>
            {
                Equal("https://x.com/", WebsiteSuggestions.Match("x").Single().Address);
                Equal("https://www.youtube.com/", WebsiteSuggestions.Match("yt").First().Address);
                Equal("https://mail.google.com/", WebsiteSuggestions.Match("google mail").First().Address);
            }),
            ("exact site names rank above alias and host prefixes", () =>
            {
                Equal("Google", WebsiteSuggestions.Match("google").First().Name);
                Equal("Google Maps", WebsiteSuggestions.Match("google m").First().Name);
                Equal(0, WebsiteSuggestions.Match("youtube music").Count());
                Equal(0, WebsiteSuggestions.Match("y").Count());
            }),
            ("private address suggestions expose neither sites nor search history", () =>
            {
                var shell = new MainWindow();
                Equal(0, shell.AddressRows("youtube", isPrivate: true).Count);
            }),
            ("tab dropdown reuses the tab favicon without reading another cache", () =>
            {
                var shell = new MainWindow(); var image = new System.Windows.Media.DrawingImage();
                Equal<System.Windows.Media.ImageSource>(image, shell.SearchIcon(new BrowserTab { Favicon = image }));
                Equal<(string, bool, string?)?>(null, shell.IconCache.LastLookup);
            }),
            ("private dropdown fallback only reads its own scope and bundled icons", () =>
            {
                var shell = new MainWindow();
                var tab = new BrowserTab { Address = "https://www.youtube.com/", IsPrivate = true };
                Equal(SuggestionIcons.BundledWebsiteIcon(tab.Address), shell.SearchIcon(tab));
                Equal<(string, bool, string?)?>(("https://www.youtube.com/", true, "fixture"), shell.IconCache.LastLookup);
                var cached = new System.Windows.Media.DrawingImage(); shell.IconCache.CachedIcon = cached;
                Equal<System.Windows.Media.ImageSource>(cached, shell.SearchIcon(tab));
            }),
            ("bundled website icons decode locally", () =>
            {
                var icon = SuggestionIcons.BundledWebsiteIcon("https://www.youtube.com/");
                Equal(true, icon is System.Windows.Media.Imaging.BitmapSource { PixelWidth: > 0, PixelHeight: > 0 });
            })
        }.Concat(ChromeFixture.Tests()).ToArray();
        var failures = 0;
        foreach (var (name, run) in tests)
        {
            try { run(); Console.WriteLine("PASS " + name); }
            catch (Exception error) { failures++; Console.Error.WriteLine("FAIL " + name + ": " + error); }
        }
        Console.WriteLine($"{tests.Length - failures}/{tests.Length} navigation checks passed.");
        return failures == 0 ? 0 : 1;
    }

    private static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"Expected {expected}; got {actual}.");
    }
}
