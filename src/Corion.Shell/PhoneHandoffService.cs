using System.Net;
using System.Text;
using QRCoder;

namespace Corion.Shell;

internal sealed record PhoneHandoffPreview(string Destination, bool RequiresConfirmation, string? Error = null,
    bool CanCopy = true);

/// <summary>Pure local sharing. Never fetches a URL or transfers browser account state.</summary>
internal static class PhoneHandoffService
{
    internal const int MaximumUtf8Bytes = 1800;
    internal const int PixelsPerModule = 4;
    private static readonly HashSet<string> SensitiveKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "code", "state", "token", "access_token", "id_token", "refresh_token", "auth", "authorization",
        "password", "passwd", "secret", "api_key", "apikey", "credential", "credentials", "jwt",
        "signature", "sig", "hmac", "policy", "session", "sessionid", "sid", "key-pair-id", "sastoken"
    };

    public static PhoneHandoffPreview Preview(string address)
    {
        if (string.IsNullOrWhiteSpace(address) || address.Length > 8192 || address.Any(char.IsControl) ||
            !Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") ||
            string.IsNullOrEmpty(uri.Host))
            return new(address ?? string.Empty, false, "Share an HTTP or HTTPS website. Internal pages and local files cannot be sent to a phone.", false);
        if (!string.IsNullOrEmpty(uri.UserInfo))
            return new(address, false, "This link contains credentials and cannot be shared as a QR code.", false);
        // Keep the exact destination. Functional queries, signed links and fragments are never silently rewritten.
        var sensitive = HasSensitiveParameters(uri.Query) || HasSensitiveParameters(uri.Fragment);
        if (!StudySessionStore.TryNormalizeAddress(address, out _, out _)) sensitive = true;
        if (Encoding.UTF8.GetByteCount(address) > MaximumUtf8Bytes)
            return new(address, sensitive, "This link is too long for phone handoff (maximum 1,800 UTF-8 bytes). Copy the link instead.");
        return new(address, sensitive);
    }

    public static byte[] GeneratePng(PhoneHandoffPreview preview, bool confirmed)
    {
        var validated = Preview(preview.Destination);
        if (validated.Error is not null) throw new ArgumentException(validated.Error);
        if (validated.RequiresConfirmation && !confirmed)
            throw new InvalidOperationException("Confirm sharing this potentially sensitive link first.");
        using var data = QRCodeGenerator.GenerateQrCode(validated.Destination, QRCodeGenerator.ECCLevel.M,
            forceUtf8: true, utf8BOM: false);
        using var renderer = new PngByteQRCode(data);
        return renderer.GetGraphic(PixelsPerModule, drawQuietZones: true);
    }

    private static bool HasSensitiveParameters(string parameters)
    {
        foreach (var part in parameters.TrimStart('?', '#').Split(['&', ';'], StringSplitOptions.RemoveEmptyEntries))
        {
            var equals = part.IndexOf('=');
            var key = WebUtility.UrlDecode(WebUtility.UrlDecode(equals < 0 ? part : part[..equals]));
            if (SensitiveKeys.Contains(key) || key.Contains("signature", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("x-amz-", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("x-goog-", StringComparison.OrdinalIgnoreCase) ||
                key.EndsWith("token", StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }
}
