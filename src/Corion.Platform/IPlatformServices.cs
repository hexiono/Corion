namespace Corion.Platform;

/// <summary>Platform-specific paths and desktop operations used by Corion.</summary>
public interface IPlatformServices
{
    /// <summary>The Corion configuration directory. This library does not create it.</summary>
    string ConfigDirectory { get; }

    /// <summary>The Corion application-data directory. This library does not create it.</summary>
    string DataDirectory { get; }

    /// <summary>The Corion cache directory. This library does not create it.</summary>
    string CacheDirectory { get; }

    /// <summary>Displays a desktop notification, or throws when notifications are unavailable.</summary>
    Task NotifyAsync(string title, string message, CancellationToken cancellationToken = default);

    /// <summary>Opens an absolute HTTP, HTTPS, or mailto URI with the desktop, or throws on failure.</summary>
    Task OpenUriAsync(Uri uri, CancellationToken cancellationToken = default);
}
