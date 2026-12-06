using System.Collections.Concurrent;
using CefSharp;
using CefSharp.Wpf.HwndHost;

namespace Corion.Shell;

/// <summary>
/// A tab's history identity and browsing-context lease. Normal tabs share the
/// factory's persistent context; private tabs own independent RAM-only contexts.
/// </summary>
public sealed class TabSession : IDisposable
{
    private static readonly TimeSpan RuntimeClearTimeout = TimeSpan.FromSeconds(15);
    private readonly ConcurrentDictionary<string, byte> visitedOrigins = new(StringComparer.Ordinal);
    private readonly Action releaseOwnership;
    private readonly Func<Task> deleteCacheDirectory;
    private readonly object disposalGate = new();
    private readonly SemaphoreSlim deletionGate = new(1, 1);
    private int disposed;

    internal TabSession(string sessionId, bool isPrivate, bool isSharedProfile, string? cacheDirectory,
        IRequestContext context, Action releaseOwnership, Func<Task> deleteCacheDirectory)
    {
        SessionId = sessionId;
        IsPrivate = isPrivate;
        IsSharedProfile = isSharedProfile;
        CacheDirectory = cacheDirectory;
        Context = context;
        this.releaseOwnership = releaseOwnership;
        this.deleteCacheDirectory = deleteCacheDirectory;
    }

    public string SessionId { get; }
    public bool IsPrivate { get; }
    public bool IsSharedProfile { get; }
    public string? CacheDirectory { get; }
    public IRequestContext Context { get; }
    public bool IsDisposed => Volatile.Read(ref disposed) != 0;

