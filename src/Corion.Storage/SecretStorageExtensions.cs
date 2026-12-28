using System.Security.Cryptography;
using System.Text;

namespace Corion.Storage;

/// <summary>UTF-8 convenience methods for Corion's text-based credentials.</summary>
public static class SecretStorageExtensions
{
    /// <summary>Writes a UTF-8 text secret and wipes the temporary byte array.</summary>
    public static void Set(this ISecretStorage storage, string name, string secret)
    {
        ArgumentNullException.ThrowIfNull(storage);
        ArgumentNullException.ThrowIfNull(secret);
        var bytes = Encoding.UTF8.GetBytes(secret);
        try { storage.Set(name, bytes); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    /// <summary>Reads a UTF-8 text secret and wipes the temporary byte array.</summary>
    public static string? GetString(this ISecretStorage storage, string name)
    {
        ArgumentNullException.ThrowIfNull(storage);
        var bytes = storage.Get(name);
        if (bytes is null) return null;
        try { return Encoding.UTF8.GetString(bytes); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }
}
