using System.IO;
using System.Text.Json;

namespace Corion.Shell;

/// <summary>Normal site choices only. Private tabs never read or write this store.</summary>
internal sealed class SiteZoomStore
{
    private readonly string path = ProfilePaths.FilePath("site-zoom.json");
    private readonly CoalescingSnapshotWriter<Dictionary<string, int>> writer;
    private Dictionary<string, int> sites = new(StringComparer.OrdinalIgnoreCase);
    internal string? LoadError { get; private set; }
    internal string? SaveError => writer.LastError?.Message;
    internal event Action<string>? Changed;
    internal SiteZoomStore()
    {
        writer = new(WriteFile, "Site zoom preferences");
        try
        {
            if (!File.Exists(path)) return;
            if (new FileInfo(path).Length > 128 * 1024) throw new InvalidDataException("Site zoom settings are too large.");
            var saved = JsonSerializer.Deserialize<Dictionary<string, int>>(File.ReadAllText(path));
            if (saved is null || saved.Count > 500 || saved.Any(pair =>
                pair.Key.Length is 0 or > 253 || pair.Value is < 50 or > 300 ||
                Uri.CheckHostName(pair.Key) == UriHostNameType.Unknown))
                throw new InvalidDataException("Site zoom settings are invalid.");
            sites = new(saved, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        { LoadError = error.Message; CrashLog.Write("Site zoom preferences could not be read", error); }
    }
    internal static string? SiteKey(string address) => Uri.TryCreate(address, UriKind.Absolute, out var uri) &&
        uri.Scheme is "http" or "https" ? uri.IdnHost.ToLowerInvariant() : null;
    internal int Get(string address) => SiteKey(address) is { } key && sites.TryGetValue(key, out var value) ? value : 100;
    internal void Set(string address, int percent)
    {
        if (SiteKey(address) is not { } key) return;
        if (LoadError is not null) throw new IOException("Saved site zoom settings could not be read; the file has been preserved.");
        percent = Math.Clamp(percent, 50, 300);
        if (percent == 100) sites.Remove(key);
        else
        {
            if (!sites.ContainsKey(key) && sites.Count >= 500) sites.Remove(sites.Keys.First());
            sites[key] = percent;
        }
        writer.Enqueue(new(sites, StringComparer.OrdinalIgnoreCase));
        Changed?.Invoke(key);
    }
    /// <summary>Clear browsing data: forget every site's zoom (the list of sites is browsing history).</summary>
    internal void Clear()
    {
        sites = new(StringComparer.OrdinalIgnoreCase);
        // An unreadable file is replaced too: clearing must not leave the old list behind.
        LoadError = null;
        writer.Enqueue(new(sites, StringComparer.OrdinalIgnoreCase));
        // No Changed events: clearing closes every tab, and re-zooming tabs that are being burned
        // kept Chromium holding the profile, so Clear browsing data could not delete it.
    }
    internal Task FlushAsync() => writer.FlushAsync();
    private void WriteFile(Dictionary<string, int> snapshot)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { JsonSerializer.Serialize(stream, snapshot); stream.Flush(flushToDisk: true); }
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }
}
