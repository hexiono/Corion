using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using Corion.Shell;

// Drive the production native windows only against Program's disposable profile.
// File pickers, OS settings and profile launches are intentionally outside this fixture.
internal static class ProfileExperienceIntegration
{
    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    internal static async Task Verify(MainWindow window)
    {
        var paths = typeof(App).Assembly.GetType("Corion.Shell.ProfilePaths")!;
        var directory = (string)paths.GetProperty("DataDirectory", All)!.GetValue(null)!;
        Check(Path.GetFullPath(directory).StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase) &&
            Path.GetFileName(directory).StartsWith("Corion-native-", StringComparison.Ordinal), "setup integration uses only the disposable native fixture profile");
        var marker = Path.Combine(directory, "setup-complete-v1.json");
        var markerBefore = File.Exists(marker) ? File.ReadAllBytes(marker) : null;
        var settings = Get(window, "settings")!;
        var preferences = Get(settings, "Current")!;
        var originalSearch = (string)Get(preferences, "SearchEndpoint")!;
        var originalTheme = (string)Get(preferences, "ThemePreset")!;
        var selected = Get(window, "activeTab")!;
        object? privateTab = null;
        try
        {
            Call(window, "OpenBrowserSetup");
            var setup = await Tool(window, "BrowserSetupWindow");
            Check(Text(setup).Any(text => text.Contains("Step 1 of 4")), "setup opens at bookmark import stage");
            Check(Buttons(setup).Any(button => Equals(button.Content, "Import bookmark HTML…")), "setup reuses a native bookmark import action");
            Snapshot(setup, "setup-bookmarks");
            Click(setup, "Next");
            var search = (ComboBox)Get(setup, "search")!;
            Check(search.Items.Count >= 4 && (string)search.Items[0] == "Brave", "setup offers the existing Brave default and alternative search engines");
            search.SelectedIndex = originalSearch == "https://duckduckgo.com/?q={query}" ? 2 : 1;
            var expectedSearch = ((string[])Get(setup, "endpoints")!)[search.SelectedIndex];
            Snapshot(setup, "setup-search"); Click(setup, "Next");
            Check((string)Get(Get(settings, "Current")!, "SearchEndpoint")! == expectedSearch, "setup search stage persists through the production settings store");
            var theme = (ComboBox)Get(setup, "theme")!;
            theme.SelectedIndex = originalTheme == "black" ? 2 : 1;
            var expectedTheme = new[] { "charcoal", "black", "stone" }[theme.SelectedIndex];
            Snapshot(setup, "setup-theme"); Click(setup, "Next");
            Check((string)Get(Get(settings, "Current")!, "ThemePreset")! == expectedTheme, "setup theme stage persists and reaches the real shell preferences");
            Check(Text(setup).Any(text => text.Contains("Step 4 of 4")) && Buttons(setup).Any(button => Equals(button.Content, "Open Windows Default apps")), "setup ends with the optional Windows default-app action");
            Snapshot(setup, "setup-default-browser");
            Click(setup, "Back");
            Check(Text(setup).Any(text => text.Contains("Step 3 of 4")), "setup Back returns to the previous stage");
            Click(setup, "Skip setup");
            Check(!setup.IsVisible && File.Exists(marker) && File.ReadAllText(marker).Contains("\"skipped\":true"), "explicit setup Skip writes its local completion marker");

            Call(window, "OpenProfileBackup"); var backup = await Tool(window, "ProfileBackupWindow");
            var choices = (IDictionary)Get(backup, "choices")!;
            var checks = choices.Values.Cast<CheckBox>().ToArray();
            Check(checks.Length == 4 && checks.All(choice => choice.IsChecked == true), "backup offers bookmarks, workspaces, reading and notes as independent categories");
            checks[0].IsChecked = false;
            Check(checks.Skip(1).All(choice => choice.IsChecked == true), "backup category choices can be changed independently");
            Check(Text(backup).Any(text => text.Contains("passwords, cookies, login tokens")), "backup window explains excluded credentials and readable archive content");
            Check(!Buttons(backup).Single(button => Equals(button.Content, "Open recovered profile")).IsEnabled, "recovered-profile launch stays disabled before a successful restore");
            Snapshot(backup, "profile-backup");
            var bookmarkFile = Path.Combine(directory, "bookmarks.json");
            var bookmarksBefore = File.Exists(bookmarkFile) ? File.ReadAllBytes(bookmarkFile) : null;
            var exported = Path.Combine(Path.GetTempPath(), "Corion-native-export-" + Guid.NewGuid().ToString("N") + ".corionbackup");
            try
            {
                File.WriteAllText(bookmarkFile, "[{\"Title\":\"Native async fixture\",\"Address\":\"https://example.com/native-backup\"}]");
                foreach (DictionaryEntry item in choices) ((CheckBox)item.Value!).IsChecked = (string)item.Key == "bookmarks";
                var exporting = (Task)Call(backup, "ExportSelectedAsync", exported)!;
                Check(exporting.IsCompleted || (bool)Get(backup, "busy")! && checks.All(choice => !choice.IsEnabled) &&
                    !Buttons(backup).Single(button => Equals(button.Content, "Export selected content…")).IsEnabled,
                    "native background export disables duplicate actions and category edits while in flight");
                await exporting;
                Check(File.Exists(exported) && File.ReadAllText(bookmarkFile).Contains("Native async fixture") &&
                    !(bool)Get(backup, "busy")! && checks.All(choice => choice.IsEnabled),
                    "native asynchronous export completes, preserves profile content and restores controls");
            }
            finally
            {
                if (bookmarksBefore is null) { if (File.Exists(bookmarkFile)) File.Delete(bookmarkFile); } else File.WriteAllBytes(bookmarkFile, bookmarksBefore);
                if (File.Exists(exported)) File.Delete(exported);
            }
            privateTab = Call(window, "AddTab", (string)Get(window, "privateStartAddress")!, true, true)!;
            await Wait(() => !backup.IsVisible, "backup privacy guard closes on private selection");
            Call(window, "OpenProfileBackup"); Call(window, "OpenBrowserSetup");
            Check(Owned(window, "ProfileBackupWindow") is null && Owned(window, "BrowserSetupWindow") is null, "private selection blocks normal-profile backup and setup windows");
            Call(window, "SelectTab", selected); Call(window, "CloseTab", privateTab); privateTab = null;

            Call(window, "OpenBrowserUpdates"); var updates = await Tool(window, "AutomaticUpdatesWindow");
            var backend = typeof(MainWindow).GetField("automaticUpdateBackend", All)!.GetValue(null)!;
            Check(!(bool)Get(backend, "Configured")!, "development updater has no configured live feed");
            var channel = (ComboBox)updates.FindName("UpdateChannel");
            Check(channel.Items.Cast<string>().SequenceEqual(new[] { "Stable", "Preview" }), "updater exposes Stable and Preview channels");
            var status = (TextBlock)updates.FindName("AutomaticUpdateStatus");
            updates.UpdateLayout();
            Check(channel.ActualWidth > 300 && status.ActualWidth > 300, "updater controls use readable vertical layout rather than clipped horizontal docking");
            Check(status.Text.Contains("not configured", StringComparison.OrdinalIgnoreCase), "unconfigured updater states its actual deployment limitation");
            var restart = (Button)updates.FindName("RestartAutomaticUpdate");
            Check(!restart.IsEnabled, "restart stays disabled without a verified update");
            ((Button)updates.FindName("CheckAutomaticUpdates")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Wait(() => status.Text.Contains("No online check or download has been performed", StringComparison.Ordinal), "unconfigured update check fails closed");
            Snapshot(updates, "browser-updates-unconfigured"); updates.Close();
        }
        finally
        {
            foreach (var view in window.OwnedWindows.Cast<Window>().Where(view => view.GetType().Name is "BrowserSetupWindow" or "ProfileBackupWindow" or "AutomaticUpdatesWindow").ToArray()) view.Close();
            Call(window, "SelectTab", selected); if (privateTab is not null) Call(window, "CloseTab", privateTab);
            Call(settings, "Update", "searchEndpoint", originalSearch); Call(settings, "Update", "themePreset", originalTheme);
            if (markerBefore is null) { if (File.Exists(marker)) File.Delete(marker); } else File.WriteAllBytes(marker, markerBefore);
        }
        Check((string)Get(Get(settings, "Current")!, "SearchEndpoint")! == originalSearch && (string)Get(Get(settings, "Current")!, "ThemePreset")! == originalTheme,
            "native setup integration restores the original fixture preferences");
    }
    private static IEnumerable<Button> Buttons(Window window) => Descendants((DependencyObject)Get(window, "Fields")!).OfType<Button>();
    private static IEnumerable<string> Text(Window window) => Descendants(window).OfType<TextBlock>().Select(text => text.Text);
    private static IEnumerable<DependencyObject> Descendants(DependencyObject node)
    {
        yield return node;
        foreach (var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>()) foreach (var descendant in Descendants(child)) yield return descendant;
    }
    private static void Click(Window window, string text) => Buttons(window).Single(button => Equals(button.Content, text)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static Window? Owned(MainWindow owner, string type) => owner.OwnedWindows.Cast<Window>().FirstOrDefault(window => window.GetType().Name == type);
    private static async Task<Window> Tool(MainWindow owner, string type) { await Wait(() => Owned(owner, type) is not null, type); return Owned(owner, type)!; }
    private static async Task Wait(Func<bool> condition, string description) { var clock = Stopwatch.StartNew(); while (!condition()) { if (clock.Elapsed > TimeSpan.FromSeconds(15)) throw new TimeoutException(description); await Task.Delay(40); } }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); Console.WriteLine("PASS: " + message); }
    private static object? Get(object instance, string name)
    {
        for (var type = instance.GetType(); type is not null; type = type.BaseType)
        { var property = type.GetProperty(name, All); if (property is not null) return property.GetValue(instance); var field = type.GetField(name, All); if (field is not null) return field.GetValue(instance); }
        throw new Exception("Missing " + name);
    }
    private static object? Call(object instance, string name, params object?[] values)
    {
        var method = instance.GetType().GetMethods(All).First(method => method.Name == name && method.GetParameters().Length >= values.Length && method.GetParameters().Skip(values.Length).All(parameter => parameter.HasDefaultValue) && method.GetParameters().Take(values.Length).Select((parameter, index) => values[index] is null || parameter.ParameterType.IsInstanceOfType(values[index])).All(value => value));
        return method.Invoke(instance, method.GetParameters().Select((parameter, index) => index < values.Length ? values[index] : parameter.DefaultValue).ToArray());
    }
    private static void Snapshot(Window window, string name)
    {
        window.UpdateLayout(); var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth), (int)Math.Ceiling(window.ActualHeight), 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        bitmap.Render(window); var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder(); encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        Directory.CreateDirectory("obj/complete-ui-checks"); using var output = File.Create("obj/complete-ui-checks/" + name + ".png"); encoder.Save(output);
    }
}
