using System.Text.Json;
using Corion.Shell;

var root = Path.Combine(Path.GetTempPath(), "Corion-startup-speed-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
try
{
    void Check(bool condition, string name) { if (!condition) throw new Exception(name); Console.WriteLine("PASS: " + name); }
    var path = Path.Combine(root, "settings.json");
    Check(new SettingsStore(path).Current.HibernationMinutes == 30, "new profile safely sleeps inactive tabs after thirty minutes");
    foreach (var json in new[] { "{}", "{\"hibernationMinutes\":0}", "{\"hibernationMinutes\":15}", "{\"hibernationMinutes\":60}" })
    {
        File.WriteAllText(path, json);
        using var document = JsonDocument.Parse(json);
        var expected = document.RootElement.TryGetProperty("hibernationMinutes", out var saved) ? saved.GetInt32() : 0;
        var store = new SettingsStore(path);
        Check(store.Current.HibernationMinutes == expected, "legacy or explicit sleep setting survives: " + json);
        Check(File.ReadAllText(path) == json, "loading does not rewrite saved settings");
        store.Update("showTabPreviews", false);
        Check(new SettingsStore(path).Current.HibernationMinutes == expected, "unrelated save preserves migrated sleep semantics");
    }
    var prefs = new BrowserPreferences();
    Check(prefs.WithPerformanceMode("performance").HibernationMinutes == 0 && prefs.WithPerformanceMode("battery").HibernationMinutes == 15, "existing presets keep their explicit sleep choices");
    File.WriteAllText(path, "{\"hibernationMinutes\":0}");
    using (var locked = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
    {
        var unreadable = new SettingsStore(path);
        Check(unreadable.LoadError is not null && unreadable.Current.HibernationMinutes == 0, "unreadable existing preferences keep automatic sleep off");
    }
    Check(File.ReadAllText(path) == "{\"hibernationMinutes\":0}", "unreadable existing preference bytes are preserved");
}
finally { Directory.Delete(root, true); }

namespace Corion.Shell
{
    internal static class ExtensionSupport { internal static bool IsExtensionId(string id) => id.Length == 32 && id.All(c => c >= 'a' && c <= 'p'); } internal static class ProfilePaths { internal static string DataDirectory => throw new NotSupportedException(); internal static void AssertNoLinks(string path) { } internal static string FilePath(params string[] name) => throw new NotSupportedException("Use an isolated explicit fixture path."); }
}


