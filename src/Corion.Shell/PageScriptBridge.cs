using System.Text.Json;
using CefSharp;
using CefSharp.DevTools;
using CefSharp.DevTools.Page;
using CefSharp.DevTools.Runtime;
using CefSharp.Wpf.HwndHost;

namespace Corion.Shell;

/// <summary>
/// <c>CefSharp.PostMessage</c> for page processes without .NET (see <see cref="NativeRenderer"/>).
///
/// A DevTools binding (<see cref="BindingName"/>) is added to every frame; a small shim defines
/// <c>CefSharp.PostMessage</c> on top of it (Corion's own pages carry the same shim inline, so messages sent
/// before this bridge is ready wait in a queue). The sender is identified on the browser side from the
/// DevTools execution context, never from anything the page says: only the main frame's default world counts
/// as the main frame, and its address is the one Chromium reports.
/// </summary>
internal sealed class PageScriptBridge : IDisposable
{
    internal const string BindingName = "__corionPost";

    /// <summary>Queues until the binding exists; skipped where CefSharp's own .NET side already defined PostMessage.</summary>
    internal const string Shim =
        "(()=>{if(window.CefSharp&&window.CefSharp.PostMessage)return;const q=[];let t=0;" +
        "const flush=()=>{const f=window." + BindingName + ";if(typeof f!=='function')return false;while(q.length)f(q.shift());return true;};" +
        "const post=m=>{q.push(JSON.stringify(m===undefined?null:m));if(!flush()&&!t)t=setInterval(()=>{if(flush()){clearInterval(t);t=0;}},20);};" +
        "window.CefSharp=Object.assign(window.CefSharp||{},{PostMessage:post,postMessage:post});window.cefSharp=window.CefSharp;})();";

    /// <summary>
    /// Corion-UI issue 110: a POST form sent to a new tab (target or formtarget "_blank") reached Corion's popup
    /// handler without its method or body, so Corion reopened the address as a GET and the form data was lost.
    /// For that one case the target gets a marked name for the moment of sending; the handler sees the name and lets
    /// Chromium open its own window, which keeps the POST. The page's attribute is put back right after.
    /// </summary>
    internal const string PostPopupPrefix = "corion-post-";
    internal const string PostPopupShim =
        "(()=>{if(window.__corionPostPopup)return;Object.defineProperty(window,'__corionPostPopup',{value:1});let n=0;" +
        "const mark=(f,b)=>{if(!(f instanceof HTMLFormElement))return;" +
        "const el=b&&b.hasAttribute&&b.hasAttribute('formtarget')?b:f,attr=el===f?'target':'formtarget';" +
        "const m=((b&&b.getAttribute&&b.getAttribute('formmethod'))||f.getAttribute('method')||'get').trim().toLowerCase();" +
        "const t=(el.getAttribute(attr)||'').trim().toLowerCase();if(m!=='post'||t!=='_blank')return;" +
        "const old=el.getAttribute(attr);el.setAttribute(attr,'" + PostPopupPrefix + "'+(++n)+'-'+Math.random().toString(36).slice(2));" +
        "setTimeout(()=>el.setAttribute(attr,old),0);};" +
        "addEventListener('submit',e=>mark(e.target,e.submitter),true);" +
        "const s=HTMLFormElement.prototype.submit;HTMLFormElement.prototype.submit=function(){mark(this,null);return s.call(this);};})();";

    private readonly ChromiumWebBrowser browser;
    private readonly Action<string, bool, object?> received;
    private readonly object gate = new();
    private readonly Dictionary<int, (string FrameId, bool Default)> contexts = [];
    private readonly Queue<(int Context, string Payload)> waitingForContext = new();
    private bool resolving;
    private DevToolsClient? client;
    private string? mainFrameId;
    private string mainUrl = string.Empty;
    private bool disposed, started;

    /// <summary><paramref name="received"/> gets (frame address, is main frame, message) on a CEF thread.</summary>
    internal PageScriptBridge(ChromiumWebBrowser browser, Action<string, bool, object?> received)
    {
        this.browser = browser;
        this.received = received;
        if (!NativeRenderer.Enabled) return;
        browser.IsBrowserInitializedChanged += Initialized;
        if (browser.IsBrowserInitialized) Start();
    }

