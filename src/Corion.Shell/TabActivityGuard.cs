using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading;
using CefSharp;
using CefSharp.DevTools;
using CefSharp.DevTools.Media;
using CefSharp.DevTools.Page;
using CefSharp.DevTools.WebAudio;
using CefSharp.Handler;
using CefSharp.Wpf.HwndHost;

namespace Corion.Shell;

internal readonly record struct TabSleepProbe(bool CanSleep, double ScrollX, double ScrollY, long ActivityRevision = 0, string? Reason = null);

/// <summary>
/// Conservative activity checks before unloading a browser. CDP observes native
/// WebAudio contexts without capturing PCM or changing the audio output path.
/// Unknown frame coverage or a failed probe always keeps the browser awake.
/// </summary>
internal sealed class TabActivityGuard : IDisposable
{
    private const int MaximumObservedContexts = 256;
    private const int MaximumObservedPlayers = 256;
    private readonly ChromiumWebBrowser browser;
    private readonly ConcurrentDictionary<string, byte> realtimeContexts = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<(int BrowserId, int ItemId), byte> downloads = new();
    private readonly DownloadService? downloadService;
    private readonly Guid downloadSource = Guid.NewGuid();
    private readonly string coverageWorld = "corion.activity.coverage." + Guid.NewGuid().ToString("N");
    private readonly bool isPrivate;
    private readonly string privateScope;
    private readonly HashSet<string> runningAudioContexts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (bool Playing, bool HasAudio)> players = new(StringComparer.Ordinal);
    private volatile bool currentAudioPlaying;
    private DevToolsClient? client;
    private Task? initialization;
    private volatile bool ready;
    private volatile bool initializationTimedOut;
    private volatile bool observationFailed;
    private volatile bool disposed;
    private volatile bool mediaPlayerSeen;
    private volatile bool unknownDownload;
    private volatile bool observedChildFrame;
    private readonly object downloadGate = new();
    private volatile bool transferReserved;
    private long activityRevision;

    // Installed before author code in future documents. Only flags are
    // collected; input text, passwords and media data never leave the renderer.
    private const string ActivityMarkersScript = """
        (() => {
          if (Object.prototype.hasOwnProperty.call(window, '__corionActivityGuard')) return;
          let peerSeen = false, captureSeen = false, speechSeen = false, closedShadowSeen = false, editingSeen = false, hooksReady = false;
          const state = Object.freeze({ snapshot: () => ({ peerSeen, captureSeen, speechSeen, closedShadowSeen, editingSeen, hooksReady }) });
          Object.defineProperty(window, '__corionActivityGuard', { value: state, configurable: false, writable: false });
          // An editor may remove its field or move draft data into application
          // state after input. Remember editing without collecting any values.
          const rememberEditing = event => {
            if (event.composedPath().some(target => target instanceof Element &&
                (target.isContentEditable || target.matches('input,textarea,select')))) editingSeen = true;
          };
          for (const name of ['beforeinput', 'input', 'change', 'compositionstart'])
            document.addEventListener(name, rememberEditing, true);
          for (const name of ['RTCPeerConnection', 'webkitRTCPeerConnection']) {
            const original = window[name];
            if (typeof original !== 'function') continue;
            const replacement = new Proxy(original, { construct(target, args, newTarget) {
              const connection = Reflect.construct(target, args, newTarget);
              peerSeen = true;
              return connection;
            }});
            window[name] = replacement;
            if (window[name] !== replacement) return;
          }
          const observeCapture = (owner, name) => {
            const original = owner[name];
            if (typeof original !== 'function') return true;
            const replacement = new Proxy(original, { apply(target, receiver, args) {
              // Protect the pending permission request as well as successful
              // recording. Permission denials may over-exempt; never discard.
              captureSeen = true;
              return Reflect.apply(target, receiver, args);
            }});
            owner[name] = replacement;
            return owner[name] === replacement;
          };
          if (navigator.mediaDevices) {
            for (const name of ['getUserMedia', 'getDisplayMedia']) {
              if (!observeCapture(navigator.mediaDevices, name)) return;
            }
          }
          for (const name of ['getUserMedia', 'webkitGetUserMedia', 'mozGetUserMedia']) {
            if (!observeCapture(navigator, name)) return;
          }
          const synthesizer = window.speechSynthesis;
          if (synthesizer && typeof synthesizer.speak === 'function') {
            const originalSpeak = synthesizer.speak;
            const replacement = new Proxy(originalSpeak, { apply(target, receiver, args) {
              speechSeen = true;
              return Reflect.apply(target, receiver, args);
            }});
            synthesizer.speak = replacement;
            if (synthesizer.speak !== replacement) return;
          }
          const originalAttachShadow = Element.prototype.attachShadow;
          if (typeof originalAttachShadow === 'function') {
            const replacement = new Proxy(originalAttachShadow, { apply(target, receiver, args) {
              const root = Reflect.apply(target, receiver, args);
              if (root.mode === 'closed') closedShadowSeen = true;
              return root;
            }});
            Element.prototype.attachShadow = replacement;
            if (Element.prototype.attachShadow !== replacement) return;
          }
          hooksReady = true;
        })();
        """;

