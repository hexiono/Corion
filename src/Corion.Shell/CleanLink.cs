namespace Corion.Shell;

/// <summary>Removes recognized tracking names while preserving the original destination spelling.</summary>
internal static class CleanLink
{
    private static readonly HashSet<string> TrackingNames = new(StringComparer.OrdinalIgnoreCase)
    { "fbclid", "gclid", "dclid", "msclkid", "ttclid", "twclid", "yclid", "igshid", "mc_cid", "mc_eid", "_hsenc", "_hsmi" };
    private static readonly HashSet<string> SignatureNames = new(StringComparer.OrdinalIgnoreCase)
    { "signature", "sig", "sign", "signed", "auth", "authkey", "authorization", "token", "access_token", "hmac", "hash", "md5",
        "policy", "key-pair-id", "awsaccesskeyid", "expires", "expiry" };

    public static bool TryClean(string address, out string cleaned)
    {
        cleaned = address;
        if (address.Length is 0 or > 32768 || !Uri.TryCreate(address, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https")) return false;
        var fragmentStart = address.IndexOf('#');
        var queryStart = address.IndexOf('?');
        if (queryStart < 0 || fragmentStart >= 0 && queryStart > fragmentStart) return true;
        var queryEnd = fragmentStart >= 0 ? fragmentStart : address.Length;
        var parts = address[(queryStart + 1)..queryEnd].Split('&');
        if (parts.Length > 256) return true;
        var names = new string[parts.Length];
        for (var index = 0; index < parts.Length; index++)
        {
            var equal = parts[index].IndexOf('=');
            var rawName = equal < 0 ? parts[index] : parts[index][..equal];
            // A malformed escape or signature-like name leaves the entire URL intact.
            for (var offset = 0; offset < rawName.Length; offset++)
                if (rawName[offset] == '%' && (offset + 2 >= rawName.Length ||
                    !Uri.IsHexDigit(rawName[offset + 1]) || !Uri.IsHexDigit(rawName[offset + 2]))) return true;
            names[index] = Uri.UnescapeDataString(rawName.Replace('+', ' '));
            if (SignatureNames.Contains(names[index]) || names[index].Contains("signature", StringComparison.OrdinalIgnoreCase) ||
                names[index].StartsWith("x-amz-", StringComparison.OrdinalIgnoreCase) ||
                names[index].StartsWith("x-goog-", StringComparison.OrdinalIgnoreCase)) return true;
        }
        var retained = parts.Where((_, index) => !names[index].StartsWith("utm_", StringComparison.OrdinalIgnoreCase) &&
            !TrackingNames.Contains(names[index])).ToArray();
        if (retained.Length == parts.Length) return true;
        cleaned = address[..queryStart] + (retained.Length == 0 ? string.Empty : "?" + string.Join('&', retained)) + address[queryEnd..];
        return true;
    }
}
