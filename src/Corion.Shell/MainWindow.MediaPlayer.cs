using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using CefSharp;
using CefSharp.Wpf.HwndHost;

namespace Corion.Shell;

public partial class MainWindow
{
    private BrowserTab? floatingMediaTab, dismissedMusicSource;
    private ChromiumWebBrowser? floatingMediaBrowser;
    private long floatingMediaNavigation, floatingMediaGeneration, dismissedMusicNavigation;
    private string? floatingMediaLease;
    private DispatcherTimer? floatingMediaTimer, musicWidgetTimer;
    private FloatingAudioWindow? floatingAudioWindow;
    private Task floatingMediaRetirement = Task.CompletedTask;
    private bool floatingMediaPollRunning, openingFloatingMedia, floatingMediaAutomatic;
    private MemoryMusicArtwork? musicArtwork;
    private CancellationTokenSource? playbackArtworkCancellation;
    private string playbackArtworkIdentity = string.Empty;

    private MemoryMusicArtwork MusicArtwork => musicArtwork ??= new MemoryMusicArtwork(protection.PrepareIconRequest);
    private bool MusicWidgetAllowed => DraftPreferences.MusicWidgetEnabled;
    private bool MusicSourceSharesCurrentScope(BrowserTab tab) => MusicPlaybackPolicy.SameScope(tab.IsPrivate, tab.Session.SessionId,
        activeTab?.IsPrivate ?? IsPrivateWindow, activeTab?.Session.SessionId);

    private void InitializeMusicPlaybackWidget()
    {
        if (musicWidgetTimer is not null) return;
        musicWidgetTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        musicWidgetTimer.Tick += DetectMusicPlayback; RefreshMusicWatchVisibility();
    }

    private void RefreshMusicWatchVisibility()
    {
        RefreshFloatingVideoVisibility();
        if (musicWidgetTimer is null) return;
        musicWidgetTimer.Interval = TimeSpan.FromSeconds(settings.Current.PerformanceMode == "battery" ? 4 : 1.5);
        var hasCandidate = !closed && tabs.Any(tab => tab.IsAudioPlaying && tab != dismissedMusicSource &&
            MusicSourceSharesCurrentScope(tab) && MusicPlaybackPolicy.Matches(tab.Address, settings.Current.MusicPlayerSource, settings.Current.MusicPlayerCustomUrl));
        if (!closed && !closingNativeViews && AutomaticBackgroundPolicy.PollMusicDiscovery(MusicWidgetAllowed, IsVisible, IsActive,
            WindowState == WindowState.Minimized, hasCandidate, floatingMediaTab is not null)) musicWidgetTimer.Start();
        else musicWidgetTimer.Stop();
    }

    private void ApplyMusicWidgetPreferences()
    {
        if (closed) return;
        RefreshMusicWatchVisibility();
        floatingAudioWindow?.SetMotion(AppearanceOptions.From(AppearancePreferences).Playback != "still");
        ApplyMusicWidgetLayout();
        if (!MusicWidgetAllowed && floatingAudioWindow is not null || floatingMediaAutomatic && floatingMediaTab is { } tab &&
            !MusicPlaybackPolicy.Matches(tab.Address, settings.Current.MusicPlayerSource, settings.Current.MusicPlayerCustomUrl)) CloseFloatingAudioPlayer();
        else DetectMusicPlayback(this, EventArgs.Empty);
    }

    private void RefreshMusicPlaybackScope()
    {
        RefreshMusicFinderScope();
        if (floatingMediaTab is { } tab && !MusicSourceSharesCurrentScope(tab)) CloseFloatingAudioPlayer();
        foreach (var source in floatingVideos.Values.Where(source => !MusicSourceSharesCurrentScope(source.Tab)).ToArray()) CloseFloatingVideo(source);
        if (dismissedMusicSource is { } dismissed && !MusicSourceSharesCurrentScope(dismissed)) dismissedMusicSource = null;
    }