    private const string ProbeScript = """
        (() => {
          const marker = window.__corionActivityGuard;
          if (!marker || typeof marker.snapshot !== 'function') return null;
          const flags = marker.snapshot();
          let why = !flags.hooksReady ? 'watch' : flags.peerSeen || flags.captureSeen || flags.speechSeen ? 'call' :
              flags.closedShadowSeen ? 'hidden' : flags.editingSeen ? 'form' : typeof window.onbeforeunload === 'function' ? 'leave' : '';
          const block = reason => { if (!why) why = reason; };
          const synthesizer = window.speechSynthesis;
          if (synthesizer && (synthesizer.speaking || synthesizer.pending)) block('call');
          const inspect = root => {
            const focus = root.activeElement;
            if (focus && (focus.isContentEditable || focus.matches('input,textarea,select'))) block('cursor');
            for (const element of root.querySelectorAll('*')) {
              if (element.shadowRoot) inspect(element.shadowRoot);
              if (element.isContentEditable) block('form');
              if (element.tagName === 'CANVAS' || element.matches('iframe,frame,object,embed')) block('part');
              if (element.matches('audio,video') && !element.paused && !element.ended) block('media');
              if (element.tagName === 'TEXTAREA' && (element.value || element.value !== element.defaultValue)) block('form');
              if (element.tagName === 'SELECT' && Array.from(element.options).some(option => option.selected !== option.defaultSelected)) block('form');
              if (element.tagName === 'INPUT') {
                if (element.type === 'checkbox' || element.type === 'radio') {
                  if (element.checked !== element.defaultChecked) block('form');
                } else if (element.type === 'file') {
                  if (element.files && element.files.length) block('form');
                } else if (!['hidden','button','submit','reset','image'].includes(element.type) && (element.value || element.value !== element.defaultValue)) {
                  block('form');
                }
              }
            }
          };
          inspect(document);
          return JSON.stringify({ canSleep: !why, why, scrollX: window.scrollX, scrollY: window.scrollY });
        })();
        """;

    public TabActivityGuard(ChromiumWebBrowser browser, DownloadService? downloads = null,
        bool isPrivate = false, string privateScope = "")
    {
        this.browser = browser;
        downloadService = downloads;
        this.isPrivate = isPrivate;
        this.privateScope = privateScope;
        DownloadHandler = new GuardDownloadHandler(this);
    }

    public IDownloadHandler DownloadHandler { get; }
    internal Guid DownloadSource => downloadSource;
    public bool HasActiveDownloads => unknownDownload || !downloads.IsEmpty;
    public bool TryBeginTransfer()
    {
        lock (downloadGate)
        {
            if (disposed || transferReserved || HasActiveDownloads) return false;
            transferReserved = true;
            Interlocked.Increment(ref activityRevision);
            return true;
        }
    }
    public void EndTransfer()
    {
        lock (downloadGate)
        {
            transferReserved = false;
            Interlocked.Increment(ref activityRevision);
        }
    }
    public bool IsReady => ready && !initializationTimedOut && !observationFailed && !disposed;
    public bool HasAudioOrMediaActivity => mediaPlayerSeen || !realtimeContexts.IsEmpty;
    // UI playback state is independent of the conservative lifetime sleep exemption.
    public bool IsAudioPlaying => currentAudioPlaying;
    public event Action<bool>? CurrentAudioChanged;

