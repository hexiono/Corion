using System.Security.Cryptography;
using System.Text.Json;

namespace Corion.Setup.CrossPlatform;

public sealed record PayloadFileEntry(string Path, string Sha256, long ByteLength);

/// <summary>
/// The payload manifest shipped with the setup (payload-files.json next to the payload
/// files): every file to install, with its SHA-256 and size. Paths use '/' so one manifest
/// works on every platform. Mirrors the ownership rules of packaging/install-checks.ps1.
/// </summary>
public sealed record PayloadManifest(int Schema, string AppId, string Version, List<PayloadFileEntry> Files)
{
    private const long MaximumFileBytes = 2L * 1024 * 1024 * 1024;

    // Recovery metadata is written by the setup itself; a payload must never carry it.
    public static readonly string[] ReservedNames = { "install-state.ini", "installed-files.json" };

    public static PayloadManifest Read(string path)
    {
        if (new FileInfo(path).Length > 4 * 1024 * 1024)
            throw new InvalidDataException("The payload manifest is too large.");
        PayloadManifest? manifest;
        try { manifest = JsonSerializer.Deserialize<PayloadManifest>(File.ReadAllText(path)); }
        catch (JsonException error) { throw new InvalidDataException("The payload manifest is not valid JSON.", error); }
        if (manifest is null || manifest.Schema != 1 || string.IsNullOrWhiteSpace(manifest.AppId) ||
            string.IsNullOrWhiteSpace(manifest.Version) || manifest.Files is null || manifest.Files.Count == 0)
            throw new InvalidDataException("The payload manifest is incomplete.");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var normalized = new List<PayloadFileEntry>(manifest.Files.Count);
        foreach (var entry in manifest.Files)
        {
            var relative = Normalize(entry.Path);
            ValidateEntry(relative, entry, seen);
            normalized.Add(entry with { Path = relative });
        }
        return manifest with { Files = normalized };
    }

    private static string Normalize(string? path) => (path ?? "").Replace('/', Path.DirectorySeparatorChar);

    private static void ValidateEntry(string relative, PayloadFileEntry entry, HashSet<string> seen)
    {
        if (relative.Length == 0 || Path.IsPathRooted(relative) || relative.Any(c => c < ' ' || c == 0x7F))
            throw new InvalidDataException("The payload manifest contains an unsafe path: '" + entry.Path + "'.");
        foreach (var component in relative.Split(Path.DirectorySeparatorChar))
            if (component.Length == 0 || component is "." or ".." || component.EndsWith(' ') || component.EndsWith('.'))
                throw new InvalidDataException("The payload manifest contains an unsafe path: '" + entry.Path + "'.");
        if (ReservedNames.Contains(relative, StringComparer.Ordinal))
            throw new InvalidDataException("The payload manifest includes a reserved recovery filename: '" + entry.Path + "'.");
        if (!seen.Add(relative))
            throw new InvalidDataException("The payload manifest contains a duplicate path: '" + entry.Path + "'.");
        if (entry.Sha256 is null || entry.Sha256.Length != 64 || !entry.Sha256.All(Uri.IsHexDigit))
            throw new InvalidDataException("The payload manifest has an invalid hash for '" + entry.Path + "'.");
        if (entry.ByteLength is < 1 or > MaximumFileBytes)
            throw new InvalidDataException("The payload manifest has an invalid size for '" + entry.Path + "'.");
    }

    /// <summary>Every payload file exists in the source directory with the promised size and hash.</summary>
    public void VerifySource(string payloadDir, CancellationToken cancellation = default)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(payloadDir));
        foreach (var entry in Files)
        {
            cancellation.ThrowIfCancellationRequested();
            var full = Path.GetFullPath(Path.Combine(root, entry.Path));
            if (!PathSafety.IsUnder(full, root))
                throw new InvalidDataException("The payload file points outside the payload directory: " + entry.Path);
            if (!File.Exists(full))
                throw new InvalidDataException("The payload is incomplete: " + entry.Path + " is missing.");
            if (new FileInfo(full).Length != entry.ByteLength)
                throw new InvalidDataException("The payload file has the wrong size: " + entry.Path);
            if (!string.Equals(HashFile(full), entry.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The payload file failed its hash check: " + entry.Path);
        }
    }

    internal static string HashFile(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
}
