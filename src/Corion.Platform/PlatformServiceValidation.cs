namespace Corion.Platform;

internal static class PlatformServiceValidation
{
    internal static void Notification(string title, string? message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentNullException.ThrowIfNull(message);
    }

    internal static void ExternalUri(Uri? uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        if (!uri.IsAbsoluteUri ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps &&
             !string.Equals(uri.Scheme, "mailto", StringComparison.OrdinalIgnoreCase)))
        {
            throw new ArgumentException("Only absolute HTTP, HTTPS, and mailto URIs can be opened by the desktop.", nameof(uri));
        }
    }
}