    public bool TryCommitSleep(TabSleepProbe probe, Action retire)
    {
        lock (downloadGate)
        {
            if (!probe.CanSleep || probe.ActivityRevision != Volatile.Read(ref activityRevision) || HasNativeActivity)
                return false;
            // Reserve retirement before releasing download/transfer acceptance.
            // Perform native observer cleanup outside this callback gate.
            disposed = true;
            ready = false;
            Interlocked.Increment(ref activityRevision);
        }
        retire();
        return true;
    }

    // Benchmarks only: CORION_BENCH_OFF=activity leaves media/activity observation off.
    public Task InitializeAsync() => BenchSwitches.Off("activity") ? Task.CompletedTask : initialization ??= InitializeCoreAsync();

    private const int MaximumTimeoutRetries = 2;
    private int timeoutRetries;

    /// <summary>
    /// A timed-out attempt (busy renderer at tab start) left the guard not ready
    /// for the tab's whole life. Call when a page finished loading: drops the old
    /// DevTools client and starts a fresh attempt, at most twice. UI thread only.
    /// </summary>
    public bool TryRetryAfterTimeout()
    {
        if (disposed || observationFailed || !initializationTimedOut || timeoutRetries >= MaximumTimeoutRetries ||
            initialization is not { IsCompleted: true } || browser.IsDisposed || !browser.IsBrowserInitialized) return false;
        timeoutRetries++;
        var old = client;
        client = null;
        DetachClient(old);
        ready = false;
        initializationTimedOut = false;
        initialization = InitializeCoreAsync();
        return true;
    }

    private async Task InitializeCoreAsync()
    {
        if (disposed || browser.IsDisposed || !browser.IsBrowserInitialized) return;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        using var timeoutRegistration = timeout.Token.Register(() =>
        {
            // WaitAsync does not cancel the native protocol operation. Keep a
            // separate flag so any late response can never make this guard ready.
            initializationTimedOut = true;
            ready = false;
        });
        try
        {
            var observer = browser.GetDevToolsClient();
            client = observer;
            observer.DevToolsEventError += ObservationFailed;
            observer.Page.FrameAttached += ChildFrameAttached;
            observer.Page.FrameNavigated += MainFrameNavigated;
            var page = await observer.Page.EnableAsync().WaitObservedAsync(timeout.Token);
            if (disposed || timeout.IsCancellationRequested || !page.Success) return;
            observer.WebAudio.ContextCreated += ContextCreated;
            observer.WebAudio.ContextChanged += ContextChanged;
            observer.WebAudio.ContextWillBeDestroyed += ContextDestroyed;
            observer.Media.PlayerCreated += PlayerCreated;
            observer.Media.PlayerEventsAdded += PlayerEventsAdded;
            observer.Media.PlayerPropertiesChanged += PlayerPropertiesChanged;
            var webAudio = await observer.WebAudio.EnableAsync().WaitObservedAsync(timeout.Token);
            if (disposed || timeout.IsCancellationRequested || !webAudio.Success) return;
            var media = await observer.Media.EnableAsync().WaitObservedAsync(timeout.Token);
            if (disposed || timeout.IsCancellationRequested || !media.Success) return;
            var marker = await observer.Page.AddScriptToEvaluateOnNewDocumentAsync(
                // A late marker cannot certify that a page never opened a
                // capture/peer/speech session before it was observed. Install
                // before author code in subsequent documents. An isolated-world
                // witness below prevents a page from forging late coverage.
                ActivityMarkersScript, runImmediately: false).WaitObservedAsync(timeout.Token);
            if (disposed || timeout.IsCancellationRequested || string.IsNullOrEmpty(marker.Identifier)) return;
            // Register only after the main-world hooks. A document with this
            // isolated witness necessarily started with those hooks registered.
            // Website JS cannot manufacture the witness, including on Back to
            // a cached document which began before observation was installed.
            var coverage = await observer.Page.AddScriptToEvaluateOnNewDocumentAsync(
                "Object.defineProperty(globalThis, '__corionObservedFromStart', { value: true });",
                worldName: coverageWorld, runImmediately: false).WaitObservedAsync(timeout.Token);
            if (disposed || timeout.IsCancellationRequested || string.IsNullOrEmpty(coverage.Identifier)) return;
            ready = true;
            await CoverYoungDocumentAsync(observer);
        }
        catch (Exception)
        {
            // Loss of observation must never be interpreted as an idle page.
            ready = false;
        }
    }

