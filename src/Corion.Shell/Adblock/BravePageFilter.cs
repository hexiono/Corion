using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Text.Json;
using CefSharp;
using CefSharp.DevTools;
using CefSharp.DevTools.Fetch;
using CefSharp.DevTools.Page;
using CefSharp.DevTools.Runtime;
using CefSharp.Wpf.HwndHost;
using PageFrame = CefSharp.DevTools.Page.Frame;

namespace Corion.Shell;

/// <summary>
/// Per-browser Brave renderer filtering. Document requests are held while their
/// URL-scoped scripts are registered, so scriptlets run before author scripts.
/// No CefSharp frame/browser native wrapper is retained. A root CDP observer does
/// not certify coverage of out-of-process iframe targets; unknown frames and
/// unsupported procedural operators are allowed rather than guessed.
/// </summary>
internal sealed class BravePageFilter : IDisposable
{
    private const int MaximumDocuments = 64;
    private const int MaximumPendingDocuments = 32;
    private const int MaximumContexts = 256;
    private const int MaximumTokensPerMessage = 256;
    private const int MaximumTokensPerDocument = 16384;
    private const int MaximumPayloadLength = 96 * 1024;
    private readonly ChromiumWebBrowser browser;
    private readonly TrackerProtection protection;
    private readonly string? privateSessionId;
    private readonly object gate = new();
    private readonly CancellationTokenSource lifetime = new();
    private readonly SemaphoreSlim scriptGate = new(1, 1);
    private readonly ConcurrentDictionary<string, PausedDocument> paused = new(StringComparer.Ordinal);
    private readonly Dictionary<string, FrameState> frames = new(StringComparer.Ordinal);
    private readonly Dictionary<int, ContextState> contexts = new();
    private readonly Dictionary<string, DocumentState> documents = new(StringComparer.Ordinal);
    private readonly List<RegisteredScript> scripts = [];
    private readonly string worldName = "corion.brave.cosmetics." + Guid.NewGuid().ToString("N");
    private readonly string bindingName = "__corionBraveTokens_" + Guid.NewGuid().ToString("N");
    private readonly string receiverName = "__corionBraveStyles_" + Guid.NewGuid().ToString("N");
    private readonly string scriptletSentinel = "__corionBraveScriptlets_" + Guid.NewGuid().ToString("N");
    private DevToolsClient? client;
    private Task? initialization;
    private string mainFrameId = string.Empty;
    private string topUrl = string.Empty;
    private (string Url, long Generation, string FrameId, string? LoaderId)? mainDocumentCoverage;
    private long navigationGeneration;
    private int cleanupStarted;
    private bool mainNavigationPending;
    private bool disposed;
    private bool ready;

    public BravePageFilter(ChromiumWebBrowser browser, TrackerProtection protection, string? privateSessionId)
    {
        this.browser = browser;
        this.protection = protection;
        this.privateSessionId = privateSessionId;
    }

    internal bool IsReady { get { lock (gate) return ready && !disposed; } }
    internal bool HasCurrentDocumentFilters
    {
        get
        {
            lock (gate) return ready && !disposed && mainDocumentCoverage is { } coverage &&
                coverage.Url == topUrl && coverage.Generation == navigationGeneration &&
                !string.IsNullOrEmpty(coverage.LoaderId) && coverage.FrameId == mainFrameId &&
                frames.TryGetValue(coverage.FrameId, out var frame) && frame.LoaderId == coverage.LoaderId;
        }
    }

    public Task InitializeAsync()
    {
        // Benchmarks only: CORION_BENCH_OFF=shieldpage leaves Shield's in-page part off (network blocking stays).
        if (BenchSwitches.Off("shieldpage")) return Task.CompletedTask;
        lock (gate) return initialization ??= InitializeCoreAsync();
    }

