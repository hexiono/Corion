using System.Security.Cryptography;
using System.Text.Json;
using Corion.Shell;

namespace Corion.Updater.CrossPlatform;

/// <summary>
/// Reads the signed update manifest. Mirrors the bounds checks of
/// Corion.Shell/AutomaticUpdateSecurity.ReadManifest — the RSA-3072 PSS signature over the
/// payload, the schema/channel/version/expiry/size bounds, HTTPS and same-origin rules —
/// and reuses the shared <see cref="AutomaticUpdateSecurity.RequireHttps"/> and
/// <see cref="AutomaticUpdateManifest"/>. The shared reader only accepts .exe package URLs
/// because today's packages are Windows installers; this counterpart accepts the current
/// platform's package format instead: .exe on Windows, .zip/.tar.gz on Linux.
/// Keep these checks in sync with AutomaticUpdateSecurity.ReadManifest.
/// </summary>
internal static class ReleaseManifest
{
    private sealed record Envelope(string Payload, string Signature);

    /// <summary>Package file extensions accepted on this platform.</summary>
    public static string[] PackageExtensions => OperatingSystem.IsWindows()
        ? new[] { ".exe" }
        : new[] { ".zip", ".tar.gz" };

    public static AutomaticUpdateManifest Read(byte[] bytes, string publicKeyPem, Uri endpoint, string channel, Version current)
    {
        if (bytes.Length > 64 * 1024) throw new InvalidDataException("Update manifest exceeds its limit.");
        try
        {
            var envelope = JsonSerializer.Deserialize<Envelope>(bytes) ?? throw new InvalidDataException("Empty update manifest.");
            var payload = Convert.FromBase64String(envelope.Payload);
            using var rsa = RSA.Create();
            rsa.ImportFromPem(publicKeyPem);
            if (rsa.KeySize < 3072 || !rsa.VerifyData(payload, Convert.FromBase64String(envelope.Signature), HashAlgorithmName.SHA256, RSASignaturePadding.Pss))
                throw new CryptographicException("The update publisher signature is invalid.");
            var manifest = JsonSerializer.Deserialize<AutomaticUpdateManifest>(payload) ?? throw new InvalidDataException("Empty signed update manifest.");
            AutomaticUpdateSecurity.RequireHttps(endpoint);
            if (manifest.Schema != 1 || manifest.Channel != channel || channel is not ("stable" or "preview" or "early") ||
                manifest.Version is null || manifest.Version.Split('.').Length != 3 || !Version.TryParse(manifest.Version, out var version) || version < current || version.Revision > 0 ||
                manifest.ExpiresUtc <= DateTimeOffset.UtcNow || manifest.ExpiresUtc > DateTimeOffset.UtcNow.AddDays(14) ||
                manifest.ByteLength is < 1 or > AutomaticUpdateSecurity.MaximumPackageBytes || manifest.Sha256 is null || manifest.Sha256.Length != 64 ||
                !manifest.Sha256.All(Uri.IsHexDigit) || !Uri.TryCreate(manifest.Url, UriKind.Absolute, out var package))
                throw new InvalidDataException("The signed release is expired, incompatible, or outside its bounds.");
            AutomaticUpdateSecurity.RequireHttps(package);
            if (package.GetLeftPart(UriPartial.Authority) != endpoint.GetLeftPart(UriPartial.Authority) ||
                !PackageExtensions.Any(extension => package.AbsolutePath.EndsWith(extension, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("The update package must belong to the configured HTTPS origin and use this platform's package format.");
            return manifest;
        }
        catch (Exception error) when (error is FormatException or JsonException or NullReferenceException)
        { throw new InvalidDataException("Malformed signed update manifest.", error); }
    }
}
