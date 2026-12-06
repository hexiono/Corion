using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Text;
using System.Threading;
using CefSharp;
using CefSharp.Handler;

namespace Corion.Shell;

/// <summary>
/// Brave's native filter engine, with Corion's site/private policies and measured counters.
/// The previous eight-host matcher is a visibly degraded fallback if engine loading fails.
/// </summary>
public sealed class TrackerProtection : IDisposable
{
    internal BraveAdblockService Engine { get; } = new();
    public TrackerProtection() => Engine.StatusChanged += NotifyStateChanged;
    public void Dispose() { Engine.StatusChanged -= NotifyStateChanged; Engine.Dispose(); Stats.Dispose(); }
    // Deliberately limited to recognizable analytics and advertising tracker hosts.
    // Exact hosts and their subdomains match; URL text and lookalike names do not.
    private static readonly string[] TrackerDomains =
    [
        "doubleclick.net",
        "google-analytics.com",
        "googlesyndication.com",
        "scorecardresearch.com",
        "quantserve.com",
        "hotjar.com",
        "hotjar.io",
        "clarity.ms"
    ];

    private long blockedCount;
    private int strictBlocking;
    public bool StrictBlocking
    {
        get => Volatile.Read(ref strictBlocking) != 0;
        set { if (Interlocked.Exchange(ref strictBlocking, value ? 1 : 0) != (value ? 1 : 0)) NotifyStateChanged(); }
    }
    private readonly ShieldPreferencesStore sitePreferences = new();
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, bool>> privateSitePreferences = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, long> siteBlockedCounts = new(StringComparer.Ordinal);

    /// <summary>
    /// Persisted default policy for exact HTTP/S hosts without a saved choice.
    /// Enabled when no default is saved; explicit host choices override this value,
    /// including hosts enabled while the default is off. A successful change applies
    /// to subsequent requests in all browsers sharing this instance. Saving failures
    /// throw and leave the active policy unchanged.
    /// </summary>
    public bool IsEnabled
    {
        get => sitePreferences.GetEnabled(ShieldPreferencesStore.DefaultPolicyKey);
        set
        {
            sitePreferences.SetEnabled(ShieldPreferencesStore.DefaultPolicyKey, value);
            NotifyStateChanged();
        }
    }

    /// <summary>
    /// Number of requests actually cancelled by this instance during this session.
    /// Bytes and loading time saved are unknown and are not estimated from this count.
    /// </summary>
    internal ShieldStats Stats { get; } = new();
    public long BlockedCount => Interlocked.Read(ref blockedCount);

    /// <summary>
    /// The error from loading the saved default and site choices, if any. Unknown
    /// choices use the enabled default until a successful save can read and preserve
    /// the existing file; saving retries that read before writing.
    /// </summary>
    public Exception? SitePreferencesLoadError => sitePreferences.LoadError;

    /// <summary>
    /// Returns the exact normalized HTTP/S hostname, with ports ignored. DNS names
    /// use lowercase IDN ASCII form and have no trailing dot. Internal schemes,
    /// blank addresses and local files have no site key.
    /// </summary>
    public static string? GetSiteKey(string? address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            return null;

        if (uri.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6)
            return IPAddress.TryParse(uri.Host.Trim('[', ']'), out var ip)
                ? ip.ToString().ToLowerInvariant() : null;

        if (uri.HostNameType != UriHostNameType.Dns)
            return null;

        try
        {
            var host = uri.IdnHost.TrimEnd('.').ToLowerInvariant();
            return host.Length == 0 ? null : host;
        }
        catch (UriFormatException)
        {
            return null;
        }
    }

    /// <summary>
    /// Returns this exact host's saved choice, or the persisted IsEnabled default
    /// when it has no choice. A private session's in-memory choice takes priority
    /// over saved host choices. Non-web addresses return false.
    /// </summary>
    public bool GetSiteProtectionEnabled(string? address, string? privateSessionId = null) =>
        GetSiteKey(address) is { } host && IsSiteEnabled(host, privateSessionId);