    internal async Task PrepareMainDocumentAsync(string address)
    {
        // Captured synchronously on the ordered resource callback, not after an
        // await or on a worker. A superseded cold navigation cannot retire the
        // scripts belonging to the newer visit, even when setup completes late.
        var view = browser as TabWebBrowser;
        var navigationVersion = view?.NativeNavigationVersion;
        bool NavigationIsCurrent() => view is null || view.NativeNavigationVersion == navigationVersion;
        var url = DocumentUrl(address);
        if (!IsPublicWebAddress(url) || !protection.GetSiteProtectionEnabled(url, privateSessionId) || PageRescue.SkipsScripts(url)) return;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            // Initialization starts on WPF's dispatcher, matching normal tab
            // startup. The caller is an asynchronous CEF resource callback.
            var initialization = await browser.Dispatcher.InvokeAsync(InitializeAsync).Task.WaitObservedAsync(timeout.Token).ConfigureAwait(false);
            // The first document of a fresh view (startup, link opened in a new tab): setup's Runtime.enable needs
            // this very document's renderer, which only starts once the request is let go, so waiting here only
            // ran into the 2 s timeout and then loaded without these scripts anyway (traced 29 Nov 2026: BBC first
            // byte 2.2 s vs Chrome 0.2 s at startup). Let it go now; network blocking already works for it.
            if (!initialization.IsCompleted) { StartupTrace.Mark("filter: first document not held"); return; }
            await initialization.WaitObservedAsync(timeout.Token).ConfigureAwait(false);
            DevToolsClient? observer;
            PausedDocument document;
            lock (gate)
            {
                if (!ready || disposed || !NavigationIsCurrent() || string.IsNullOrEmpty(mainFrameId) ||
                    !frames.TryGetValue(mainFrameId, out var frame)) return;
                // Fetch may already have prepared this same native request.
                if (mainNavigationPending && mainDocumentCoverage is { } coverage && coverage.Url == url &&
                    coverage.Generation == navigationGeneration && coverage.FrameId == mainFrameId) return;
                observer = client;
                topUrl = url;
                navigationGeneration++;
                mainNavigationPending = true;
                mainDocumentCoverage = null;
                documents.Clear();
                contexts.Clear();
                frames[mainFrameId] = frame with { Url = url };
                document = new(string.Empty, mainFrameId, url)
                {
                    Main = true, Eligible = true, TopUrl = url, Generation = navigationGeneration,
                    NavigationIsCurrent = NavigationIsCurrent
                };
            }
            if (observer is not null)
                await ProcessDocumentAsync(observer, document, intercepted: false, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (OperationCanceledException) { Trace.TraceWarning("Shield initial document preparation timed out; navigation continued."); }
    }

    private async Task InitializeCoreAsync()
    {
        // First navigation starts immediately; attach to its live renderer
        // rather than requiring an unused empty initialization document.
        if (browser.IsDisposed || !browser.IsBrowserInitialized) return;
        DevToolsClient? observer = null;
        var acquired = false;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            StartupTrace.Mark("filter: init core start");
            await protection.Engine.Initialization.WaitAsync(timeout.Token).ConfigureAwait(false);
            StartupTrace.Mark("filter: engine ready");
            if (!protection.Engine.IsReady || timeout.IsCancellationRequested) return;
            await scriptGate.WaitAsync(timeout.Token).ConfigureAwait(false);
            acquired = true;
            timeout.Token.ThrowIfCancellationRequested();
            observer = browser.GetDevToolsClient();
            lock (gate)
            {
                if (disposed) { observer.Dispose(); return; }
                client = observer;
            }
            observer.Page.FrameAttached += FrameAttached;
            observer.Page.FrameDetached += FrameDetached;
            observer.Page.FrameNavigated += FrameNavigated;
            observer.Runtime.ExecutionContextCreated += ExecutionContextCreated;
            observer.Runtime.ExecutionContextDestroyed += ExecutionContextDestroyed;
            observer.Runtime.ExecutionContextsCleared += ExecutionContextsCleared;
            observer.Runtime.BindingCalled += BindingCalled;
            observer.Fetch.RequestPaused += RequestPaused;
            observer.DevToolsEventError += ObservationFailed;
            timeout.Token.ThrowIfCancellationRequested();
            // Each setup command is safe to repeat, so a DevTools numbering mismatch (see DevToolsMessageIds) is
            // healed and the command sent again instead of leaving this tab without Shield.
            var core = browser.IsDisposed ? null : browser.GetBrowser();
            var page = await DevToolsMessageIds.SendAsync(core, () => observer.Page.EnableAsync().WaitObservedAsync(timeout.Token)).ConfigureAwait(false);
            StartupTrace.Mark("filter: Page.enable done");
            if (!page.Success) throw new InvalidOperationException("CDP page observation unavailable.");
            timeout.Token.ThrowIfCancellationRequested();
            var tree = await DevToolsMessageIds.SendAsync(core, () => observer.Page.GetFrameTreeAsync().WaitObservedAsync(timeout.Token)).ConfigureAwait(false);
            lock (gate) ObserveFrameTree(tree.FrameTree);
            timeout.Token.ThrowIfCancellationRequested();
            var runtime = await DevToolsMessageIds.SendAsync(core, () => observer.Runtime.EnableAsync().WaitObservedAsync(timeout.Token)).ConfigureAwait(false);
            StartupTrace.Mark("filter: Runtime.enable done");
            if (!runtime.Success) throw new InvalidOperationException("CDP execution context observation unavailable.");
            timeout.Token.ThrowIfCancellationRequested();
            var binding = await DevToolsMessageIds.SendAsync(core, () => observer.Runtime.AddBindingAsync(bindingName, executionContextName: worldName)
                .WaitObservedAsync(timeout.Token)).ConfigureAwait(false);
            if (!binding.Success) throw new InvalidOperationException("CDP selector binding unavailable.");
            timeout.Token.ThrowIfCancellationRequested();
            // Request-stage interception is intentional: FrameLoadEnd and
            // runImmediately cannot make scriptlets precede page author scripts.
            var fetch = await DevToolsMessageIds.SendAsync(core, () => observer.Fetch.EnableAsync([
                new RequestPattern { UrlPattern = "http://*", ResourceType = CefSharp.DevTools.Network.ResourceType.Document, RequestStage = RequestStage.Request },
                new RequestPattern { UrlPattern = "https://*", ResourceType = CefSharp.DevTools.Network.ResourceType.Document, RequestStage = RequestStage.Request }
            ], handleAuthRequests: false).WaitObservedAsync(timeout.Token)).ConfigureAwait(false);
            if (!fetch.Success) throw new InvalidOperationException("CDP document interception unavailable.");
            lock (gate) ready = !disposed && !timeout.IsCancellationRequested;
            StartupTrace.Mark("filter: ready");
        }
        catch (Exception error)
        {
            Trace.TraceWarning("Brave renderer filtering unavailable: {0}", error.Message);
            lock (gate) ready = false;
            if (acquired) { scriptGate.Release(); acquired = false; }
            if (observer is not null) await CleanupObserverAsync(observer).ConfigureAwait(false);
        }
        finally { if (acquired) scriptGate.Release(); }
    }

