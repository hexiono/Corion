using System.Globalization;
using System.IO;
using System.Security.Cryptography;

namespace Corion.Shell;

internal static class ModsMediaStore
{
    private static readonly object ImportGate = new();
    internal static string DirectoryPath => ProfilePaths.FilePath("Mods", "Media");
    internal static string Import(string source, bool audio, CancellationToken cancellation = default)
    { lock (ImportGate) return ImportCore(source, audio, cancellation); }
    private static string ImportCore(string source, bool audio, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var extension = Path.GetExtension(source).ToLowerInvariant();
        if (!(audio ? extension == ".mp3" : extension is ".png" or ".jpg" or ".jpeg" or ".gif" or ".webm"))
            throw new ArgumentException("MP4 wallpaper must first be converted through Corion Mods.");
        var info = new FileInfo(source);
        var limit = extension == ".webm" ? 200L * 1024 * 1024 : audio ? 100L * 1024 * 1024 : 25L * 1024 * 1024;
        if (!info.Exists || info.Length == 0 || info.Length > limit || info.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new ArgumentException("The selected media is empty, linked, or above its size limit.");
        RejectLinkedAncestors(DirectoryPath);
        Directory.CreateDirectory(DirectoryPath);
        RejectLinkedAncestors(DirectoryPath);
        using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (input.Length == 0 || input.Length > limit) throw new ArgumentException("The selected file exceeds its media size limit.");
        var hash = Convert.ToHexString(SHA256.HashData(input)).ToLowerInvariant();
        cancellation.ThrowIfCancellationRequested();
        var name = hash + extension;
        var target = Path.Combine(DirectoryPath, name);
        if (File.Exists(target)) return name;
        var existing = new DirectoryInfo(DirectoryPath).GetFiles();
        if (existing.Length >= 32 || existing.Sum(file => file.Length) + info.Length > 512L * 1024 * 1024)
            throw new IOException("This profile has reached its Mods limit (32 assets or 512 MB). Remove unused files from its Mods/Media folder before importing more.");
        input.Position = 0;
        using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            var buffer = new byte[65536]; int count;
            while ((count = input.Read(buffer, 0, buffer.Length)) > 0)
            { cancellation.ThrowIfCancellationRequested(); output.Write(buffer, 0, count); }
        }
        catch { output.Close(); File.Delete(target); throw; }
        return name;
    }
    internal static Uri? Resolve(string name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        RejectLinkedAncestors(DirectoryPath);
        var path = Path.Combine(DirectoryPath, name);
        return File.Exists(path) && !File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint) &&
            !File.GetAttributes(DirectoryPath).HasFlag(FileAttributes.ReparsePoint) ? new Uri(path) : null;
    }
    internal static void RejectLinkedAncestors(string path)
    {
        for (DirectoryInfo? folder = new(path); folder is not null; folder = folder.Parent)
        {
            try { if (File.GetAttributes(folder.FullName).HasFlag(FileAttributes.ReparsePoint)) throw new IOException("Mods cannot use a linked media folder."); }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }
}

internal static class ModsPreferenceValidation
{
    internal static string RequireBackground(object? value) => RequireAsset(value, false);
    internal static string RequireTrack(object? value) => RequireAsset(value, true);
    private static string RequireAsset(object? value, bool audio)
    {
        if (value is not string name) throw new ArgumentException("A media asset name is required.");
        if (name.Length == 0) return name;
        var extension = Path.GetExtension(name).ToLowerInvariant();
        if (Path.GetFileName(name) != name || name.Length != 64 + extension.Length ||
            !name.Take(64).All(Uri.IsHexDigit) ||
            !(audio ? extension == ".mp3" : extension is ".png" or ".jpg" or ".jpeg" or ".gif" or ".mp4" or ".webm"))
            throw new ArgumentException("Select a local media file through Corion Mods.");
        return name.ToLowerInvariant();
    }
    internal static double RequireVolume(object? value)
    {
        if (value is not (double or float or decimal or int or long)) throw new ArgumentException("Volume must be a number.");
        var number = Convert.ToDouble(value, CultureInfo.InvariantCulture);
        return double.IsFinite(number) && number is >= 0 and <= 1 ? number : throw new ArgumentException("Volume must be between zero and one.");
    }
    internal static string RequireScope(object? value) => value is string scope && scope is "all" or "home" or "hosts" ?
        scope : throw new ArgumentException("Choose all sites, homepage, or selected hosts for audio.");
    internal static string[] RequireHosts(object? value)
    {
        if (value is not IEnumerable<string> values) throw new ArgumentException("A list of host names is required.");
        var hosts = values.Select(host => host.Trim().ToLowerInvariant()).Distinct(StringComparer.Ordinal).ToArray();
        if (hosts.Length > 32 || hosts.Any(host => host.Length is 0 or > 253 || Uri.CheckHostName(host) == UriHostNameType.Unknown || host.Contains('/') || host.Contains(':')))
            throw new ArgumentException("Enter up to 32 host names, such as example.com, without addresses or paths.");
        return hosts;
    }
    internal static string RequireAccent(object? value) => value is string color && (color.Length == 0 ||
        color.Length == 7 && color[0] == '#' && color.Skip(1).All(Uri.IsHexDigit)) ?
        color.ToUpperInvariant() : throw new ArgumentException("The UI accent must be #RRGGBB or empty.");
}
