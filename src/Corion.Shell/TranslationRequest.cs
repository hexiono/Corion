using System.Net;
using System.Net.Sockets;

namespace Corion.Shell;

internal static class TranslationRequest
{
    internal const int MaximumSelectionCharacters = 4000;
    internal static readonly (string Code, string Name)[] Languages = [("en", "English"), ("bs", "Bosnian"),
        ("de", "German"), ("fr", "French"), ("es", "Spanish"), ("it", "Italian"), ("hr", "Croatian"),
        ("sr", "Serbian"), ("tr", "Turkish"), ("ar", "Arabic"), ("ja", "Japanese"), ("zh-CN", "Chinese (Simplified)")];

    internal static bool IsPublicWebAddress(string? address)
    {
        if (address is null || address.Length > 8192 || !Uri.TryCreate(address, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https") || uri.UserInfo.Length != 0 || uri.IsLoopback ||
            uri.HostNameType is not (UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6)) return false;
        var host = uri.IdnHost.TrimEnd('.').Trim('[', ']').ToLowerInvariant();
        if (IPAddress.TryParse(host, out var ip))
        {
            if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
            var bytes = ip.GetAddressBytes();
            if (ip.AddressFamily == AddressFamily.InterNetwork)
                return bytes[0] is not (0 or 10 or 127) && bytes[0] < 224 &&
                    !(bytes[0] == 169 && bytes[1] == 254) && !(bytes[0] == 172 && bytes[1] is >= 16 and <= 31) &&
                    !(bytes[0] == 192 && bytes[1] == 168) && !(bytes[0] == 100 && bytes[1] is >= 64 and <= 127) &&
                    !(bytes[0] == 198 && bytes[1] is 18 or 19);
            // Global unicast only; exclude special transition/documentation ranges as well.
            return bytes[0] is >= 0x20 and <= 0x3f && !(bytes[0] == 0x20 && bytes[1] == 0x01 &&
                (bytes[2] == 0 && bytes[3] == 0 || bytes[2] == 0x0d && bytes[3] == 0xb8)) &&
                !(bytes[0] == 0x20 && bytes[1] == 0x02);
        }
        return host.Contains('.') && !new[] { "localhost", "local", "internal", "lan", "home", "home.arpa", "localdomain", "test", "invalid", "example", "onion" }
            .Any(suffix => host == suffix || host.EndsWith("." + suffix, StringComparison.Ordinal));
    }
    internal static string Create(string source, string language, bool selection)
    {
        if (!Languages.Any(item => item.Code == language)) throw new ArgumentException("Choose a supported translation language.");
        if (selection)
        {
            if (string.IsNullOrWhiteSpace(source) || source.Length > MaximumSelectionCharacters)
                throw new ArgumentException("Select between 1 and 4,000 characters, then try Translate selected text again.");
            return "https://translate.google.com/?sl=auto&tl=" + language + "&text=" + Uri.EscapeDataString(source) + "&op=translate";
        }
        if (!IsPublicWebAddress(source)) throw new ArgumentException("Translation supports public HTTP and HTTPS pages without credentials. Local and internal pages cannot be shared.");
        return "https://translate.google.com/translate?sl=auto&tl=" + language + "&u=" + Uri.EscapeDataString(source);
    }
}
