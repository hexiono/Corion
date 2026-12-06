using System.Collections;
using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using CefSharp;
using CefSharp.Wpf.HwndHost;
using Corion.Shell;

internal static class FinishingReleaseIntegration
{
    const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    static object Get(object value, string name) => value.GetType().GetProperty(name, All)?.GetValue(value) ?? value.GetType().GetField(name, All)!.GetValue(value)!;
    static object? Call(object value, string name, params object?[] arguments)
    {
        var method = value.GetType().GetMethods(All).First(item => item.Name == name && item.GetParameters().Length >= arguments.Length && item.GetParameters().Skip(arguments.Length).All(parameter => parameter.HasDefaultValue));
        return method.Invoke(value, method.GetParameters().Select((parameter, index) => index < arguments.Length ? arguments[index] : parameter.DefaultValue).ToArray());
    }
    static void Check(bool value, string message) { if (!value) throw new Exception(message); Console.WriteLine("PASS: " + message); }
    static async Task Wait(Func<bool> condition, string message)
    { var watch = Stopwatch.StartNew(); while (!condition()) { if (watch.Elapsed > TimeSpan.FromSeconds(15)) throw new TimeoutException(message); await Task.Delay(40); } }
    static Window? Owned(MainWindow owner, string name) => owner.OwnedWindows.Cast<Window>().FirstOrDefault(view => view.GetType().Name == name);
    static void Snapshot(Window view, string name)
    {
        view.UpdateLayout(); var image = new System.Windows.Media.Imaging.RenderTargetBitmap((int)view.ActualWidth, (int)view.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        image.Render(view); var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder(); encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(image));
        System.IO.Directory.CreateDirectory("obj/finishing-ui-checks"); using var output = System.IO.File.Create("obj/finishing-ui-checks/" + name + ".png"); encoder.Save(output);
    }

    internal static async Task Verify(MainWindow owner, ChromiumWebBrowser settingsBrowser)
    {
        // Only the existing fixture's temporary profile is used here.
        Call(owner, "OpenCommandPalette"); await Wait(() => Owned(owner, "CommandPaletteWindow") is not null, "command palette");
        var palette = Owned(owner, "CommandPaletteWindow")!;
        var query = (TextBox)palette.FindName("CommandPaletteQuery"); query.Text = "workspaces";
        var paletteResults = (ListBox)palette.FindName("CommandPaletteResults");
        await Wait(() => paletteResults.Items.Count == 1, "filtered palette");
        Check((string)Get(paletteResults.Items[0], "Id") == "workspaces", "real command palette searches its native action list");
        Snapshot(palette, "command-palette");
        await (Task)Call(palette, "RunSelectedAsync")!;
        await Wait(() => Owned(owner, "WorkspacesWindow") is not null, "workspace action from palette");
        Check(!palette.IsVisible, "command selection closes palette before opening its tool");
        var workspaces = Owned(owner, "WorkspacesWindow")!;
        await Wait(() => !(bool)Get(workspaces, "busy"), "workspace library loaded");
        Snapshot(workspaces, "workspaces"); workspaces.Close();
        await VerifyWorkspaceRestore(owner);
        await VerifyLargeBookmarkMenu(owner);

        var assembly = typeof(App).Assembly;
        var blockType = assembly.GetType("Corion.Shell.ReaderBlock")!;
        var blocks = Array.CreateInstance(blockType, 1);
        blocks.SetValue(Activator.CreateInstance(blockType, "paragraph", "Offline fixture passage with <script>literal markup</script>."), 0);
        var article = Activator.CreateInstance(assembly.GetType("Corion.Shell.ReaderArticle")!, "https://example.com/finishing", "Finishing fixture article", "Fixture", "Example", blocks)!;
        var reading = assembly.GetType("Corion.Shell.ReadingLibraryStore")!.GetProperty("Shared", All)!.GetValue(null)!;
        Call(reading, "Save", article, DateTimeOffset.UtcNow);
        Call(owner, "OpenUnifiedLibrary");
        await Wait(() => Owned(owner, "CommandPaletteWindow") is not null, "unified library");
        var library = Owned(owner, "CommandPaletteWindow")!;
        ((TextBox)library.FindName("UnifiedLibraryQuery")).Text = "Finishing fixture article";
        var libraryResults = (ListBox)library.FindName("UnifiedLibraryResults");
        await Wait(() => libraryResults.Items.Cast<object>().Any(item => (string)Get(item, "Source") == "Reading"), "offline article in unified search");
        Check(true, "unified library includes saved offline articles"); Snapshot(library, "unified-library"); library.Close();

        Exception? readingFailure = null;
        _ = owner.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(async () =>
        {
            try
            {
                await Wait(() => Owned(owner, "ReadingLibraryWindow") is not null, "reading library dialog");
                var view = Owned(owner, "ReadingLibraryWindow")!;
                await Wait(() => ((TextBox)view.FindName("ReadingLibraryText")).Text.Contains("literal markup"), "offline text loaded");
                Check(((TextBox)view.FindName("ReadingLibraryText")).IsReadOnly, "offline article renders as read-only text, including literal markup");
                Snapshot(view, "offline-reading"); view.Close();
            }
            catch (Exception error) { readingFailure = error; Owned(owner, "ReadingLibraryWindow")?.Close(); }
        }));
        Call(owner, "OpenReadingLibrary"); if (readingFailure is not null) throw readingFailure;

