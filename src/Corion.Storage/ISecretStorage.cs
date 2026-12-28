namespace Corion.Storage;

/// <summary>
/// Stores named secrets in the current user's operating-system-backed secure store.
/// Implementations never return a plaintext fallback when their backend is unavailable.
/// </summary>
public interface ISecretStorage
{
    /// <summary>Writes or replaces a secret. The implementation does not retain <paramref name="secret"/>.</summary>
    void Set(string name, ReadOnlySpan<byte> secret);

    /// <summary>
    /// Returns a new array containing the secret, or <see langword="null"/> when the name is not stored.
    /// The caller owns the returned array and should wipe it when finished.
    /// </summary>
    byte[]? Get(string name);

    /// <summary>Deletes a secret. Deleting a name that is not stored is a no-op.</summary>
    void Delete(string name);
}

/// <summary>Creates the secure storage backend for the current operating system.</summary>
public static class SecretStorage
{
    /// <summary>
    /// Creates a Windows DPAPI store or a Linux libsecret store.
    /// </summary>
    /// <exception cref="PlatformNotSupportedException">The current platform has no supported secure backend.</exception>
    public static ISecretStorage Create()
    {
        if (OperatingSystem.IsWindows()) return new DpapiSecretStorage();
        if (OperatingSystem.IsLinux()) return new LibSecretStorage();
        throw new PlatformNotSupportedException("Corion secret storage supports only Windows DPAPI and Linux libsecret.");
    }
}

internal static class SecretStorageValidation
{
    internal const int MaxNameLength = 256;
    internal const int MaxSecretLength = 64 * 1024 * 1024;

    internal static void Name(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Secret name cannot be empty.", nameof(name));
        if (name.Length > MaxNameLength || name.Any(char.IsControl))
            throw new ArgumentException("Secret name contains unsupported characters or is too long.", nameof(name));
    }

    internal static void Secret(ReadOnlySpan<byte> secret)
    {
        if (secret.Length > MaxSecretLength)
            throw new ArgumentException("Secret exceeds the 64 MiB storage limit.", nameof(secret));
    }
}
