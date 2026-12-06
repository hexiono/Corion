namespace Corion.Shell;

internal sealed record ClosedTabSnapshot(string SessionId, string Address, string Title,
    bool Pinned, bool KeepAwake, bool Muted, string? GroupName);

/// <summary>URLs and header metadata only; no native views or private snapshots.</summary>
internal sealed class ClosedTabStore
{
    private readonly List<ClosedTabSnapshot> entries = [];
    internal bool CanRestore => entries.Count != 0;
    internal void Record(ClosedTabSnapshot snapshot)
    {
        entries.Add(snapshot);
        if (entries.Count > 30) entries.RemoveAt(0);
    }
    internal ClosedTabSnapshot? Peek() => entries.Count == 0 ? null : entries[^1];
    internal void Remove(ClosedTabSnapshot snapshot) => entries.Remove(snapshot);
    internal void ForgetSession(string sessionId) => entries.RemoveAll(entry => entry.SessionId == sessionId);
    internal void ForgetSite(string address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var site) || site.Scheme is not ("http" or "https")) return;
        entries.RemoveAll(entry => Uri.TryCreate(entry.Address, UriKind.Absolute, out var uri) &&
            uri.Scheme is "http" or "https" && string.Equals(uri.IdnHost, site.IdnHost, StringComparison.OrdinalIgnoreCase));
    }
    internal void Clear() => entries.Clear();
}