    /// <summary>
    /// 5.0 The new age fix: a fast page (answered in under ~100 ms) starts before the watcher, so it never had
    /// the "watched from the start" mark and could not sleep until reloaded. If the document already open when
    /// the watcher becomes ready is younger than <see cref="YoungDocumentMs"/>, the markers are installed now and
    /// the mark is set. Older documents still need a reload: they had time to open a call or capture unseen.
    /// Native audio, media players and downloads are watched by the DevTools domains either way.
    /// </summary>
    private const double YoungDocumentMs = 2000;
    private async Task CoverYoungDocumentAsync(DevToolsClient observer)
    {
        try
        {
            var tree = await observer.Page.GetFrameTreeAsync().WaitObservedAsync(TimeSpan.FromSeconds(2));
            if (disposed || tree.FrameTree.ChildFrames is { Count: > 0 }) return;
            var frame = tree.FrameTree.Frame;
            var world = await observer.Page.CreateIsolatedWorldAsync(frame.Id, worldName: coverageWorld, grantUniveralAccess: false)
                .WaitObservedAsync(TimeSpan.FromSeconds(2));
            var witness = await observer.Runtime.EvaluateAsync("globalThis.__corionObservedFromStart === true", contextId: world.ExecutionContextId,
                returnByValue: true, silent: true, timeout: 1000).WaitObservedAsync(TimeSpan.FromSeconds(2));
            if (disposed || witness.ExceptionDetails is not null || JsonSerializer.SerializeToElement(witness.Result.Value).ValueKind == JsonValueKind.True) return;
            // Age and hooks in one main-world step, so nothing of the page's runs in between.
            var installed = await observer.Runtime.EvaluateAsync(
                // A marker that is already there was not put there by Corion before the page ran (the page could forge it): refuse.
                "(() => { if (performance.now() > " + YoungDocumentMs.ToString(System.Globalization.CultureInfo.InvariantCulture) + " || Object.prototype.hasOwnProperty.call(window, '__corionActivityGuard')) return false; " +
                ActivityMarkersScript + " return !!(window.__corionActivityGuard && window.__corionActivityGuard.snapshot().hooksReady); })()",
                returnByValue: true, silent: true, timeout: 1000).WaitObservedAsync(TimeSpan.FromSeconds(2));
            if (disposed || installed.ExceptionDetails is not null || JsonSerializer.SerializeToElement(installed.Result.Value).ValueKind != JsonValueKind.True) return;
            var after = await observer.Page.GetFrameTreeAsync().WaitObservedAsync(TimeSpan.FromSeconds(2));
            if (disposed || after.FrameTree.Frame.Id != frame.Id || after.FrameTree.Frame.LoaderId != frame.LoaderId) return;
            await observer.Runtime.EvaluateAsync("Object.defineProperty(globalThis, '__corionObservedFromStart', { value: true });",
                contextId: world.ExecutionContextId, returnByValue: true, silent: true, timeout: 1000).WaitObservedAsync(TimeSpan.FromSeconds(2));
        }
        catch (Exception)
        {
            // Not covered: the page simply stays awake until it is reloaded, as before.
        }
    }

