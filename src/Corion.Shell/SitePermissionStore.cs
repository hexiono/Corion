namespace Corion.Shell;

internal enum SitePermission { Camera, Microphone, Location, Notifications }
internal enum PermissionDecision { Ask, Allow, Block }
internal enum BrowserPurpose { Tab, Panel, Watch }
internal sealed record SitePermissionRule(string TopOrigin, string RequestingOrigin, SitePermission Capability, PermissionDecision Decision);
internal sealed class SitePermissionStore
{
    private readonly BoundedProfileStore<SitePermissionRule> normal = new("site-permissions.json", 5000, 2 * 1024 * 1024,
        r => Origin(r.TopOrigin) == r.TopOrigin && Origin(r.RequestingOrigin) == r.RequestingOrigin && Enum.IsDefined(r.Capability) && Enum.IsDefined(r.Decision));
    private readonly object gate = new();
    private readonly Dictionary<string, List<SitePermissionRule>> privateRules = [];
    private long revision;
    internal long Revision => Interlocked.Read(ref revision);
    internal static string? Origin(string? address) => Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && string.IsNullOrEmpty(uri.UserInfo) ? uri.GetLeftPart(UriPartial.Authority) : null;
    internal SitePermissionRule[] List(string? scope) { if (scope is null) return normal.Read(); lock (gate) return privateRules.GetValueOrDefault(scope)?.ToArray() ?? []; }
    internal PermissionDecision Get(string top, string request, SitePermission capability, string? scope) => List(scope).LastOrDefault(r => r.TopOrigin == top && r.RequestingOrigin == request && r.Capability == capability)?.Decision ?? PermissionDecision.Ask;
    internal void Set(string top, string request, SitePermission capability, PermissionDecision decision, string? scope)
    {
        lock (gate)
        {
            var generation = normal.Generation; var next = List(scope).Where(r => !(r.TopOrigin == top && r.RequestingOrigin == request && r.Capability == capability)).ToList();
            if (decision != PermissionDecision.Ask) next.Add(new(top, request, capability, decision));
            if (scope is null) normal.Write(next, generation); else { if (next.Count > 5000) throw new InvalidOperationException("Private permission limit reached."); privateRules[scope] = next; }
            Interlocked.Increment(ref revision);
        }
    }
    internal void Reset(string origin, string? scope)
    {
        lock (gate) { var epoch = normal.Generation; var next = List(scope).Where(r => r.TopOrigin != origin && r.RequestingOrigin != origin).ToList(); if (scope is null) normal.Write(next, epoch); else privateRules[scope] = next; Interlocked.Increment(ref revision); }
    }
    internal void ForgetPrivate(string scope) { lock (gate) privateRules.Remove(scope); }
}