    /// <summary>Record HTTP origins as addresses or frames are visited.</summary>
    public void TrackAddress(string? address)
    {
        if (Uri.TryCreate(address, UriKind.Absolute, out var uri) &&
            (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            visitedOrigins.TryAdd(uri.GetLeftPart(UriPartial.Authority), 0);
    }

    /// <summary>
    /// Clear data while the browser still exists. Call on the WPF UI thread
    /// after stopping navigation. Afterwards close the browser, await its
    /// ILifeSpanHandler.OnBeforeClose signal, then call DisposeAndDeleteAsync.
    /// Deleting the owned profile after closure also removes data for embedded
    /// origins that were not seen by TrackAddress.
    /// </summary>
    public async Task ClearRuntimeDataAsync(ChromiumWebBrowser browser)
    {
        ArgumentNullException.ThrowIfNull(browser);
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        if (IsSharedProfile)
            throw new InvalidOperationException("Use site-specific clearing for a shared normal profile.");

        TrackAddress(browser.Address);
        var canClearStorage = browser.IsBrowserInitialized && !browser.IsDisposed;
        using var devTools = canClearStorage ? browser.GetDevToolsClient() : null;

        var operations = new List<Task> { ClearCookiesAsync(), ClearHttpCacheAsync() };
        if (devTools is not null)
        {
            foreach (var origin in visitedOrigins.Keys)
                operations.Add(devTools.Storage.ClearDataForOriginAsync(origin, "all")
                    .WaitObservedAsync(RuntimeClearTimeout));
        }
        await Task.WhenAll(operations).ConfigureAwait(false);
    }

    /// <summary>
    /// Clear the current HTTP(S) site's storage and matching cookies. This can
    /// sign the site out in other normal tabs. HTTP cache clearing is profile-wide;
    /// other sites' cookies/storage are retained. Internal pages have no web site.
    /// Call through a live browser in the same context, after navigation is
    /// stopped. A supplied site address may identify a different, dormant tab.
    /// </summary>
    public async Task ClearSiteDataAsync(ChromiumWebBrowser browser, string? siteAddress = null)
    {
        ArgumentNullException.ThrowIfNull(browser);
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        if (!browser.IsBrowserInitialized || browser.IsDisposed)
            throw new InvalidOperationException("The site must be loaded before its storage can be cleared.");
        var browserContext = browser.RequestContext;
        if (browserContext is null || (!ReferenceEquals(browserContext, Context) && !browserContext.IsSame(Context)))
            throw new InvalidOperationException("The renderer must use this tab's browsing profile.");
        if (!Uri.TryCreate(siteAddress ?? browser.Address, UriKind.Absolute, out var address) ||
            address.Scheme is not ("http" or "https")) return;

        var origin = address.GetLeftPart(UriPartial.Authority);
        using var devTools = browser.GetDevToolsClient();
        // Remove parent-domain cookies as well as host cookies. A plain
        // DeleteCookies(url, empty-name) deletes host cookies only.
        await ClearSiteCookiesAsync(address).ConfigureAwait(false);
        var response = await devTools.Storage.ClearDataForOriginAsync(origin, "all")
            .WaitObservedAsync(RuntimeClearTimeout).ConfigureAwait(false);
        if (!response.Success)
            throw new InvalidOperationException("The site's storage could not be cleared.");
        await ClearHttpCacheAsync().ConfigureAwait(false);
        await FlushCookiesAsync().ConfigureAwait(false);
    }

    private async Task ClearSiteCookiesAsync(Uri address)
    {
        using var cookieManager = await Context.GetCookieManagerAsync()
            .WaitObservedAsync(RuntimeClearTimeout).ConfigureAwait(false);
        if (cookieManager is null)
            throw new InvalidOperationException("The site's cookie store could not be opened.");
        // Select exact cookie records. Deleting by a root URL misses cookies
        // with another Path, Secure cookies on an HTTP page, and empty names.
        using var visitor = new SiteCookieDeleteVisitor(address.IdnHost);
        if (!cookieManager.VisitAllCookies(visitor))
            throw new InvalidOperationException("The site's cookies could not be inspected.");
        await visitor.Completion.WaitAsync(RuntimeClearTimeout).ConfigureAwait(false);
        if (!await cookieManager.FlushStoreAsync().WaitObservedAsync(RuntimeClearTimeout).ConfigureAwait(false))
            throw new InvalidOperationException("The site's cookie deletion could not be saved.");
    }

    private sealed class SiteCookieDeleteVisitor(string host) : ICookieVisitor
    {
        private readonly TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int disposed;
        public Task Completion => completion.Task;
        public bool Visit(Cookie cookie, int count, int total, ref bool deleteCookie)
        {
            deleteCookie = Volatile.Read(ref disposed) == 0 && CookieMatchesHost(cookie.Domain, host);
            return true;
        }
        // Native release occurs after visitation, including an empty store.
        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) == 0) completion.TrySetResult();
        }
    }

    private static bool CookieMatchesHost(string? cookieDomain, string host)
    {
        if (string.IsNullOrEmpty(cookieDomain)) return false;
        var domain = cookieDomain.TrimStart('.');
        return string.Equals(host, domain, StringComparison.OrdinalIgnoreCase) ||
            (cookieDomain.StartsWith('.') && host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase));
    }

    public Task FlushCookiesAsync()
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        return IsPrivate ? Task.CompletedTask : FlushContextCookiesAsync(Context);
    }

    internal static async Task FlushContextCookiesAsync(IRequestContext context, CancellationToken cancellationToken = default)
    {
        // GetCookieManagerAsync captures the caller's synchronization context
        // internally. Avoid it here: shutdown may await this operation
        // synchronously on WPF while the separate native CEF UI thread runs.
        cancellationToken.ThrowIfCancellationRequested();
        using var initialization = new TaskCompletionCallback();
        using var cookieManager = context.GetCookieManager(initialization);
        if (cookieManager is null || !await initialization.Task
            .WaitObservedAsync(RuntimeClearTimeout, cancellationToken).ConfigureAwait(false))
            throw new InvalidOperationException("Normal browsing cookies could not be saved to disk.");
        cancellationToken.ThrowIfCancellationRequested();
        if (!await cookieManager.FlushStoreAsync()
            .WaitObservedAsync(RuntimeClearTimeout, cancellationToken).ConfigureAwait(false))
            throw new InvalidOperationException("Normal browsing cookies could not be saved to disk.");
    }

    private async Task ClearCookiesAsync()
    {
        using var cookieManager = await Context.GetCookieManagerAsync()
            .WaitObservedAsync(RuntimeClearTimeout).ConfigureAwait(false);
        if (cookieManager is null)
            throw new InvalidOperationException("The tab's cookie store could not be opened.");

        var deleted = await cookieManager.DeleteCookiesAsync(url: string.Empty, name: string.Empty)
            .WaitObservedAsync(RuntimeClearTimeout).ConfigureAwait(false);
        if (deleted < 0)
            throw new InvalidOperationException("The tab's cookies could not be cleared.");
    }

    private async Task ClearHttpCacheAsync()
    {
        // CefSharp 152 exposes ClearHttpCache with a completion callback.
        using var callback = new TaskCompletionCallback();
        Context.ClearHttpCache(callback);
        if (!await callback.Task.WaitAsync(RuntimeClearTimeout).ConfigureAwait(false))
            throw new InvalidOperationException("The tab's HTTP cache could not be cleared.");
    }

    /// <summary>
    /// Release the context and remove its complete profile. The browser must
    /// already have reached OnBeforeClose. File IO and lock retries run away
    /// from the UI thread. A failed deletion throws and may be retried using
    /// this same instance; completion means the owned directory is absent.
    /// </summary>
    public async Task DisposeAndDeleteAsync()
    {
        if (IsSharedProfile)
            throw new InvalidOperationException("A normal tab cannot delete the shared browsing profile. Use site clearing or global browsing-data clearing.");
        await deletionGate.WaitAsync().ConfigureAwait(false);
        try
        {
            Dispose();
            if (CacheDirectory is not null)
                await deleteCacheDirectory().ConfigureAwait(false);
        }
        finally
        {
            deletionGate.Release();
        }
    }

    /// <summary>
    /// Release the lease after browser closure. Only private leases dispose
    /// their context; the shared normal context is owned by the factory.
    /// </summary>
    public void Dispose()
    {
        lock (disposalGate)
        {
            if (IsDisposed) return;
            if (!IsSharedProfile) Context.Dispose();
            Volatile.Write(ref disposed, 1);
            releaseOwnership();
        }
    }
}