    private void DetectMusicPlayback(object? sender, EventArgs e)
    {
        RefreshMusicWatchVisibility();
        if (closed || clearingBrowsingData || openingFloatingMedia || !MusicWidgetAllowed || !IsVisible || WindowState == WindowState.Minimized) return;
        RefreshMusicPlaybackScope();
        if (dismissedMusicSource is { } dismissed && (!tabs.Contains(dismissed) || !dismissed.IsAudioPlaying ||
            (dismissed.Browser as TabWebBrowser)?.NativeNavigationVersion != dismissedMusicNavigation)) dismissedMusicSource = null;
        if (floatingMediaTab is not null) return;
        var current = settings.Current;
        var candidate = tabs.Where(tab => tab != dismissedMusicSource && !openingVideoTabs.Contains(tab) && tab.IsAudioPlaying && CanOpenFloatingMedia(tab) &&
            MusicSourceSharesCurrentScope(tab) && MusicPlaybackPolicy.Matches(tab.Address, current.MusicPlayerSource, current.MusicPlayerCustomUrl))
            .OrderByDescending(tab => tab == activeTab).FirstOrDefault();
        if (candidate is not null) OpenFloatingPlayer(candidate, automatic: true);
    }

    private void OpenFloatingPlayer(object sender, RoutedEventArgs e) { if (activeTab is { } tab) OpenFloatingPlayer(tab); }
    private void OpenFloatingPlayer(BrowserTab tab) => OpenFloatingPlayer(tab, automatic: false);
    private void OpenFloatingPlayer(BrowserTab tab, bool automatic)
    {
        if (automatic) { OpenFloatingAudio(tab, true); return; }
        // Asked for by hand on the start page or another Corion page: say so instead of doing nothing.
        if (!Uri.TryCreate(tab.Browser?.Address ?? tab.Address, UriKind.Absolute, out var page) || page.Scheme is not ("http" or "https"))
        { CloseAllPopups(); ShowPlayerNotice("Nothing to play here", "Open a website with a video or song, start it, then open the floating player."); return; }
        OpenManualFloatingMedia(tab);
    }

    private async void OpenFloatingAudio(BrowserTab tab, bool automatic)
    {
        if (!automatic) CloseAllPopups();
        if (openingFloatingMedia || !CanOpenFloatingMedia(tab) || !MusicSourceSharesCurrentScope(tab)) return;
        if (floatingMediaTab == tab && floatingAudioWindow is not null) { floatingAudioWindow.Activate(); return; }
        if (floatingMediaTab == tab) { CloseFloatingAudioPlayer(); return; }
        openingFloatingMedia = true;
        CloseFloatingAudioPlayer();
        var generation = floatingMediaGeneration;
        var browser = tab.Browser;
        var navigation = (browser as TabWebBrowser)?.NativeNavigationVersion ?? 0;
        var lease = Guid.NewGuid().ToString("N");
        try
        {
            await floatingMediaRetirement;
            if (generation != floatingMediaGeneration || !CanOpenFloatingMedia(tab) || !MusicSourceSharesCurrentScope(tab) ||
                !ReferenceEquals(browser, tab.Browser) || (browser as TabWebBrowser)?.NativeNavigationVersion != navigation) return;
            var state = await MediaRuntimeAsync(browser, MusicPlaybackScripts.Attach(lease, MusicPlaybackPolicy.ProviderForAddress(tab.Address), audioOnly: true), userGesture: !automatic);
            if (generation != floatingMediaGeneration || !CanOpenFloatingMedia(tab) || !MusicSourceSharesCurrentScope(tab) ||
                !ReferenceEquals(browser, tab.Browser) || (browser as TabWebBrowser)?.NativeNavigationVersion != navigation)
            { await RetireMediaSourceAsync(tab, browser, lease); return; }
            if (state.TryGetProperty("error", out var error))
            {
                if (automatic) { dismissedMusicSource = tab; dismissedMusicNavigation = navigation; }
                else ShowPlayerNotice("Nothing to play here", error.GetString());
                return;
            }
            var audio = state.GetProperty("kind").GetString() == "audio";
            if (audio && !MusicWidgetAllowed)
            {
                await RetireMediaSourceAsync(tab, browser, lease);
                if (!automatic) ShowPlayerNotice("Music widget is off", "Turn on Show music widget in Corion Mods to use the audio player.");
                return;
            }
            floatingMediaTab = tab; floatingMediaBrowser = browser; floatingMediaNavigation = navigation;
            floatingMediaLease = lease; floatingMediaAutomatic = automatic; tab.IsFloatingMedia = true;
            if (audio)
            {
                var window = new FloatingAudioWindow(this, ControlFloatingAudio, () => { if (tabs.Contains(tab) && MusicSourceSharesCurrentScope(tab)) { SelectTab(tab); Activate(); } }, tab.IsPrivate, automatic);
                window.SetMotion(AppearanceOptions.From(AppearancePreferences).Playback != "still");
                floatingAudioWindow = window;
                window.Closed += (_, _) =>
                {
                    if (floatingAudioWindow != window) return;
                    if (floatingMediaAutomatic) { dismissedMusicSource = tab; dismissedMusicNavigation = navigation; }
                    CloseFloatingAudioPlayer();
                };
                window.LayoutEdited += () => OnMusicWidgetLayoutChanged(CaptureMusicWidgetLayout());
                window.Show();
                ApplyMusicWidgetLayout();
            }
            floatingMediaTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            floatingMediaTimer.Tick += PollFloatingMedia; floatingMediaTimer.Start();
            PollFloatingMedia(this, EventArgs.Empty);
        }
        catch (Exception error)
        {
            if (generation == floatingMediaGeneration)
            {
                CloseFloatingAudioPlayer(); await RetireMediaSourceAsync(tab, browser, lease);
                if (automatic) { dismissedMusicSource = tab; dismissedMusicNavigation = navigation; }
                else if (!closed) ShowPlayerNotice("The player couldn't open", error.Message);
            }
        }
        finally { openingFloatingMedia = false; RefreshMusicWatchVisibility(); }
    }

