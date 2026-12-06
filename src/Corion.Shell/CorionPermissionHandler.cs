using System.Collections.Concurrent;
using CefSharp;
using CefSharp.Handler;

namespace Corion.Shell;

internal enum PermissionPromptAnswer { AllowOnce, BlockOnce, NeverAllow }

internal sealed class CorionPermissionHandler(SitePermissionStore store, string? privateScope, BrowserPurpose purpose,
    Func<string, string, SitePermission[], CancellationToken, Task<PermissionPromptAnswer>> prompt, Func<long> navigationVersion) : PermissionHandler, IDisposable
{
    private readonly ConcurrentDictionary<long, CancellationTokenSource> pending = new();
    private long serial; private int retired;
    private sealed class PendingPrompt(CancellationTokenSource token) { internal readonly CancellationTokenSource Token = token; internal int Dismissed; }
    private readonly ConcurrentDictionary<ulong, PendingPrompt> prompts = new();
    internal void CancelPending() { foreach (var request in pending.Values) { try { request.Cancel(); } catch (ObjectDisposedException) { } } }
    public void Dispose() { Interlocked.Exchange(ref retired, 1); CancelPending(); }
    private async Task<bool> DecideAsync(string top, string requester, SitePermission[] permissions, long version, CancellationToken token)
    {
        if (purpose == BrowserPurpose.Watch || Volatile.Read(ref retired) != 0 || navigationVersion() != version || permissions.Length == 0) return false;
        var revision = store.Revision;
        var saved = await Task.Run(() => permissions.Select(p => store.Get(top, requester, p, privateScope)).ToArray(), token);
        if (saved.Contains(PermissionDecision.Block)) return false;
        if (saved.All(d => d == PermissionDecision.Allow)) return store.Revision == revision && !token.IsCancellationRequested && navigationVersion() == version && Volatile.Read(ref retired) == 0;
        var answer = await prompt(top, requester, permissions, token);
        // QA COR-032: "Never allow on this site" is remembered, so the next request is answered at once without asking.
        if (answer == PermissionPromptAnswer.NeverAllow) { await Task.Run(() => { foreach (var p in permissions) store.Set(top, requester, p, PermissionDecision.Block, privateScope); }, CancellationToken.None); return false; }
        var result = answer == PermissionPromptAnswer.AllowOnce;
        return result && store.Revision == revision && !token.IsCancellationRequested && navigationVersion() == version && Volatile.Read(ref retired) == 0;
    }
    private void Resolve(string topAddress, string requestingAddress, SitePermission[] permissions, Action<bool> continuation, IDisposable callbackOwner, ulong? promptId = null)
    {
        var top = SitePermissionStore.Origin(topAddress); var requester = SitePermissionStore.Origin(requestingAddress);
        var version = navigationVersion(); var id = Interlocked.Increment(ref serial); var token = new CancellationTokenSource(TimeSpan.FromSeconds(60)); pending[id] = token; if (promptId is { } nativeId) prompts[nativeId] = new(token);
        _ = Run();
        async Task Run()
        {
            var allow = false;
            try { if (top is not null && requester is not null) allow = await DecideAsync(top, requester, permissions, version, token.Token); }
            catch (Exception error) { CrashLog.Write("Permission request denied", details: error.GetType().Name); }
            try { await Cef.UIThreadTaskFactory.StartNew(() => continuation(allow && !token.IsCancellationRequested && navigationVersion() == version)); }
            catch (Exception error) { CrashLog.Write("Permission continuation unavailable", details: error.GetType().Name); }
            finally
            {
                try { callbackOwner.Dispose(); }
                catch (Exception error) { CrashLog.Write("Permission callback cleanup", details: error.GetType().Name); }
                finally { if (promptId is { } nativeId) prompts.TryRemove(nativeId, out _); pending.TryRemove(id, out _); token.Dispose(); }
            }
        }
    }
    protected override bool OnRequestMediaAccessPermission(IWebBrowser view, IBrowser browser, IFrame frame, string origin, MediaAccessPermissionType requested, IMediaAccessCallback callback)
    {
        var supported = MediaAccessPermissionType.AudioCapture | MediaAccessPermissionType.VideoCapture;
        var capabilities = new List<SitePermission>();
        if ((requested & MediaAccessPermissionType.AudioCapture) != 0) capabilities.Add(SitePermission.Microphone);
        if ((requested & MediaAccessPermissionType.VideoCapture) != 0) capabilities.Add(SitePermission.Camera);
        using var main = browser.MainFrame; var top = main.Url;
        Resolve(top, origin, (requested & ~supported) != 0 ? [] : capabilities.ToArray(), allow => { if (!browser.IsDisposed) callback.Continue(allow ? requested : MediaAccessPermissionType.None); }, callback);
        return true;
    }
    protected override bool OnShowPermissionPrompt(IWebBrowser view, IBrowser browser, ulong id, string origin, PermissionRequestType requested, IPermissionPromptCallback callback)
    {
        var supported = PermissionRequestType.Geolocation | PermissionRequestType.Notifications | PermissionRequestType.CameraStream | PermissionRequestType.MicStream;
        var permissions = new List<SitePermission>();
        if ((requested & PermissionRequestType.Geolocation) != 0) permissions.Add(SitePermission.Location);
        if ((requested & PermissionRequestType.Notifications) != 0) permissions.Add(SitePermission.Notifications);
        if ((requested & PermissionRequestType.CameraStream) != 0) permissions.Add(SitePermission.Camera);
        if ((requested & PermissionRequestType.MicStream) != 0) permissions.Add(SitePermission.Microphone);
        using var main = browser.MainFrame;
        Resolve(main.Url, origin, (requested & ~supported) != 0 ? [] : permissions.ToArray(), allow => { if (!browser.IsDisposed && prompts.TryGetValue(id, out var owner) && Volatile.Read(ref owner.Dismissed) == 0) callback.Continue(allow ? PermissionRequestResult.Accept : PermissionRequestResult.Deny); }, callback, id);
        return true;
    }
    protected override void OnDismissPermissionPrompt(IWebBrowser view, IBrowser browser, ulong id, PermissionRequestResult result) { if (prompts.TryGetValue(id, out var request)) { Interlocked.Exchange(ref request.Dismissed, 1); try { request.Token.Cancel(); } catch (ObjectDisposedException) { } } }
}
