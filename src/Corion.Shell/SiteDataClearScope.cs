namespace Corion.Shell;

// Consent is bound to one document and its actual request context, including private sessions.
internal sealed record SiteDataClearScope(string Origin, object Context, string? PrivateScope, long Navigation)
{
    internal static SiteDataClearScope? Capture(string? address, object context, string? privateScope, long navigation)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") ||
            uri.HostNameType == UriHostNameType.Unknown || string.IsNullOrEmpty(uri.Host) || !string.IsNullOrEmpty(uri.UserInfo)) return null;
        var builder = new UriBuilder(uri.Scheme, uri.IdnHost, uri.IsDefaultPort ? -1 : uri.Port);
        return new(builder.Uri.GetLeftPart(UriPartial.Authority), context, privateScope, navigation);
    }

    internal bool IsCurrent(string? address, object context, string? privateScope, long navigation) =>
        ReferenceEquals(Context, context) && PrivateScope == privateScope && Navigation == navigation &&
        Capture(address, context, privateScope, navigation)?.Origin == Origin;
}