    private bool CanOpenFloatingMedia(BrowserTab tab) => !closed && !clearingBrowsingData && !tab.IsDormant && !tab.IsBurning && !tab.IsTransferring && IsCurrentBrowser(tab, tab.Browser);
    private bool OwnsFloatingMedia() => floatingMediaTab is { } tab && floatingMediaBrowser is { } browser && floatingMediaLease is not null &&
        CanOpenFloatingMedia(tab) && MusicSourceSharesCurrentScope(tab) && ReferenceEquals(tab.Browser, browser) &&
        (browser as TabWebBrowser)?.NativeNavigationVersion == floatingMediaNavigation;

    private async void PollFloatingMedia(object? sender, EventArgs e)
    {
        if (floatingMediaPollRunning) return;
        if (!OwnsFloatingMedia()) { CloseFloatingAudioPlayer(); return; }
        floatingMediaPollRunning = true;
        var generation = floatingMediaGeneration; var window = floatingAudioWindow; var browser = floatingMediaBrowser!; var lease = floatingMediaLease!;
        try
        {
            var state = await MediaRuntimeAsync(browser, MusicPlaybackScripts.Poll(lease));
            if (generation != floatingMediaGeneration || !OwnsFloatingMedia()) return;
            if (!state.GetProperty("exists").GetBoolean()) { CloseFloatingAudioPlayer(); return; }
            if (window is not null)
            {
                var playback = MusicPlaybackState.Read(state); window.Update(playback);
                UpdatePlaybackArtwork(playback.Artwork, window, generation);
            }
        }
        catch { if (generation == floatingMediaGeneration) CloseFloatingAudioPlayer(); }
        finally { floatingMediaPollRunning = false; }
    }

    private async void ControlFloatingAudio(MusicPlaybackAction action)
    {
        if (!OwnsFloatingMedia()) return;
        var generation = floatingMediaGeneration; var browser = floatingMediaBrowser!; var lease = floatingMediaLease!;
        try
        {
            var result = await MediaRuntimeAsync(browser, MusicPlaybackScripts.Command(lease, action), userGesture: true);
            if (generation != floatingMediaGeneration || !OwnsFloatingMedia()) return;
            if (result.TryGetProperty("applied", out var applied) && !applied.GetBoolean()) floatingAudioWindow?.ShowPlaybackError("This website does not expose that playback control.");
            else PollFloatingMedia(this, EventArgs.Empty);
        }
        catch (Exception error) { if (!closed && generation == floatingMediaGeneration) floatingAudioWindow?.ShowPlaybackError(error.Message); }
    }