    /// <summary>
    /// Persists an explicit choice for this exact hostname. Enabling protection
    /// applies network/cosmetic filters; it does not block the top-level page.
    /// Throws for a non-web address or a persistence failure and leaves the new
    /// choice inactive if saving fails. Supplying a private session ID keeps the
    /// choice only in memory, isolated from normal tabs and other private tabs.
    /// </summary>
    public void SetSiteProtectionEnabled(string? address, bool enabled, string? privateSessionId = null)
    {
        var host = GetSiteKey(address) ??
            throw new ArgumentException("Site protection requires an HTTP or HTTPS address.", nameof(address));
        if (privateSessionId is not null)
            privateSitePreferences.GetOrAdd(privateSessionId,
                static _ => new ConcurrentDictionary<string, bool>(StringComparer.Ordinal))[host] = enabled;
        else
            sitePreferences.SetEnabled(host, enabled);
        NotifyStateChanged();
    }

    /// <summary>Discard a closed private session's in-memory site choices.</summary>
    public void ClearPrivateSession(string sessionId)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        Stats.ForgetPrivate(sessionId);
        if (privateSitePreferences.TryRemove(sessionId, out _))
            NotifyStateChanged();
    }

    /// <summary>
    /// Number of requests actually cancelled for this exact top-level hostname
    /// during this session, across its tabs and navigations. This is a request
    /// total, not a number of distinct tracker hosts.
    /// </summary>
    public long GetSiteBlockedCount(string? address) =>
        GetSiteKey(address) is { } host && siteBlockedCounts.TryGetValue(host, out var count) ? count : 0;

    /// <summary>
    /// Raised when the toggle or count changes, on the thread making the change.
    /// Requests raise this on the CEF IO thread; UI subscribers must dispatch themselves.
    /// </summary>
    public event Action? StateChanged;

    public RequestHandler CreateRequestHandler(string? privateSessionId = null, Action? navigationStarting = null,
        Func<string, TransitionType, bool>? cancelNavigation = null,
        Action<string, TransitionType, bool, bool>? navigationObserved = null,
        Action<int, string, string>? downloadObserved = null,
        Func<string, Task>? prepareMainDocument = null,
        Func<string, WindowOpenDisposition, bool, bool>? openUrlFromTab = null, Action<CefTerminationStatus, int, string>? pageEnded = null,
        Func<string, bool, string, int, IAuthCallback, bool>? signIn = null) =>
        new TrackerRequestHandler(this, privateSessionId, navigationStarting, cancelNavigation, navigationObserved, downloadObserved, prepareMainDocument, openUrlFromTab, pageEnded, signIn);

    internal string? PrepareIconRequest(string address, string pageAddress, string? privateSessionId)
    {
        if (!TryGetPublicWebHost(pageAddress, out var pageHost) || !TryGetPublicWebHost(address, out var targetHost) ||
            !IsSiteEnabled(pageHost, privateSessionId)) return address;
        if (Engine.IsReady)
        {
            var result = Engine.Check(address, pageAddress, "image", "GET");
            if (result.Error is not null || !IsSiteEnabled(pageHost, privateSessionId)) return address;
            if (result.Matched)
            {
                RecordBlockedRequest(pageHost, targetHost, privateSessionId);
                return null;
            }
            if (StrictBlocking && result.RewrittenUrl is { } rewritten &&
                Uri.TryCreate(address, UriKind.Absolute, out var original) &&
                Uri.TryCreate(rewritten, UriKind.Absolute, out var revised) && original.Scheme == revised.Scheme &&
                original.IdnHost == revised.IdnHost && original.Port == revised.Port &&
                original.AbsolutePath == revised.AbsolutePath && original.UserInfo == revised.UserInfo &&
                original.Fragment == revised.Fragment) return rewritten;
            return address;
        }
        if (!TrackerDomains.Any(domain => IsHostWithin(targetHost, domain) && !IsHostWithin(pageHost, domain))) return address;
        RecordBlockedRequest(pageHost, targetHost, privateSessionId);
        return null;
    }

    private void RecordBlockedRequest(string pageHost, string targetHost, string? privateSessionId)
    {
        Stats.Record(pageHost, targetHost, privateSessionId);
        siteBlockedCounts.AddOrUpdate(pageHost, 1, static (_, count) => count + 1);
        Interlocked.Increment(ref blockedCount);
        NotifyStateChanged();
    }

    private void NotifyStateChanged()
    {
        var handlers = StateChanged;
        if (handlers is null)
            return;

        foreach (Action handler in handlers.GetInvocationList())
        {
            try
            {
                handler();
            }
            catch (Exception error)
            {
                // An observer must not turn a cancelled request into a callback
                // failure or make a successfully saved choice look like a failure.
                Trace.TraceError("Shield state observer failed: {0}", error);
            }
        }
    }

    private bool IsSiteEnabled(string pageHost, string? privateSessionId)
    {
        if (PageRescue.SkipsShield(pageHost)) return false;
        if (privateSessionId is not null && privateSitePreferences.TryGetValue(privateSessionId, out var choices) &&
            choices.TryGetValue(pageHost, out var enabled))
            return enabled;
        return sitePreferences.GetEnabled(pageHost, IsEnabled);
    }

    private static bool IsHostWithin(string host, string domain) =>
        host.Equals(domain, StringComparison.OrdinalIgnoreCase) ||
        host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase);

    private static bool TryGetPublicWebHost(string? address, out string host)
    {
        host = string.Empty;
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            uri.HostNameType != UriHostNameType.Dns)
            return false;

        host = GetSiteKey(address) ?? string.Empty;
        // Local files, internal schemes, loopback/IP pages and intranet names are exempt.
        // IP-based pages are conservatively exempt even when the IP is public.
        return host.Contains('.') && !IPAddress.TryParse(host, out _) &&
            !IsHostWithin(host, "localhost") && !IsHostWithin(host, "local") &&
            !IsHostWithin(host, "internal") && !IsHostWithin(host, "lan") &&
            !IsHostWithin(host, "home.arpa");
    }

    private static bool IsMainDocument(ResourceType type) => type is
        ResourceType.MainFrame or ResourceType.NavigationPreLoadMainFrame;

    private static bool TryGetPageContext(IFrame frame, out string address, out string host, out string source)
    {
        address = source = string.Empty;
        host = string.Empty;
        // BrowserCore can be disposed on another thread while a tab closes. The
        // callback's frame owns a separate browser wrapper for this short scope.
        // Do not retain or dispose that cached wrapper: the frame owns it.
        try
        {
            if (frame is null || frame.IsDisposed || !frame.IsValid)
                return false;

            var sourceBrowser = frame.Browser;
            if (sourceBrowser is null || !sourceBrowser.IsValid)
                return false;

            using var mainFrame = sourceBrowser.MainFrame;
            if (mainFrame is null || !mainFrame.IsValid || !TryGetPublicWebHost(mainFrame.Url, out host)) return false;
            address = mainFrame.Url;
            source = TryGetPublicWebHost(frame.Url, out _) ? frame.Url : address;
            return true;
        }
        catch (Exception)
        {
            // CefSharp throws a plain Exception if a frame becomes invalid between
            // IsValid and Url during navigation/close. Missing context is allowed.
            return false;
        }
    }

    private sealed class TrackerRequestHandler(TrackerProtection protection, string? privateSessionId,
        Action? navigationStarting, Func<string, TransitionType, bool>? cancelNavigation,
        Action<string, TransitionType, bool, bool>? navigationObserved, Action<int, string, string>? downloadObserved,
        Func<string, Task>? prepareMainDocument, Func<string, WindowOpenDisposition, bool, bool>? openUrlFromTab = null,
        Action<CefTerminationStatus, int, string>? pageEnded = null, Func<string, bool, string, int, IAuthCallback, bool>? signIn = null) : RequestHandler
    {
        // HTTP Basic/Digest and proxy sign-in (Corion-UI issue 111). Without a handler the challenge is refused.
        protected override bool GetAuthCredentials(IWebBrowser chromiumWebBrowser, IBrowser browser, string originUrl, bool isProxy,
            string host, int port, string realm, string scheme, IAuthCallback callback) =>
            signIn?.Invoke(originUrl ?? "", isProxy, host ?? "", port, callback) ?? false;

        protected override void OnRenderProcessTerminated(IWebBrowser chromiumWebBrowser, IBrowser browser, CefTerminationStatus status, int errorCode, string errorMessage) =>
            pageEnded?.Invoke(status, errorCode, errorMessage ?? "");

        private readonly string? privateContextId = privateSessionId;

        // Ctrl+click, Ctrl+Shift+click, middle-click and Ctrl+U arrive here, not in
        // OnBeforePopup. Unhandled, Chromium opened its own bare window (QA COR-012).
        protected override bool OnOpenUrlFromTab(IWebBrowser chromiumWebBrowser, IBrowser browser, IFrame frame,
            string targetUrl, WindowOpenDisposition targetDisposition, bool userGesture) =>
            openUrlFromTab?.Invoke(targetUrl, targetDisposition, userGesture) ?? false;

        protected override bool OnBeforeBrowse(IWebBrowser chromiumWebBrowser, IBrowser browser,
            IFrame frame, IRequest request, bool userGesture, bool isRedirect)
        {
            // A cancelled refresh must not invalidate the current document's
            // identity or start a new presentation/loading cycle.
            if (frame.IsMain && cancelNavigation?.Invoke(request.Url, request.TransitionType) == true) return true;
            // Establish identity synchronously on CEF's UI thread, before WPF
            // processes FrameLoadStart/error notifications for this navigation.
            // A popup window (Corion-UI issue 110) shares these handlers but is not the tab's page.
            if (frame.IsMain && !browser.IsPopup)
            {
                navigationStarting?.Invoke();
                navigationObserved?.Invoke(request.Url, request.TransitionType, isRedirect, userGesture);
            }
            return false;
        }

        protected override IResourceRequestHandler? GetResourceRequestHandler(
            IWebBrowser chromiumWebBrowser, IBrowser browser, IFrame frame, IRequest request,
            bool isNavigation, bool isDownload, string requestInitiator, ref bool disableDefaultHandling)
        {
            if (isDownload) downloadObserved?.Invoke(browser.Identifier, request.Url, requestInitiator);
            // Fetch observation attaches after the initial navigation has begun.
            // Hold that document asynchronously at CEF's resource boundary so
            // its document-start scripts are registered before HTML executes.
            if (!isDownload && !browser.IsPopup && IsMainDocument(request.ResourceType) && prepareMainDocument is not null &&
                TryGetPublicWebHost(request.Url, out _) && protection.GetSiteProtectionEnabled(request.Url, privateContextId))
                return new MainDocumentRequestHandler(prepareMainDocument, request.Url);
            // Preserve top-level visits/downloads; ad iframe documents are filterable.
            // frame.IsMain alone is insufficient: a script can load in the main frame.
            var embeddedDocument = request.ResourceType is
                ResourceType.SubFrame or ResourceType.NavigationPreLoadSubFrame;
            if ((isNavigation && !embeddedDocument) || isDownload || IsMainDocument(request.ResourceType) ||
                !TryGetPageContext(frame, out var pageAddress, out var pageHost, out var sourceAddress) || !protection.IsSiteEnabled(pageHost, privateContextId))
                return null;

            return new TrackerResourceRequestHandler(protection, pageHost, sourceAddress, privateContextId);
        }
    }

    private sealed class MainDocumentRequestHandler(Func<string, Task> prepare, string address) : ResourceRequestHandler
    {
        protected override CefReturnValue OnBeforeResourceLoad(IWebBrowser chromiumWebBrowser, IBrowser browser,
            IFrame frame, IRequest request, IRequestCallback callback)
        {
            // Retain only the asynchronous callback, never browser/frame/request
            // wrappers. No WPF or CEF message thread waits for initialization.
            // Start on this ordered callback before queuing a worker: preparation
            // captures the native navigation revision before a newer visit starts.
            Task preparation;
            try { preparation = prepare(address); }
            catch (Exception error)
            {
                callback.Dispose();
                Trace.TraceWarning("Shield document preparation failed open: {0}", error.Message);
                return CefReturnValue.Continue;
            }
            _ = Task.Run(async () =>
            {
                StartupTrace.Mark("shield: main document held");
                try { await preparation.WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false); }
                catch (Exception error) { Trace.TraceWarning("Shield document preparation failed open: {0}", error.Message); }
                finally
                {
                    StartupTrace.Mark("shield: main document released");
                    using (callback)
                    {
                        try { if (!callback.IsDisposed) callback.Continue(allow: true); }
                        catch (Exception) { /* Closing the browser can invalidate the callback. */ }
                    }
                }
            });
            return CefReturnValue.ContinueAsync;
        }
    }

    private sealed class TrackerResourceRequestHandler(
        TrackerProtection protection, string pageHost, string sourceAddress, string? privateSessionId) : ResourceRequestHandler
    {
        private readonly string? privateContextId = privateSessionId;
        private IResourceHandler? replacement;

        protected override IResourceHandler? GetResourceHandler(IWebBrowser chromiumWebBrowser, IBrowser browser, IFrame frame, IRequest request)
        {
            var handler = replacement; replacement = null; return handler;
        }

        // Ads in a YouTube embed on another site (Reddit): its player answer loses the ad lists. See YouTubeEmbedAds.
        protected override IResponseFilter? GetResourceResponseFilter(IWebBrowser chromiumWebBrowser, IBrowser browser,
            IFrame frame, IRequest request, IResponse response) =>
            response.StatusCode == 200 && protection.IsSiteEnabled(pageHost, privateContextId) && YouTubeEmbedAds.Applies(request.Url, pageHost)
                ? new YouTubeEmbedAds.AdFilter(request.Url) : null;

        protected override CefReturnValue OnBeforeResourceLoad(
            IWebBrowser chromiumWebBrowser, IBrowser browser, IFrame frame,
            IRequest request, IRequestCallback callback)
        {
            // Disposing the callback also disposes CefSharp's request/frame wrappers.
            // Keep it alive until after the request has been read and a result chosen.
            using var callbackScope = callback;
            if (!protection.IsSiteEnabled(pageHost, privateContextId) || IsMainDocument(request.ResourceType) ||
                !TryGetPublicWebHost(request.Url, out var targetHost))
                return CefReturnValue.Continue;

            if (protection.Engine.IsReady)
            {
                var result = protection.Engine.Check(request.Url, sourceAddress, RequestType(request.ResourceType), request.Method);
                // should_block() already incorporates exceptions and $important.
                if (result.Error is not null || !protection.IsSiteEnabled(pageHost, privateContextId)) return CefReturnValue.Continue;
                if (result.Matched)
                {
                    if (result.Redirect is { } redirect) replacement = ReplacementResource(redirect);
                    protection.RecordBlockedRequest(pageHost, targetHost, privateContextId);
                    return replacement is null ? CefReturnValue.Cancel : CefReturnValue.Continue;
                }
                // $removeparam never changes origin/path/method or creates a new endpoint.
                if (protection.StrictBlocking && result.RewrittenUrl is { } rewritten && Uri.TryCreate(request.Url, UriKind.Absolute, out var original) &&
                    Uri.TryCreate(rewritten, UriKind.Absolute, out var revised) && original.Scheme == revised.Scheme &&
                    original.IdnHost == revised.IdnHost && original.Port == revised.Port && original.AbsolutePath == revised.AbsolutePath &&
                    original.UserInfo == revised.UserInfo && original.Fragment == revised.Fragment)
                    request.Url = rewritten;
                return CefReturnValue.Continue;
            }

            foreach (var domain in TrackerDomains)
            {
                // Third-party status is relative to the top-level page, including
                // subresources requested from a third-party iframe. Unknown origins
                // are allowed by GetResourceRequestHandler rather than guessed.
                if (!IsHostWithin(targetHost, domain) || IsHostWithin(pageHost, domain))
                    continue;

                if (!protection.IsSiteEnabled(pageHost, privateContextId))
                    return CefReturnValue.Continue;

                protection.RecordBlockedRequest(pageHost, targetHost, privateContextId);
                return CefReturnValue.Cancel;
            }

            return CefReturnValue.Continue;
        }

        private static IResourceHandler? ReplacementResource(string data)
        {
            if (!data.StartsWith("data:", StringComparison.Ordinal) || data.Length > 4 * 1024 * 1024) return null;
            var comma = data.IndexOf(',');
            if (comma < 5) return null;
            var header = data[5..comma];
            var mime = header.Split(';')[0];
            if (string.IsNullOrWhiteSpace(mime) || mime.Contains('\r') || mime.Contains('\n')) return null;
            try
            {
                var bytes = header.EndsWith(";base64", StringComparison.OrdinalIgnoreCase)
                    ? Convert.FromBase64String(data[(comma + 1)..])
                    : Encoding.UTF8.GetBytes(Uri.UnescapeDataString(data[(comma + 1)..]));
                return ResourceHandler.FromByteArray(bytes, mime);
            }
            catch (Exception error) when (error is FormatException or UriFormatException) { return null; }
        }

        private static string RequestType(ResourceType type) => type switch
        {
            ResourceType.SubFrame or ResourceType.NavigationPreLoadSubFrame => "subdocument",
            ResourceType.Script or ResourceType.Worker or ResourceType.SharedWorker or ResourceType.ServiceWorker => "script",
            ResourceType.Stylesheet => "stylesheet",
            ResourceType.Image or ResourceType.Favicon => "image",
            ResourceType.FontResource => "font",
            ResourceType.Media => "media",
            ResourceType.Xhr => "xmlhttprequest",
            ResourceType.Ping => "ping",
            ResourceType.Object or ResourceType.PluginResource => "object",
            ResourceType.CspReport => "csp_report",
            _ => "other"
        };
    }
}

/// <summary>
/// Sites whose page Chromium killed ("Aw, Snap", bad message) in this session. First they load without Shield's page
/// scripts, then without Shield; so one clash does not leave a site unusable. Memory only, by exact host.
/// </summary>
internal static class PageRescue
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> levels = new(StringComparer.Ordinal);
    internal static int Level(string? address) => TrackerProtection.GetSiteKey(address) is { } host && levels.TryGetValue(host, out var level) ? level : 0;
    internal static int Worse(string? address) => TrackerProtection.GetSiteKey(address) is { } host ? levels.AddOrUpdate(host, 1, static (_, level) => level + 1) : 99;
    internal static bool SkipsScripts(string? address) => !levels.IsEmpty && Level(address) >= 1;
    internal static bool SkipsShield(string host) => !levels.IsEmpty && levels.TryGetValue(host, out var level) && level >= 2;
    /// <summary>Self-checks only: the rescue test crashes example.com on purpose and must not leave it without Shield.</summary>
    internal static void Forget(string? address) { if (TrackerProtection.GetSiteKey(address) is { } host) levels.TryRemove(host, out _); }
}
