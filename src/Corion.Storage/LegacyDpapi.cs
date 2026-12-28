using System.Security.Cryptography;
using System.Text;

namespace Corion.Storage;

/// <summary>Raised when legacy Windows DPAPI data must be migrated explicitly.</summary>
public sealed class MigrationRequiredException : InvalidOperationException
{
    public MigrationRequiredException(string message) : base(message) { }
}

/// <summary>Guards legacy DPAPI files and creates stable names for Linux libsecret blobs.</summary>
public static class LegacyDpapi
{
    /// <summary>
    /// On Linux, refuses to access a store when its legacy DPAPI file exists.
    /// The file is never read, moved, rewritten, or deleted by this guard.
    /// </summary>
    public static void EnsureNoLegacyFile(string path, string description)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(description);
        if (!OperatingSystem.IsLinux() || !File.Exists(path)) return;
        throw new MigrationRequiredException(
            $"Migration required: {description} contains legacy Windows DPAPI data. The original file was left untouched.");
    }

    /// <summary>Creates a deterministic, profile-specific libsecret name without storing a key or plaintext name.</summary>
    public static string LinuxName(string prefix, string path)
    {
        ArgumentNullException.ThrowIfNull(prefix);
        ArgumentNullException.ThrowIfNull(path);
        var fullPath = Path.GetFullPath(path);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(fullPath));
        var name = prefix + Convert.ToHexString(hash);
        SecretStorageValidation.Name(name);
        return name;
    }
}