    private void ChildFrameAttached(object? sender, FrameAttachedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.ParentFrameId)) return;
        lock (downloadGate)
        {
            if (disposed) return;
            // A root CDP observer cannot certify media/capture in another target.
            // Retain the exemption even if that child is later removed.
            observedChildFrame = true;
            Interlocked.Increment(ref activityRevision);
        }
    }

    private void ContextCreated(object? sender, ContextCreatedEventArgs e) => ObserveContext(e.Context);
    /// <summary>
    /// A new document in the main frame ends every player and audio context of the old one, but Chromium does
    /// not always report their end (no "destroyed" event reaches us), so the tab kept its "playing sound" icon
    /// on a silent page. Forget them here: players of the new document are reported after this event.
    /// </summary>
    private void MainFrameNavigated(object? sender, FrameNavigatedEventArgs e)
    {
        if (e.Frame?.ParentId is not null) return;
        lock (downloadGate)
        {
            if (disposed) return;
            runningAudioContexts.Clear();
            players.Clear();
            PublishAudioState();
        }
    }

    private void ContextChanged(object? sender, ContextChangedEventArgs e) => ObserveContext(e.Context);
    private void ObserveContext(BaseAudioContext context)
    {
        lock (downloadGate)
        {
            if (disposed) return;
            Interlocked.Increment(ref activityRevision);
            // A suspended context can resume on a timer. Keep it protected until
            // Chromium reports destruction rather than inferring silence is idle.
            if (context.ContextType == ContextType.Realtime)
            {
                if (!realtimeContexts.ContainsKey(context.ContextId) && realtimeContexts.Count >= MaximumObservedContexts)
                {
                    // Losing complete coverage keeps the conservative sleep
                    // guard closed without retaining an unlimited set of IDs.
                    observationFailed = true;
                    ready = false;
                    return;
                }
                realtimeContexts[context.ContextId] = 0;
            }
            if (context.ContextType == ContextType.Realtime && context.ContextState == ContextState.Running)
                runningAudioContexts.Add(context.ContextId);
            else runningAudioContexts.Remove(context.ContextId);
            PublishAudioState();
        }
    }
    private void ContextDestroyed(object? sender, ContextWillBeDestroyedEventArgs e)
    {
        lock (downloadGate)
        {
            if (disposed) return;
            Interlocked.Increment(ref activityRevision);
            realtimeContexts.TryRemove(e.ContextId, out _);
            runningAudioContexts.Remove(e.ContextId);
            PublishAudioState();
        }
    }
    private void ObservePlayer()
    {
        lock (downloadGate)
        {
            if (disposed) return;
            Interlocked.Increment(ref activityRevision);
            // Player events do not certify that all detached/native players have
            // stopped. A media-capable tab remains exempt for this browser lifetime.
            mediaPlayerSeen = true;
        }
    }
    private void PlayerCreated(object? sender, PlayerCreatedEventArgs e) => ObservePlayer();
    private void PlayerEventsAdded(object? sender, PlayerEventsAddedEventArgs e)
    {
        ObservePlayer();
        lock (downloadGate)
        {
            if (disposed) return;
            if (!TryGetPlayerState(e.PlayerId, out var state)) return;
            foreach (var playerEvent in e.Events)
            {
                if (playerEvent.Value.Length > 65536) continue;
                try
                {
                    using var json = JsonDocument.Parse(playerEvent.Value);
                    if (!json.RootElement.TryGetProperty("event", out var kind) || kind.ValueKind != JsonValueKind.String) continue;
                    switch (kind.GetString())
                    {
                        case "kPlay": state.Playing = true; break;
                        case "kPause": case "kEnded": case "kSuspended": state.Playing = false; break;
                        case "kWebMediaPlayerDestroyed": players.Remove(e.PlayerId); PublishAudioState(); return;
                    }
                }
                catch (JsonException) { }
            }
            players[e.PlayerId] = state;
            PublishAudioState();
        }
    }

    private void PlayerPropertiesChanged(object? sender, PlayerPropertiesChangedEventArgs e)
    {
        ObservePlayer();
        lock (downloadGate)
        {
            if (disposed) return;
            if (!TryGetPlayerState(e.PlayerId, out var state)) return;
            foreach (var property in e.Properties)
            {
                if (property.Name != "kAudioTracks" || property.Value.Length > 65536) continue;
                try
                {
                    using var json = JsonDocument.Parse(property.Value);
                    state.HasAudio = json.RootElement.ValueKind == JsonValueKind.Array && json.RootElement.GetArrayLength() > 0;
                }
                catch (JsonException) { }
            }
            players[e.PlayerId] = state;
            PublishAudioState();
        }
    }

    private bool TryGetPlayerState(string playerId, out (bool Playing, bool HasAudio) state)
    {
        if (players.TryGetValue(playerId, out state) || players.Count < MaximumObservedPlayers) return true;
        var inactive = players.FirstOrDefault(pair => !pair.Value.Playing);
        if (inactive.Key is not null) { players.Remove(inactive.Key); return true; }
        // The lifetime media exemption already protects all players, including
        // a page that exceeds the bounded set used for the tab's playback UI.
        return false;
    }

    private bool currentMediaPlaying;
    private static int mediaPlayingTabs;
    /// <summary>True while any tab plays audio or video (with or without sound). Used by the elastic memory cap.</summary>
    internal static bool AnyMediaPlaying => Volatile.Read(ref mediaPlayingTabs) > 0;

    private void PublishAudioState()
    {
        var media = !disposed && (runningAudioContexts.Count != 0 || players.Values.Any(player => player.Playing));
        if (media != currentMediaPlaying) { currentMediaPlaying = media; Interlocked.Add(ref mediaPlayingTabs, media ? 1 : -1); }
        var playing = !disposed && (runningAudioContexts.Count != 0 || players.Values.Any(player => player.Playing && player.HasAudio));
        if (currentAudioPlaying == playing) return;
        currentAudioPlaying = playing;
        CurrentAudioChanged?.Invoke(playing);
    }

    private void ObservationFailed(object? sender, DevToolsErrorEventArgs e)
    {
        lock (downloadGate)
        {
            observationFailed = true;
            ready = false;
            Interlocked.Increment(ref activityRevision);
            runningAudioContexts.Clear();
            players.Clear();
            PublishAudioState();
        }
    }

    private bool HasNativeActivity => !IsReady || observedChildFrame || transferReserved || HasActiveDownloads || HasAudioOrMediaActivity ||
        browser.IsDisposed || !browser.IsBrowserInitialized || browser.IsLoading ||
        browser is TabWebBrowser { Presentation.IsWaiting: true };

    // Why the last look said no, for the person who asked for the tab to sleep. Fixed words only, nothing from the page.
    private const string BusyReason = "The page changed while Corion was checking it. Try again.";
    private const string UnwatchedReason = "Corion hasn't watched this page since it opened. Reload it, then try again.";
    private TabSleepProbe NativeRefusal() => new(false, 0, 0, 0,
        HasActiveDownloads ? "It has a download that is running or was cut off." :
        HasAudioOrMediaActivity ? "It has played sound or video." :
        observedChildFrame ? "Something is embedded in it (an ad, a video or a sign-in) that could be busy." :
        transferReserved ? "It is being moved." :
        browser.IsDisposed || !browser.IsBrowserInitialized || browser.IsLoading ? "It is still loading." :
        !IsReady ? UnwatchedReason : BusyReason);
    private static string PageReason(string? code) => code switch
    {
        "call" => "It has used a call, the microphone, the camera or speech.",
        "hidden" => "Part of the page is closed to Corion, so it could be busy.",
        "form" => "Something was typed or chosen on it that would be lost.",
        "cursor" => "The cursor is in a text box on it.",
        "leave" => "The page asks before it is closed.",
        "part" => "It has a drawing, game or embedded part that can't be brought back as it was.",
        "media" => "It is playing sound or video.",
        _ => UnwatchedReason
    };

    public async Task<TabSleepProbe> ProbeAsync()
    {
        if (HasNativeActivity) return NativeRefusal();
        var revision = Volatile.Read(ref activityRevision);
        try
        {
            // Query the inspected page target rather than CEF's cached frame
            // inventory, which can retain invalid frame IDs after navigation.
            var observer = client;
            if (observer is null) return new(false, 0, 0, 0, UnwatchedReason);
            var tree = await observer.Page.GetFrameTreeAsync().WaitObservedAsync(TimeSpan.FromSeconds(2));
            if (HasNativeActivity) return NativeRefusal();
            if (tree.FrameTree.ChildFrames is { Count: > 0 }) return new(false, 0, 0, 0, PageReason("part"));
            var observedFrame = tree.FrameTree.Frame;
            var world = await observer.Page.CreateIsolatedWorldAsync(observedFrame.Id,
                worldName: coverageWorld, grantUniveralAccess: false).WaitObservedAsync(TimeSpan.FromSeconds(2));
            var coverage = await observer.Runtime.EvaluateAsync(
                "globalThis.__corionObservedFromStart === true", contextId: world.ExecutionContextId,
                returnByValue: true, silent: true, timeout: 1000).WaitObservedAsync(TimeSpan.FromSeconds(2));
            // Creating a world for this probe does not install its future-only
            // witness into an existing document. A missing witness keeps it awake.
            if (HasNativeActivity || coverage.ExceptionDetails is not null ||
                JsonSerializer.SerializeToElement(coverage.Result.Value).ValueKind != JsonValueKind.True) return new(false, 0, 0, 0, UnwatchedReason);
            var address = browser.Address;
            var response = await observer.Runtime.EvaluateAsync(ProbeScript, returnByValue: true,
                silent: true, timeout: 1000).WaitObservedAsync(TimeSpan.FromSeconds(2));
            if (HasNativeActivity || Volatile.Read(ref activityRevision) != revision || response.ExceptionDetails is not null) return default;
            var value = JsonSerializer.SerializeToElement(response.Result.Value);
            if (value.ValueKind != JsonValueKind.String || value.GetString() is not { } json) return default;
            using var result = JsonDocument.Parse(json);
            if (!result.RootElement.GetProperty("canSleep").GetBoolean()) return new(false, 0, 0, 0, PageReason(result.RootElement.GetProperty("why").GetString()));
            var scrollX = result.RootElement.GetProperty("scrollX").GetDouble();
            var scrollY = result.RootElement.GetProperty("scrollY").GetDouble();
            if (HasNativeActivity || Volatile.Read(ref activityRevision) != revision || browser.Address != address ||
                !double.IsFinite(scrollX) || !double.IsFinite(scrollY)) return default;
            var finalTree = await observer.Page.GetFrameTreeAsync().WaitObservedAsync(TimeSpan.FromSeconds(2));
            if (HasNativeActivity || Volatile.Read(ref activityRevision) != revision ||
                finalTree.FrameTree.Frame.Id != observedFrame.Id ||
                finalTree.FrameTree.Frame.LoaderId != observedFrame.LoaderId ||
                finalTree.FrameTree.ChildFrames is { Count: > 0 }) return default;
            return new(true, scrollX, scrollY, revision);
        }
        catch (Exception)
        {
            return default;
        }
    }

    private bool ObserveDownload(int browserId, DownloadItem item, bool beginning)
    {
        lock (downloadGate)
        {
            if (disposed) return false;
            Interlocked.Increment(ref activityRevision);
            if (!item.IsValid) { unknownDownload = true; return false; }
            var key = (browserId, item.Id);
            if (item.IsComplete || item.IsCancelled) downloads.TryRemove(key, out _);
            // Preserve interrupted-transfer protection in case Chromium retries it.
            else if (beginning || item.IsInProgress || item.IsPaused || item.IsInterrupted) downloads[key] = 0;
            return true;
        }
    }

    public void Dispose()
    {
        lock (downloadGate)
        {
            disposed = true;
            Interlocked.Increment(ref activityRevision);
            // Serialize the final snapshot with native callbacks. A callback
            // already accepted before close cannot repopulate a private scope.
            downloadService?.CloseSource(downloadSource);
            runningAudioContexts.Clear();
            players.Clear();
            PublishAudioState();
        }
        ready = false;
        var observer = client;
        client = null;
        DetachClient(observer);
    }

    private void DetachClient(DevToolsClient? observer)
    {
        if (observer is null) return;
        observer.DevToolsEventError -= ObservationFailed;
        observer.Page.FrameAttached -= ChildFrameAttached;
        observer.Page.FrameNavigated -= MainFrameNavigated;
        observer.WebAudio.ContextCreated -= ContextCreated;
        observer.WebAudio.ContextChanged -= ContextChanged;
        observer.WebAudio.ContextWillBeDestroyed -= ContextDestroyed;
        observer.Media.PlayerCreated -= PlayerCreated;
        observer.Media.PlayerEventsAdded -= PlayerEventsAdded;
        observer.Media.PlayerPropertiesChanged -= PlayerPropertiesChanged;
        observer.Dispose();
    }

    private sealed class GuardDownloadHandler(TabActivityGuard guard) : DownloadHandler
    {
        protected override bool OnBeforeDownload(IWebBrowser chromiumWebBrowser, IBrowser browser,
            DownloadItem downloadItem, IBeforeDownloadCallback callback)
        {
            if (ProfileRules.Refuses("downloads")) { callback.Dispose(); return true; }
            lock (guard.downloadGate)
            {
                // Download acceptance and transfer reservation are atomic.
                if (guard.disposed || guard.transferReserved) { callback.Dispose(); return true; }
                guard.ObserveDownload(browser.Identifier, downloadItem, beginning: true);
                guard.downloadService?.Observe(guard.downloadSource, browser.Identifier, downloadItem,
                    beginning: true, guard.isPrivate, guard.privateScope);
            }
            // Copy native values before yielding. The callback has one asynchronous owner.
            var id = new DownloadIdentity(guard.downloadSource, browser.Identifier, downloadItem.Id);
            var rules = guard.downloadService?.Rules;
            var initiating = rules?.TakeInitiator(browser.Identifier, downloadItem.Url, downloadItem.OriginalUrl);
            var candidate = new DownloadCandidate(initiating, downloadItem.MimeType, downloadItem.SuggestedFileName, ProfilePaths.CurrentDisplayName, guard.isPrivate);
            _ = ResolveAndContinue();
            async Task ResolveAndContinue()
            {
                DownloadRoutingResult result = new(null, "Choose a save location."); var continued = false;
                try
                {
                    if (rules is not null) result = await Task.Run(() => rules.Resolve(candidate));
                    // No rule: save straight to Downloads like other browsers
                    // instead of asking every time (Save As only as a fallback).
                    if (result.Path is null && await Task.Run(() => DownloadRuleStore.DefaultDestination(candidate.SuggestedName)) is { } fallback)
                        result = new(fallback, "Saved to Downloads.");
                    await Cef.UIThreadTaskFactory.StartNew(() =>
                    {
                        using (callback) lock (guard.downloadGate)
                        {
                            if (!guard.disposed && !guard.transferReserved && !callback.IsDisposed)
                            { callback.Continue(result.Path ?? string.Empty, showDialog: result.Path is null); continued = true; }
                        }
                    });
                    guard.downloadService?.RoutingFeedback(id, result.Message);
                }
                catch (Exception error) { callback.Dispose(); CrashLog.Write("Download routing failed", error); }
                finally { if (!continued) DownloadRuleStore.ReleaseReservation(result.Path); }
            }
            return true;
        }

        protected override void OnDownloadUpdated(IWebBrowser chromiumWebBrowser, IBrowser browser,
            DownloadItem downloadItem, IDownloadItemCallback callback)
        {
            lock (guard.downloadGate)
            {
                if (guard.ObserveDownload(browser.Identifier, downloadItem, beginning: false) && guard.downloadService is { } service)
                    service.Observe(guard.downloadSource, browser.Identifier, downloadItem,
                        beginning: false, guard.isPrivate, guard.privateScope, callback);
                else callback.Dispose();
            }
        }
    }
}