    // These records hold managed CDP values only, never IFrame/IBrowser objects.
    private sealed record FrameState(string? ParentId, string Url, string LoaderId);
    private sealed record RegisteredScript(string Identifier, string Url);
    private sealed record DocumentState(string Url, string TopUrl, long Generation, DateTimeOffset? EngineUpdated, CosmeticRules Rules);
    private sealed class ContextState(string frameId, string uniqueId)
    {
        internal string FrameId { get; } = frameId;
        internal string UniqueId { get; } = uniqueId;
        internal HashSet<string> Classes { get; } = new(StringComparer.Ordinal);
        internal HashSet<string> Ids { get; } = new(StringComparer.Ordinal);
        internal long LastSequence;
        internal int Busy;
    }
    private sealed class PausedDocument(string requestId, string frameId, string url)
    {
        internal string RequestId { get; } = requestId;
        internal string FrameId { get; } = frameId;
        internal string Url { get; } = url;
        internal string TopUrl = string.Empty;
        internal long Generation;
        internal bool Main;
        internal bool Eligible;
        internal Func<bool>? NavigationIsCurrent;
        internal int Continued;
    }

    private void ObserveFrameTree(FrameTree tree)
    {
        ObserveFrame(tree.Frame);
        if (tree.ChildFrames is not null)
            foreach (var child in tree.ChildFrames) ObserveFrameTree(child);
    }

    private void ObserveFrame(PageFrame frame)
    {
        if (!frames.ContainsKey(frame.Id) && frames.Count >= MaximumContexts && !string.IsNullOrEmpty(frame.ParentId)) return;
        frames[frame.Id] = new(frame.ParentId, DocumentUrl(frame.Url), frame.LoaderId);
        if (string.IsNullOrEmpty(frame.ParentId))
        {
            mainFrameId = frame.Id;
            topUrl = DocumentUrl(frame.Url);
        }
    }

    private void FrameAttached(object? sender, FrameAttachedEventArgs e)
    {
        lock (gate)
        {
            if (disposed || frames.Count >= MaximumContexts) return;
            frames.TryAdd(e.FrameId, new(e.ParentFrameId, string.Empty, string.Empty));
        }
    }