        var settings = Get(owner, "settings"); var previous = Get(settings, "Current");
        var previousMinutes = (int)Get(previous, "HibernationMinutes"); var previousPreviews = (bool)Get(previous, "ShowTabPreviews"); var previousMotion = (bool)Get(previous, "ReduceMotion");
        var response = await settingsBrowser.EvaluateScriptAsync("window.corionSettings.showSection('performance'); (() => { const f=document.getElementById('performanceMode'); f.value='battery'; f.dispatchEvent(new Event('change',{bubbles:true})); return true; })()");
        Check(response.Success, "performance mode control is available in real Settings");
        await Wait(() => (string)Get(Get(settings, "Current"), "PerformanceMode") == "battery", "battery mode persisted");
        Check((bool)Get(Get(settings, "Current"), "ReduceMotion") && (int)Get(Get(settings, "Current"), "HibernationMinutes") == 15,
            "native Settings applies real battery mode settings atomically");
        Call(settings, "Update", "hibernationMinutes", previousMinutes); Call(settings, "Update", "showTabPreviews", previousPreviews); Call(settings, "Update", "reduceMotion", previousMotion);
    }

    private static object AddDormant(MainWindow owner, string address, bool pinned, bool vertical)
    {
        var method = typeof(MainWindow).GetMethods(All).First(item => item.Name == "AddTab");
        var values = new Dictionary<string, object?> { ["address"] = address, ["select"] = false, ["isPrivate"] = false,
            ["pinned"] = pinned, ["isVertical"] = vertical, ["dormant"] = true };
        return method.Invoke(owner, method.GetParameters().Select(parameter => values.GetValueOrDefault(parameter.Name!, parameter.DefaultValue)).ToArray())!;
    }
    internal static async Task VerifyPrivate(MainWindow owner)
    {
        Check(!(bool)Get(owner, "CanSearchProfileLibrary"), "private selection blocks saved profile library access");
        Call(owner, "OpenCommandPalette");
        await Wait(() => Owned(owner, "CommandPaletteWindow") is not null, "private command palette");
        var palette = Owned(owner, "CommandPaletteWindow")!;
        var commands = ((IEnumerable)Get(palette, "entries")).Cast<object>().Select(item => (string)Get(item, "Id")).ToArray();
        Check(commands.Contains("new") && !commands.Intersect(new[] { "library", "reading", "savearticle", "workspaces", "history", "research" }).Any(),
            "private palette keeps safe commands while omitting saved profile actions");
        palette.Close(); Call(owner, "OpenWorkspaces");
        Check(Owned(owner, "WorkspacesWindow") is null, "private browsing cannot open the normal workspace library");
    }
    private static async Task VerifyWorkspaceRestore(MainWindow owner)
    {
        var tabs = (IList)Get(owner, "tabs"); var original = tabs.Cast<object>().ToHashSet(); var selected = Get(owner, "activeTab");
        try
        {
            AddDormant(owner, "https://example.com/finishing-one", true, false);
            AddDormant(owner, "https://example.com/finishing-two", false, true);
            var capture = Call(owner, "CaptureNamedWorkspace", "Fixture workspace")!;
            var saved = capture.GetType().GetField("Item1")!.GetValue(capture)!;
            var capturedTabs = ((IEnumerable)Get(saved, "Tabs")).Cast<object>().ToArray();
            Check(capturedTabs.Any(tab => (string)Get(tab, "Address") == "https://example.com/finishing-one") &&
                capturedTabs.Any(tab => (bool)Get(tab, "IsVertical")), "workspace captures website tabs and arrangement");
            var before = tabs.Count;
            await (Task<string>)Call(owner, "RestoreNamedWorkspaceAsync", saved, false, CancellationToken.None)!;
            Check(tabs.Count == before + capturedTabs.Length && ReferenceEquals(Get(owner, "activeTab"), selected), "additive workspace restore retains the selected tab and existing work");
            Check(tabs.Cast<object>().Where(tab => !original.Contains(tab)).All(tab => (bool)Get(tab, "IsDormant")), "bulk workspace restore leaves background renderers asleep");
        }
        finally { foreach (var tab in tabs.Cast<object>().Where(tab => !original.Contains(tab)).ToArray()) Call(owner, "CloseTab", tab); }
    }
    private static async Task VerifyLargeBookmarkMenu(MainWindow owner)
    {
        var bookmarks = (IList)Get(owner, "bookmarks"); var original = bookmarks.Cast<object>().ToArray();
        try
        {
            for (var i = 0; i < 1000; i++) bookmarks.Add(new BookmarkEntry("Fixture bookmark " + i, "https://example.com/bookmark/" + i));
            var timer = Stopwatch.StartNew(); Call(owner, "OpenAppMenu", owner, new RoutedEventArgs()); timer.Stop();
            var menu = (ContextMenu)Get(owner, "activeToolbarMenu");
            var saved = menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Bookmarks"));
            Check(saved.Items.Count == 1, "opening main menu does not eagerly build a thousand bookmark controls");
            saved.IsSubmenuOpen = true; await Wait(() => saved.Items.Count > 1, "lazy bookmark submenu");
            Check(saved.Items.Count <= 32, "bookmark submenu work is bounded with a thousand saved bookmarks");
            Console.WriteLine("Main menu with 1000 extra bookmarks: " + timer.Elapsed.TotalMilliseconds.ToString("F1") + "ms (fixture, not a production benchmark)");
            menu.IsOpen = false;
        }
        finally { bookmarks.Clear(); foreach (var item in original) bookmarks.Add(item); Call(owner, "CloseAllPopups"); }
    }
}