    private async void UpdatePlaybackArtwork(string address, FloatingAudioWindow window, long generation)
    {
        if (address == playbackArtworkIdentity) return;
        playbackArtworkIdentity = address; playbackArtworkCancellation?.Cancel(); playbackArtworkCancellation?.Dispose();
        window.SetArtwork(null);
        if (address.Length == 0 || floatingMediaTab is not { } tab) { playbackArtworkCancellation = null; return; }
        var cancellation = new CancellationTokenSource(); playbackArtworkCancellation = cancellation;
        var image = await MusicArtwork.LoadAsync(address, tab.Address, tab.IsPrivate ? tab.Session.SessionId : null, cancellation.Token);
        if (closed || cancellation.IsCancellationRequested || generation != floatingMediaGeneration || !OwnsFloatingMedia() || floatingAudioWindow != window) return;
        window.SetArtwork(image);
    }

    private static async Task<JsonElement> MediaRuntimeAsync(IChromiumWebBrowserBase browser, string script, bool userGesture = false)
    {
        using var client = browser.GetDevToolsClient();
        var response = await client.Runtime.EvaluateAsync(script, returnByValue: true, userGesture: userGesture, awaitPromise: true, timeout: 3000).WaitObservedAsync(TimeSpan.FromSeconds(5));
        if (response.ExceptionDetails is not null) throw new InvalidOperationException("The page rejected the media action. Start playback in the original source tab and retry.");
        using var json = JsonDocument.Parse(response.Result.Value?.ToString() ?? "{}"); return json.RootElement.Clone();
    }

    private void CloseFloatingPlayerForTab(BrowserTab tab)
    {
        if (floatingMediaTab == tab) CloseFloatingAudioPlayer();
        foreach (var source in floatingVideos.Values.Where(source => source.Tab == tab).ToArray()) CloseFloatingVideo(source);
        if (dismissedMusicSource == tab) dismissedMusicSource = null;
    }
    private void CloseFloatingPlayer()
    {
        floatingVideoRevision++;
        CloseFloatingAudioPlayer();
        foreach (var source in floatingVideos.Values.ToArray()) CloseFloatingVideo(source);
    }
    private void CloseFloatingAudioPlayer()
    {
        floatingMediaGeneration++;
        var tab = floatingMediaTab; var browser = floatingMediaBrowser; var lease = floatingMediaLease;
        floatingMediaTimer?.Stop(); floatingMediaTimer = null; floatingMediaTab = null; floatingMediaBrowser = null; floatingMediaLease = null;
        playbackArtworkCancellation?.Cancel(); playbackArtworkCancellation?.Dispose(); playbackArtworkCancellation = null; playbackArtworkIdentity = string.Empty;
        var window = floatingAudioWindow; floatingAudioWindow = null; window?.Close(); floatingMediaAutomatic = false;
        RefreshMusicWatchVisibility();
        if (tab is null) return;
        UpdateFloatingSourceFlag(tab);
        if (browser is not null && lease is not null) floatingMediaRetirement = RetireMediaSourceAsync(tab, browser, lease);
    }

    partial void OnMusicWidgetLayoutChanged(MediaWidgetLayout layout);

    private MediaWidgetLayout CaptureMusicWidgetLayout() => floatingAudioWindow is { } window ?
        MediaWidgetLayout.Capture(MediaWindowGeometry.ClientBounds(this), MediaWindowGeometry.WindowBounds(window)) :
        (DraftPreferences.Customization?.MusicWidgetLayout ?? new()).Normalize();

    private void ApplyMusicWidgetLayout()
    {
        if (floatingAudioWindow is { IsLoaded: true } window)
            window.ApplyLayout(MediaWindowGeometry.ClientBounds(this), DraftPreferences.Customization?.MusicWidgetLayout);
    }

    private async Task RetireMediaSourceAsync(BrowserTab tab, ChromiumWebBrowser browser, string lease)
    {
        // Only the GUID in this document may retire its source controls and frame canvas.
        if (closed || !IsCurrentBrowser(tab, browser)) return;
        try { await MediaRuntimeAsync(browser, MusicPlaybackScripts.Retire(lease)); }
        catch { /* Closing/navigating the source destroys its document leases. */ }
    }

    private void DisposeMusicPlaybackWidget()
    {
        musicWidgetTimer?.Stop(); musicWidgetTimer = null; dismissedMusicSource = null;
        CloseFloatingPlayer(); musicArtwork?.Dispose(); musicArtwork = null;
    }
}
