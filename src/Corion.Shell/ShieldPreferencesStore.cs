using System.IO;
using System.Net;
using System.Text.Json;
using System.Threading;

namespace Corion.Shell;

/// <summary>
/// Persists the default policy and explicit exact-host choices. The reserved JSON
/// key "$default" stores the policy for hosts without a saved choice; older files
/// containing only hosts keep an enabled default. Published dictionaries are never
/// mutated, so CEF request callbacks can read while the UI writes a new snapshot.
/// </summary>
internal sealed class ShieldPreferencesStore
{
    internal const string DefaultPolicyKey = "$default";

    private readonly object saveLock = new();
    private readonly string filePath = ProfilePaths.FilePath("shield-sites.json");
    private Dictionary<string, bool> preferences = new(StringComparer.Ordinal);
    private Exception? loadError;

    public ShieldPreferencesStore()
    {
        try
        {
            preferences = ReadPreferences();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            loadError = error;
        }
    }

    public Exception? LoadError => Volatile.Read(ref loadError);

    /// <summary>
    /// Returns the saved value for an exact host or the reserved default-policy
    /// key, using the supplied fallback when that key has no saved value.
    /// </summary>
    public bool GetEnabled(string siteKey, bool fallback = true) =>
        Volatile.Read(ref preferences).TryGetValue(siteKey, out var enabled) ? enabled : fallback;

    public void SetEnabled(string siteKey, bool enabled)
    {
        lock (saveLock)
        {
            var current = Volatile.Read(ref preferences);
            if (loadError is not null)
            {
                // Do not overwrite choices that could not be loaded. A repaired
                // or temporarily inaccessible file can recover on the next save.
                current = ReadPreferences();
            }

            var next = new Dictionary<string, bool>(current, StringComparer.Ordinal)
            {
                [siteKey] = enabled
            };
            WritePreferences(next);
            // Publish recovery and the requested choice only after saving succeeds.
            // Failed writes leave the active snapshot and load error unchanged.
            Volatile.Write(ref preferences, next);
            Volatile.Write(ref loadError, null);
        }
    }

    private Dictionary<string, bool> ReadPreferences()
    {
        string json;
        try
        {
            json = File.ReadAllText(filePath);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return new(StringComparer.Ordinal);
        }

        Dictionary<string, bool> saved;
        try
        {
            saved = JsonSerializer.Deserialize<Dictionary<string, bool>>(json) ??
                throw new InvalidDataException("Saved shield site preferences are empty.");
        }
        catch (JsonException error)
        {
            throw new InvalidDataException("Saved shield site preferences are invalid.", error);
        }

        var normalized = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var (host, enabled) in saved)
        {
            // This is a policy key, not a hostname to normalize or reject.
            if (host == DefaultPolicyKey)
            {
                normalized[DefaultPolicyKey] = enabled;
                continue;
            }

            var siteKey = NormalizeSavedHost(host);
            if (siteKey is not null)
                normalized[siteKey] = enabled;
        }
        return normalized;
    }

    private static string? NormalizeSavedHost(string host)
    {
        if (IPAddress.TryParse(host, out var ip))
            return ip.ToString().ToLowerInvariant();

        if (!Uri.TryCreate("https://" + host + "/", UriKind.Absolute, out var uri) ||
            uri.UserInfo.Length != 0 || !uri.IsDefaultPort || uri.AbsolutePath != "/" ||
            uri.Query.Length != 0 || uri.Fragment.Length != 0)
            return null;

        return TrackerProtection.GetSiteKey(uri.AbsoluteUri);
    }

    private void WritePreferences(Dictionary<string, bool> next)
    {
        var directory = Path.GetDirectoryName(filePath)!;
        Directory.CreateDirectory(directory);
        var temporaryPath = Path.Combine(directory, ".shield-sites-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, next, new JsonSerializerOptions { WriteIndented = true });
                stream.Flush(flushToDisk: true);
            }

            // Both paths are in the same directory. Replacing by rename keeps
            // readers from observing a partially written preferences document.
            File.Move(temporaryPath, filePath, overwrite: true);
        }
        finally
        {
            try
            {
                File.Delete(temporaryPath);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // Preserve the original write error; an orphaned temporary file
                // does not represent an active or successfully saved preference.
            }
        }
    }
}