    private void FrameNavigated(object? sender, FrameNavigatedEventArgs e)
    {
        lock (gate)
        {
            if (disposed) return;
            foreach (var id in contexts.Where(pair => pair.Value.FrameId == e.Frame.Id).Select(pair => pair.Key).ToArray())
                contexts.Remove(id);
            ObserveFrame(e.Frame);
            if (e.Frame.Id == mainFrameId)
            {
                // Bind successful request-stage installation to this actual
                // document. BFCache/unintercepted commits cannot reuse a later
                // filtered document's status, even when its URL is identical.
                if (e.Type == NavigationType.Navigation && mainNavigationPending && mainDocumentCoverage is { } coverage &&
                    coverage.FrameId == e.Frame.Id && coverage.Url == topUrl &&
                    coverage.Generation == navigationGeneration)
                    mainDocumentCoverage = coverage with { LoaderId = e.Frame.LoaderId };
                else mainDocumentCoverage = null;
                mainNavigationPending = false;
            }
        }
    }

    private void FrameDetached(object? sender, FrameDetachedEventArgs e)
    {
        lock (gate)
        {
            var removed = new HashSet<string>(StringComparer.Ordinal) { e.FrameId };
            // Descendants can detach without their own event when a subtree goes.
            for (var changed = true; changed;)
            {
                changed = false;
                foreach (var pair in frames)
                    if (pair.Value.ParentId is { } parent && removed.Contains(parent) && removed.Add(pair.Key)) changed = true;
            }
            foreach (var frame in removed) frames.Remove(frame);
            foreach (var id in contexts.Where(pair => removed.Contains(pair.Value.FrameId)).Select(pair => pair.Key).ToArray())
                contexts.Remove(id);
        }
    }

    private void ExecutionContextCreated(object? sender, ExecutionContextCreatedEventArgs e)
    {
        if (e.Context.Name != worldName || string.IsNullOrEmpty(e.Context.UniqueId)) return;
        try
        {
            var aux = JsonSerializer.SerializeToElement(e.Context.AuxData);
            if (!aux.TryGetProperty("frameId", out var frame) || frame.ValueKind != JsonValueKind.String) return;
            var frameId = frame.GetString();
            if (string.IsNullOrEmpty(frameId)) return;
            lock (gate)
            {
                if (disposed || contexts.Count >= MaximumContexts || !frames.ContainsKey(frameId)) return;
                contexts[e.Context.Id] = new(frameId, e.Context.UniqueId);
            }
        }
        catch (Exception) { /* An unknown execution context never receives styles. */ }
    }

    private void ExecutionContextDestroyed(object? sender, ExecutionContextDestroyedEventArgs e)
    {
        lock (gate) contexts.Remove(e.ExecutionContextId);
    }

    private void ExecutionContextsCleared(object? sender, EventArgs e)
    {
        lock (gate) contexts.Clear();
    }

    private void RequestPaused(object? sender, RequestPausedEventArgs e)
    {
        var observer = client;
        if (observer is null) return;
        var request = new PausedDocument(e.RequestId, e.FrameId, DocumentUrl(e.Request.Url));
        if (!paused.TryAdd(request.RequestId, request)) return;
        lock (gate)
        {
            if (!disposed && Volatile.Read(ref cleanupStarted) == 0 && frames.TryGetValue(request.FrameId, out var frame))
            {
                request.Main = request.FrameId == mainFrameId && string.IsNullOrEmpty(frame.ParentId);
                request.Eligible = request.Main || (!mainNavigationPending && paused.Count <= MaximumPendingDocuments);
                if (request.Eligible)
                {
                    if (request.Main)
                    {
                        topUrl = request.Url;
                        navigationGeneration++;
                        mainDocumentCoverage = null;
                        mainNavigationPending = true;
                        documents.Clear();
                        contexts.Clear();
                    }
                    request.TopUrl = topUrl;
                    request.Generation = navigationGeneration;
                    // Preserve CDP event order before dispatching workers. A
                    // delayed earlier worker cannot replace the latest top URL.
                    frames[request.FrameId] = frame with { Url = request.Url };
                    foreach (var id in contexts.Where(pair => pair.Value.FrameId == request.FrameId).Select(pair => pair.Key).ToArray())
                        contexts.Remove(id);
                }
            }
        }
        // DevTools events can run on CEF's IO thread. Native rule lookup and all
        // waits happen in a worker, allowing CEF to continue processing commands.
        _ = Task.Run(() => ProcessDocumentAsync(observer, request));
    }