    private void Initialized(object? sender, EventArgs e)
    {
        if (browser.IsBrowserInitialized) Start();
    }

    private void Start()
    {
        lock (gate) { if (started || disposed) return; started = true; }
        _ = browser.Dispatcher.InvokeAsync(StartAsync).Task.Unwrap();
    }

    private async Task StartAsync()
    {
        DevToolsClient? observer = null;
        try
        {
            if (browser.IsDisposed || !browser.IsBrowserInitialized) return;
            observer = browser.GetDevToolsClient();
            lock (gate)
            {
                if (disposed) { observer.Dispose(); return; }
                client = observer;
            }
            observer.Page.FrameNavigated += FrameNavigated;
            observer.Runtime.ExecutionContextCreated += ContextCreated;
            observer.Runtime.ExecutionContextDestroyed += ContextDestroyed;
            observer.Runtime.ExecutionContextsCleared += ContextsCleared;
            observer.Runtime.BindingCalled += BindingCalled;
        }
        catch (Exception error)
        {
            CrashLog.Write("Page script bridge unavailable", error);
            return;
        }
        // A command sent while the tab is still starting (or swapping its page process) can fail once
        // (measured 27 Nov: about 1 launch in 3, after which the start page never got its shortcuts).
        // Each step is retried a few times; steps that already worked are not sent again.
        var limit = TimeSpan.FromSeconds(10);
        bool pageOn = false, treeRead = false, bound = false, shimmed = false;
        var step = string.Empty;
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                if (!pageOn) { step = "Page.enable"; await observer.Page.EnableAsync().WaitObservedAsync(limit); pageOn = true; }
                if (!treeRead)
                {
                    step = "Page.getFrameTree";
                    var tree = await observer.Page.GetFrameTreeAsync().WaitObservedAsync(limit);
                    lock (gate) { mainFrameId ??= tree.FrameTree.Frame.Id; if (mainUrl.Length == 0) mainUrl = tree.FrameTree.Frame.Url ?? string.Empty; }
                    treeRead = true;
                }
                if (!bound) { step = "Runtime.addBinding"; await observer.Runtime.AddBindingAsync(BindingName).WaitObservedAsync(limit); bound = true; }
                if (!shimmed) { step = "Page.addScriptToEvaluateOnNewDocument"; await observer.Page.AddScriptToEvaluateOnNewDocumentAsync(Shim + PostPopupShim, runImmediately: true).WaitObservedAsync(limit); shimmed = true; }
                step = "Runtime.enable";
                await observer.Runtime.EnableAsync().WaitObservedAsync(limit);
                return;
            }
            catch (Exception error)
            {
                if (attempt >= 4 || browser.IsDisposed) { CrashLog.Write("Page script bridge unavailable at " + step, error); return; }
                lock (gate) if (disposed) return;
                // A numbering mismatch means the command ran but its answer was lost (see DevToolsMessageIds).
                if (DevToolsMessageIds.IsMismatch(error))
                {
                    DevToolsMessageIds.TryHeal(browser.GetBrowser(), error);
                    if (step == "Page.enable") pageOn = true;
                    else if (step == "Runtime.addBinding") bound = true;
                    else if (step == "Page.addScriptToEvaluateOnNewDocument") shimmed = true;
                    else if (step == "Runtime.enable") return;
                    continue;
                }
            }
            await Task.Delay(150 << attempt);
        }
    }

    private void FrameNavigated(object? sender, FrameNavigatedEventArgs e)
    {
        if (!string.IsNullOrEmpty(e.Frame.ParentId)) return;
        lock (gate) { mainFrameId = e.Frame.Id; mainUrl = e.Frame.Url ?? string.Empty; }
    }

    private void ContextCreated(object? sender, ExecutionContextCreatedEventArgs e)
    {
        try
        {
            var aux = JsonSerializer.SerializeToElement(e.Context.AuxData);
            if (!aux.TryGetProperty("frameId", out var frame) || frame.ValueKind != JsonValueKind.String) return;
            var isDefault = aux.TryGetProperty("isDefault", out var d) && d.ValueKind == JsonValueKind.True;
            lock (gate) { if (contexts.Count < 512) contexts[e.Context.Id] = (frame.GetString()!, isDefault); }
        }
        catch (Exception) { /* an unknown context's messages are ignored */ }
    }

    private void ContextDestroyed(object? sender, ExecutionContextDestroyedEventArgs e) { lock (gate) contexts.Remove(e.ExecutionContextId); }
    private void ContextsCleared(object? sender, EventArgs e) { lock (gate) contexts.Clear(); }

    private void BindingCalled(object? sender, BindingCalledEventArgs e)
    {
        if (e.Name != BindingName || e.Payload is null || e.Payload.Length > 4 * 1024 * 1024) return;
        lock (gate)
        {
            if (disposed) return;
            // Messages stay in order: while an unknown context is looked up, later ones wait behind it.
            if (resolving || !contexts.ContainsKey(e.ExecutionContextId))
            {
                if (waitingForContext.Count < 256) waitingForContext.Enqueue((e.ExecutionContextId, e.Payload));
                if (!resolving) { resolving = true; _ = Task.Run(ResolveContextsAsync); }
                return;
            }
        }
        Deliver(e.ExecutionContextId, e.Payload);
    }

    private void Deliver(int contextId, string payload)
    {
        string url; bool isMain;
        lock (gate)
        {
            if (disposed || !contexts.TryGetValue(contextId, out var context) || !context.Default) return;
            isMain = context.FrameId == mainFrameId;
            url = isMain ? mainUrl : string.Empty;
        }
        object? message;
        try { using var json = JsonDocument.Parse(payload); message = NativeRenderer.ToNet(json.RootElement); }
        catch (JsonException) { return; }
        try { received(url, isMain, message); }
        catch (Exception error) { CrashLog.Write("Page message failed", error); }
    }

    /// <summary>
    /// CEF gives every DevTools client of a tab one shared session. When another client (Shield) enabled the
    /// Runtime domain first, this bridge's Runtime.enable changes nothing and the contexts that already existed
    /// are never reported to it. The main frame's default world is found by evaluating in it (no context id
    /// = that world): the thrown exception names its context. Contexts that still aren't known stay ignored.
    /// </summary>
    private async Task ResolveContextsAsync()
    {
        try
        {
            DevToolsClient? observer; string? frame;
            lock (gate) { observer = client; frame = mainFrameId; }
            if (observer is not null && frame is not null)
            {
                var probe = await observer.Runtime.EvaluateAsync("throw 0", silent: true).WaitObservedAsync(TimeSpan.FromSeconds(3));
                if (probe.ExceptionDetails?.ExecutionContextId is int id)
                    lock (gate)
                    {
                        if (!disposed && contexts.Count < 512) contexts.TryAdd(id, (frame, true));
                        // Ids that turned out not to be the main world are remembered as such (until the next
                        // navigation clears them), so a busy subframe can't start a lookup per message.
                        foreach (var (waiting, _) in waitingForContext)
                            if (contexts.Count < 512) contexts.TryAdd(waiting, (string.Empty, false));
                    }
            }
        }
        catch (Exception error)
        {
            if (!DevToolsMessageIds.TryHeal(browser.IsDisposed ? null : browser.GetBrowser(), error)) CrashLog.Write("Page context lookup failed", error);
        }
        while (true)
        {
            (int Context, string Payload) next;
            lock (gate)
            {
                if (disposed || waitingForContext.Count == 0) { waitingForContext.Clear(); resolving = false; return; }
                next = waitingForContext.Dequeue();
            }
            Deliver(next.Context, next.Payload);
        }
    }

    public void Dispose()
    {
        DevToolsClient? observer;
        lock (gate) { if (disposed) return; disposed = true; observer = client; client = null; }
        browser.IsBrowserInitializedChanged -= Initialized;
        if (observer is null) return;
        observer.Page.FrameNavigated -= FrameNavigated;
        observer.Runtime.ExecutionContextCreated -= ContextCreated;
        observer.Runtime.ExecutionContextDestroyed -= ContextDestroyed;
        observer.Runtime.ExecutionContextsCleared -= ContextsCleared;
        observer.Runtime.BindingCalled -= BindingCalled;
        try { observer.Dispose(); } catch (ObjectDisposedException) { }
    }
}
