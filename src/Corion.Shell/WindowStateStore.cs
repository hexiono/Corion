using System.IO;
using System.Text.Json;

namespace Corion.Shell;

/// <summary>
/// Remembers whether the normal browser window was fullscreen (F11) when it was last changed, so the next
/// launch opens the same way. One tiny per-profile file; private windows never read or write it. A missing,
/// unreadable or malformed file always means "not fullscreen", so a bad file can never trap a launch.
/// </summary>
internal static class WindowStateStore
{
    private sealed record Document(bool Fullscreen);
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private static readonly object Gate = new();
    private static bool? lastWritten;

    internal static string Path => ProfilePaths.FilePath("window-state.json");

    internal static bool LoadFullscreen() => LoadFullscreen(Path);

    internal static bool LoadFullscreen(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length > 4096) return false;
            ProfilePaths.AssertNoLinks(path);
            return JsonSerializer.Deserialize<Document>(File.ReadAllBytes(path), Json)?.Fullscreen == true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        { return false; }
    }

    /// <summary>Best effort: a failed write only means the next launch opens windowed.</summary>
    internal static void SaveFullscreen(bool fullscreen) => SaveFullscreen(Path, fullscreen);

    internal static void SaveFullscreen(string path, bool fullscreen)
    {
        lock (Gate)
        {
            if (lastWritten == fullscreen && File.Exists(path)) return;
            try
            {
                HomeShortcutStore.AtomicWrite(path, JsonSerializer.SerializeToUtf8Bytes(new Document(fullscreen), Json));
                lastWritten = fullscreen;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
            { CrashLog.Write("Window state not saved", details: error.GetType().Name); }
        }
    }
}
