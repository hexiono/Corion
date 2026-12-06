namespace Corion.Shell;

/// <summary>Native frame events own document identity; page messages cannot mint an epoch.</summary>
internal sealed class PageDocumentCoordinator
{
    private readonly object gate = new();
    private readonly Dictionary<string, (PageIdentity Page, long NavigationVersion)> pages = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> owners = new(StringComparer.Ordinal);

    internal string Attach(string sessionId)
    {
        lock (gate)
        {
            var owner = Guid.NewGuid().ToString("N");
            owners[sessionId] = owner;
            pages.Remove(sessionId);
            return owner;
        }
    }

    internal PageIdentity? CurrentPage(string sessionId)
    {
        lock (gate) return pages.TryGetValue(sessionId, out var entry) ? entry.Page : null;
    }

    internal bool IsCurrent(PageIdentity page, long navigationVersion)
    {
        lock (gate) return pages.TryGetValue(page.SessionId, out var current) &&
            current.Page == page && current.NavigationVersion == navigationVersion;
    }

    internal PageIdentity? Commit(string sessionId, string address, long navigationVersion, string owner)
    {
        lock (gate)
        {
            if (!owners.TryGetValue(sessionId, out var currentOwner) || currentOwner != owner) return null;
            if (string.IsNullOrEmpty(sessionId) || !Uri.TryCreate(address, UriKind.Absolute, out var uri) ||
                uri.Scheme is "about" or "data" or "javascript")
            { pages.Remove(sessionId); return null; }
            var identity = new PageIdentity(sessionId, Guid.NewGuid().ToString("N"), address);
            pages[sessionId] = (identity, navigationVersion);
            return identity;
        }
    }

    internal void UpdateAddress(string sessionId, string address, long navigationVersion, string owner)
    {
        lock (gate)
        {
            if (!owners.TryGetValue(sessionId, out var currentOwner) || currentOwner != owner) return;
            if (!pages.TryGetValue(sessionId, out var current)) return;
            // Native request callbacks increment this version before loading a
            // new top-frame document. History API changes do not; preserve the
            // identity for those changes as well as fragment-only navigation.
            if (Uri.TryCreate(current.Page.Address, UriKind.Absolute, out var before) &&
                Uri.TryCreate(address, UriKind.Absolute, out var after) &&
                (current.NavigationVersion == navigationVersion ||
                (before.Fragment != after.Fragment &&
                 before.GetComponents(UriComponents.AbsoluteUri & ~UriComponents.Fragment, UriFormat.UriEscaped) ==
                 after.GetComponents(UriComponents.AbsoluteUri & ~UriComponents.Fragment, UriFormat.UriEscaped))))
                pages[sessionId] = (current.Page with { Address = address }, navigationVersion);
            else pages.Remove(sessionId);
        }
    }

    internal void Invalidate(string sessionId, string? owner = null)
    {
        lock (gate)
        {
            if (owner is not null && (!owners.TryGetValue(sessionId, out var currentOwner) || currentOwner != owner)) return;
            pages.Remove(sessionId); owners.Remove(sessionId);
        }
    }
}