    private async Task ProcessDocumentAsync(DevToolsClient observer, PausedDocument request,
        bool intercepted = true, CancellationToken cancellation = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(4));
        var acquired = false;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        void Step(string name) => ShieldTrace.Step(request.Url, name, clock);
        try
        {
            if (!request.Eligible) return;
            var pageUrl = request.TopUrl;
            var generation = request.Generation;
            await scriptGate.WaitAsync(timeout.Token).ConfigureAwait(false);
            acquired = true;
            Step("gate");
            if (!IsCurrent(generation, request.NavigationIsCurrent)) return;
            // Retire same-URL registrations even with Shield off. Otherwise a
            // disabled reload could run an older enabled document-start script.
            await RetireScriptsAsync(observer, request.Main ? null : request.Url, timeout.Token).ConfigureAwait(false);
            Step("retire");
            if (!IsPublicWebAddress(request.Url) || !IsPublicWebAddress(pageUrl) ||
                !protection.GetSiteProtectionEnabled(pageUrl, privateSessionId) || PageRescue.SkipsScripts(pageUrl) || !IsCurrent(generation, request.NavigationIsCurrent)) return;
            var engineUpdated = protection.Engine.LastUpdatedUtc;
            var rules = await Task.Run(() => protection.Engine.GetCosmetics(request.Url), timeout.Token)
                .WaitObservedAsync(timeout.Token).ConfigureAwait(false);
            Step("rules");
            if (!IsCurrent(generation, request.NavigationIsCurrent) || !protection.GetSiteProtectionEnabled(pageUrl, privateSessionId)) return;
            // Keep rule exceptions on the host; the page only reports class/ID tokens.
            lock (gate)
            {
                if (documents.Count >= MaximumDocuments) documents.Remove(documents.Keys.First());
                documents[request.Url] = new(request.Url, pageUrl, generation, engineUpdated, rules);
            }
            while (scripts.Count >= MaximumDocuments * 2)
                await RemoveScriptAsync(observer, scripts[0], timeout.Token).ConfigureAwait(false);
            // Scriptlets (main world) are acknowledged only once the new document exists too, so awaiting
            // them held every page with scriptlets (YouTube, BBC ...) until the timeouts: measured 28 Nov 2026,
            // BBC 6.1 s and YouTube 2.2 s before the first byte. Queued like the cosmetics, ahead of
            // Fetch.continueRequest, so they still run before the page's own scripts.
            if (!string.IsNullOrWhiteSpace(rules.InjectedScript))
                SendScriptRegistration(observer, request.Url,
                    BraveRendererScripts.Scriptlets(request.Url, pageUrl, scriptletSentinel, rules.InjectedScript),
                    world: null, generation, request.NavigationIsCurrent);
            Step("scriptlets sent");
            // Isolated-world registrations are only acknowledged once the new document exists, and the
            // document cannot exist while this request is held: awaiting here deadlocked every navigation
            // until the 2 s + 4 s timeouts (measured 26 Nov 2026: ~6 s before any page request was sent).
            // The command is queued on this session before Fetch.continueRequest, so Chromium registers it
            // first; its identifier is filed when the acknowledgement arrives.
            SendScriptRegistration(observer, request.Url,
                BraveRendererScripts.Cosmetics(request.Url, pageUrl, bindingName, receiverName, rules),
                worldName, generation, request.NavigationIsCurrent);
            Step("cosmetics sent");
            timeout.Token.ThrowIfCancellationRequested();
            lock (gate)
            {
                // A cached rule lookup or a same-URL child frame does not prove
                // that the main document received its document-start scripts.
                if (!disposed && request.Main && request.FrameId == mainFrameId &&
                    generation == navigationGeneration && topUrl == request.Url &&
                    (request.NavigationIsCurrent is null || request.NavigationIsCurrent()))
                    mainDocumentCoverage = (request.Url, generation, request.FrameId, null);
            }
        }
        catch (OperationCanceledException) { Step("TIMEOUT"); }
        catch (Exception error) { Step("failed: " + error.Message); Trace.TraceWarning("Brave document filtering failed open: {0}", error.Message); }
        finally
        {
            if (acquired) scriptGate.Release();
            if (intercepted)
            {
                await ContinueAsync(observer, request).ConfigureAwait(false);
                Step("continued");
                paused.TryRemove(request.RequestId, out _);
            }
        }
    }

    private bool IsCurrent(long generation, Func<bool>? navigationIsCurrent = null)
    {
        lock (gate) return !disposed && generation == navigationGeneration &&
            (navigationIsCurrent is null || navigationIsCurrent());
    }

    private async Task RegisterScriptAsync(DevToolsClient observer, string url, string source, string? world,
        long generation, CancellationToken cancellation, Func<bool>? navigationIsCurrent = null)
    {
        cancellation.ThrowIfCancellationRequested();
        if (!IsCurrent(generation, navigationIsCurrent)) return;
        var operation = observer.Page.AddScriptToEvaluateOnNewDocumentAsync(source, worldName: world,
            includeCommandLineAPI: false, runImmediately: false);
        AddScriptToEvaluateOnNewDocumentResponse response;
        try { response = await operation.WaitAsync(cancellation).ConfigureAwait(false); }
        catch
        {
            // WaitAsync cannot cancel a submitted native CDP command. Its late
            // identifier must still be removed, including after a tab closes.
            _ = RemoveLateScriptAsync(observer, operation);
            throw;
        }
        if (string.IsNullOrEmpty(response.Identifier)) throw new InvalidOperationException("CDP returned no script identifier.");
        var script = new RegisteredScript(response.Identifier, url);
        scripts.Add(script);
        if (cancellation.IsCancellationRequested || !IsCurrent(generation, navigationIsCurrent))
        {
            using var cleanupTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            await RemoveScriptAsync(observer, script, cleanupTimeout.Token).ConfigureAwait(false);
        }
    }

    /// <summary>Queue a registration without waiting for its acknowledgement (see ProcessDocumentAsync).</summary>
    private void SendScriptRegistration(DevToolsClient observer, string url, string source, string? world,
        long generation, Func<bool>? navigationIsCurrent)
    {
        var operation = observer.Page.AddScriptToEvaluateOnNewDocumentAsync(source, worldName: world,
            includeCommandLineAPI: false, runImmediately: false);
        _ = FileRegistrationAsync(observer, operation, url, generation, navigationIsCurrent);
    }

    private async Task FileRegistrationAsync(DevToolsClient observer, Task<AddScriptToEvaluateOnNewDocumentResponse> operation,
        string url, long generation, Func<bool>? navigationIsCurrent)
    {
        AddScriptToEvaluateOnNewDocumentResponse response;
        try { response = await operation.WaitAsync(TimeSpan.FromSeconds(30), lifetime.Token).ConfigureAwait(false); }
        catch (Exception) { _ = RemoveLateScriptAsync(observer, operation); return; }
        if (string.IsNullOrEmpty(response.Identifier)) return;
        var script = new RegisteredScript(response.Identifier, url);
        var acquired = false;
        try
        {
            // The script list is only touched under the gate, like every other registration.
            await scriptGate.WaitAsync(lifetime.Token).ConfigureAwait(false);
            acquired = true;
            scripts.Add(script);
            if (!IsCurrent(generation, navigationIsCurrent))
            {
                using var cleanupTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                await RemoveScriptAsync(observer, script, cleanupTimeout.Token).ConfigureAwait(false);
            }
        }
        catch (Exception) { /* Browser destruction releases its registrations. */ }
        finally { if (acquired) scriptGate.Release(); }
    }

    private static async Task RemoveLateScriptAsync(DevToolsClient observer, Task<AddScriptToEvaluateOnNewDocumentResponse> operation)
    {
        try
        {
            var response = await operation.ConfigureAwait(false);
            if (!string.IsNullOrEmpty(response.Identifier))
                await observer.Page.RemoveScriptToEvaluateOnNewDocumentAsync(response.Identifier).ConfigureAwait(false);
        }
        catch (Exception) { /* Browser destruction releases its registrations. */ }
    }

    private async Task RetireScriptsAsync(DevToolsClient observer, string? url, CancellationToken cancellation)
    {
        foreach (var script in scripts.Where(item => url is null || item.Url == url).ToArray())
            await RemoveScriptAsync(observer, script, cancellation).ConfigureAwait(false);
    }

    /// <summary>
    /// Like registrations, removals are only acknowledged once the next document exists, so awaiting one while
    /// a document request is held deadlocked until the timeout (measured 26 Nov 2026). The command is queued on
    /// this session ahead of Fetch.continueRequest, so Chromium applies it first; "script not found" means it
    /// is already gone, which is the goal.
    /// </summary>
    private Task RemoveScriptAsync(DevToolsClient observer, RegisteredScript script, CancellationToken cancellation)
    {
        scripts.Remove(script);
        _ = ObserveRemovalAsync(observer.Page.RemoveScriptToEvaluateOnNewDocumentAsync(script.Identifier));
        return Task.CompletedTask;
    }

    private static async Task ObserveRemovalAsync(Task removal)
    {
        try { await removal.WaitAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false); }
        catch (Exception) { /* Already removed, or the browser is gone; nothing remains registered. */ }
    }

    private static async Task ContinueAsync(DevToolsClient observer, PausedDocument request)
    {
        if (Interlocked.Exchange(ref request.Continued, 1) != 0) return;
        try { await observer.Fetch.ContinueRequestAsync(request.RequestId).WaitObservedAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
        catch (Exception) { /* A disabled Fetch domain or destroyed browser already releases the request. */ }
    }

    private void BindingCalled(object? sender, BindingCalledEventArgs e)
    {
        if (e.Name != bindingName || e.Payload.Length > MaximumPayloadLength) return;
        ContextState context;
        DocumentState document;
        lock (gate)
        {
            if (!TryGetDocument(e.ExecutionContextId, out context, out document) || document.Rules.Generichide ||
                Interlocked.CompareExchange(ref context.Busy, 1, 0) != 0) return;
        }
        var payload = e.Payload;
        var contextId = e.ExecutionContextId;
        _ = Task.Run(() => ProcessTokensAsync(contextId, context, document, payload));
    }

    private bool TryGetDocument(int contextId, out ContextState context, out DocumentState document)
    {
        context = null!;
        document = null!;
        return !disposed && contexts.TryGetValue(contextId, out context!) &&
            frames.TryGetValue(context.FrameId, out var frame) &&
            documents.TryGetValue(frame.Url, out document!) && document.Generation == navigationGeneration &&
            // A refreshed native generation must not use exceptions cached from
            // the previous generation for a newly discovered generic selector.
            document.EngineUpdated == protection.Engine.LastUpdatedUtc &&
            document.TopUrl == topUrl && IsPublicWebAddress(frame.Url) &&
            protection.GetSiteProtectionEnabled(document.TopUrl, privateSessionId);
    }

    private async Task ProcessTokensAsync(int contextId, ContextState context, DocumentState document, string payload)
    {
        try
        {
            using var message = JsonDocument.Parse(payload, new JsonDocumentOptions { MaxDepth = 4 });
            var data = message.RootElement;
            if (data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("sequence", out var sequenceValue) ||
                !sequenceValue.TryGetInt64(out var sequence) || sequence <= 0) return;
            string[] classes;
            string[] ids;
            lock (gate)
            {
                if (!TryGetDocument(contextId, out var current, out var rules) || !ReferenceEquals(current, context) ||
                    !ReferenceEquals(rules, document) || sequence <= context.LastSequence) return;
                context.LastSequence = sequence;
                classes = ReadTokens(data, "classes", context.Classes);
                ids = ReadTokens(data, "ids", context.Ids);
            }
            // Exceptions originate in this validated frame's engine result. No
            // URL, exceptions, selector strings or JavaScript come from payloads.
            string[] selectors = classes.Length == 0 && ids.Length == 0 ? [] :
                protection.Engine.GetSelectors(classes, ids, document.Rules.Exceptions);
            selectors = BraveRendererScripts.BoundedSelectors(selectors);
            DevToolsClient? observer;
            lock (gate)
            {
                if (!TryGetDocument(contextId, out var current, out var rules) || !ReferenceEquals(current, context) ||
                    !ReferenceEquals(rules, document)) return;
                observer = client;
            }
            if (observer is null) return;
            var source = "globalThis[" + JsonSerializer.Serialize(receiverName) + "]?.accept(" + sequence + "," +
                JsonSerializer.Serialize(selectors) + ");";
            // A uniqueContextId cannot silently address a recycled numeric ID
            // after a cross-process navigation.
            await observer.Runtime.EvaluateAsync(source, uniqueContextId: context.UniqueId,
                returnByValue: true, silent: true, timeout: 1000)
                .WaitObservedAsync(lifetime.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { Trace.TraceWarning("Brave generic selectors failed open: {0}", error.Message); }
        finally { Volatile.Write(ref context.Busy, 0); }
    }

    private static string[] ReadTokens(JsonElement data, string name, HashSet<string> seen)
    {
        if (!data.TryGetProperty(name, out var values) || values.ValueKind != JsonValueKind.Array ||
            values.GetArrayLength() > MaximumTokensPerMessage || seen.Count >= MaximumTokensPerDocument) return [];
        var result = new List<string>();
        foreach (var value in values.EnumerateArray())
        {
            if (value.ValueKind != JsonValueKind.String) continue;
            var token = value.GetString();
            if (string.IsNullOrEmpty(token) || token.Length > 256 || token.Any(character => char.IsControl(character) || char.IsWhiteSpace(character))) continue;
            if (seen.Count >= MaximumTokensPerDocument) break;
            if (seen.Add(token)) result.Add(token);
        }
        return result.ToArray();
    }

    private static string DocumentUrl(string? value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        var hash = value.IndexOf('#');
        return hash < 0 ? value : value[..hash];
    }

    private static bool IsPublicWebAddress(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            uri.HostNameType != UriHostNameType.Dns || uri.IsLoopback) return false;
        var host = TrackerProtection.GetSiteKey(url);
        return host is not null && host.Contains('.') && !IPAddress.TryParse(host, out _) &&
            !new[] { "localhost", "local", "internal", "lan", "home.arpa" }.Any(domain =>
                host.Equals(domain, StringComparison.OrdinalIgnoreCase) || host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase));
    }

    public void Dispose()
    {
        DevToolsClient? observer;
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            ready = false;
            observer = client;
            contexts.Clear();
            documents.Clear();
            frames.Clear();
        }
        lifetime.Cancel();
        if (observer is null) return;
        // Start releasing requests before the owner disposes ChromiumWebBrowser.
        // Cleanup never synchronously waits on CEF/UI or owns native wrappers.
        foreach (var request in paused.Values) _ = ContinueAsync(observer, request);
        _ = CleanupObserverAsync(observer);
    }

    private void ObservationFailed(object? sender, DevToolsErrorEventArgs e)
    {
        DevToolsClient? observer;
        lock (gate)
        {
            ready = false;
            navigationGeneration++;
            observer = client;
        }
        lifetime.Cancel();
        if (observer is not null) _ = Task.Run(() => CleanupObserverAsync(observer));
    }

    private async Task CleanupObserverAsync(DevToolsClient observer)
    {
        if (Interlocked.Exchange(ref cleanupStarted, 1) != 0) return;
        lifetime.Cancel();
        // Serialize with setup and registration before disabling Fetch. This
        // prevents a racing initialization from re-enabling interception after
        // cleanup has removed the event handler.
        await scriptGate.WaitAsync().ConfigureAwait(false);
        try
        {
            // Keep the pause event subscribed until Fetch.disable has been sent;
            // a racing pause therefore always obtains a continuation path.
            await observer.Fetch.DisableAsync().WaitObservedAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
        catch (Exception) { }
        observer.Fetch.RequestPaused -= RequestPaused;
        observer.Page.FrameAttached -= FrameAttached;
        observer.Page.FrameDetached -= FrameDetached;
        observer.Page.FrameNavigated -= FrameNavigated;
        observer.Runtime.ExecutionContextCreated -= ExecutionContextCreated;
        observer.Runtime.ExecutionContextDestroyed -= ExecutionContextDestroyed;
        observer.Runtime.ExecutionContextsCleared -= ExecutionContextsCleared;
        observer.Runtime.BindingCalled -= BindingCalled;
        observer.DevToolsEventError -= ObservationFailed;
        try
        {
            // These identifiers belong solely to this bridge. In particular,
            // never remove TabActivityGuard's document-start marker script.
            foreach (var script in scripts.ToArray())
            {
                try { await observer.Page.RemoveScriptToEvaluateOnNewDocumentAsync(script.Identifier).WaitObservedAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false); }
                catch (Exception) { }
            }
            scripts.Clear();
            await observer.Runtime.RemoveBindingAsync(bindingName).WaitObservedAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
        }
        catch (Exception) { }
        finally
        {
            scriptGate.Release();
            lock (gate) if (ReferenceEquals(client, observer)) client = null;
            observer.Dispose();
        }
    }
}
