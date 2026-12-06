using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CefSharp;
using CefSharp.DevTools.Page;
using CefSharp.Wpf.HwndHost;

namespace Corion.Shell;

public partial class MainWindow
{
    private readonly Dictionary<string, FloatingVideoSource> floatingVideos = [];
    private readonly HashSet<BrowserTab> openingVideoTabs = [];
    private readonly Dictionary<ChromiumWebBrowser, SemaphoreSlim> videoCaptureGates = [];
    private readonly HashSet<ChromiumWebBrowser> floatingViewportOverrides = [];
    private long floatingVideoRevision;

    private sealed class FloatingVideoSource(BrowserTab tab, ChromiumWebBrowser browser, long navigation, string lease, FloatingVideoWindow window)
    {
        internal readonly BrowserTab Tab = tab;
        internal readonly ChromiumWebBrowser Browser = browser;
        internal readonly long Navigation = navigation;
        internal readonly string Lease = lease;
        internal readonly FloatingVideoWindow Window = window;
        internal readonly DispatcherTimer PollTimer = new() { Interval = TimeSpan.FromSeconds(1) };
        internal readonly DispatcherTimer FrameTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
        internal bool Retired, PollRunning, FrameRunning, CommandRunning, Paused;
        internal (MusicPlaybackAction Action, double? Volume)? PendingCommand;
    }

    private async void OpenManualFloatingMedia(BrowserTab tab)
    {
        CloseAllPopups();
        if (!CanOpenFloatingMedia(tab) || !MusicSourceSharesCurrentScope(tab) || !openingVideoTabs.Add(tab)) return;
        var browser = tab.Browser;
        var navigation = (browser as TabWebBrowser)?.NativeNavigationVersion ?? 0;
        var revision = floatingVideoRevision;
        var lease = Guid.NewGuid().ToString("N");
        bool Current() => revision == floatingVideoRevision && CanOpenFloatingMedia(tab) && MusicSourceSharesCurrentScope(tab) &&
            ReferenceEquals(browser, tab.Browser) && (browser as TabWebBrowser)?.NativeNavigationVersion == navigation;
        try
        {
            var state = await MediaRuntimeAsync(browser, MusicPlaybackScripts.Attach(lease, MusicPlaybackPolicy.ProviderForAddress(tab.Address)), userGesture: true);
            if (!Current()) { await RetireMediaSourceAsync(tab, browser, lease); return; }
            if (state.TryGetProperty("error", out var error)) { ShowPlayerNotice("Nothing to play here", error.GetString()); return; }
            if (state.TryGetProperty("existingLease", out var existing))
            {
                if (existing.GetString() is { } id && floatingVideos.TryGetValue(id, out var open)) { open.Window.WindowState = WindowState.Normal; open.Window.Activate(); return; }
                if (floatingMediaTab == tab && floatingAudioWindow is { } audio) { audio.Activate(); return; }
                await RetireMediaSourceAsync(tab, browser, existing.GetString()!);
                if (!Current()) return;
                state = await MediaRuntimeAsync(browser, MusicPlaybackScripts.Attach(lease, MusicPlaybackPolicy.ProviderForAddress(tab.Address)), userGesture: true);
                if (!Current()) { await RetireMediaSourceAsync(tab, browser, lease); return; }
                if (state.TryGetProperty("error", out var retryError)) { ShowPlayerNotice("Nothing to play here", retryError.GetString()); return; }
                if (state.TryGetProperty("existingLease", out _)) return;
            }
            if (state.GetProperty("kind").GetString() != "video")
            {
                await RetireMediaSourceAsync(tab, browser, lease);
                if (Current()) OpenFloatingAudio(tab, automatic: false);
                return;
            }
            FloatingVideoSource? source = null;
            var window = new FloatingVideoWindow(this, (action, volume) => { if (source is not null) ControlFloatingVideo(source, action, volume); },
                () => { if (tabs.Contains(tab) && MusicSourceSharesCurrentScope(tab)) { SelectTab(tab); Activate(); } }, tab.IsPrivate);
            source = new(tab, browser, navigation, lease, window);
            floatingVideos.Add(lease, source); UpdateFloatingSourceFlag(tab);
            if (!videoCaptureGates.ContainsKey(browser)) videoCaptureGates.Add(browser, new(1, 1));
            source.PollTimer.Tick += (_, _) => PollFloatingVideo(source);
            source.FrameTimer.Tick += (_, _) => CaptureFloatingVideo(source);
            window.Closed += (_, _) => CloseFloatingVideo(source);
            window.StateChanged += (_, _) => RefreshFloatingVideoVisibility();
            window.IsVisibleChanged += (_, _) => RefreshFloatingVideoVisibility();
            window.Show();
            // Stagger newly opened windows without imposing a source count limit.
            var offset = (floatingVideos.Count - 1) % 9 * 22;
            var owner = MediaWindowGeometry.ClientBounds(this);
            MediaWindowGeometry.Apply(window, new Rect(owner.X + 32 + offset, owner.Y + 48 + offset, 560, 390));
            RefreshFloatingVideoVisibility(); PollFloatingVideo(source); CaptureFloatingVideo(source);
        }
        catch (Exception error)
        {
            if (floatingVideos.TryGetValue(lease, out var source)) CloseFloatingVideo(source);
            await RetireMediaSourceAsync(tab, browser, lease);
            if (Current()) ShowPlayerNotice("The video player couldn't open", error.Message);
        }
        finally { openingVideoTabs.Remove(tab); }
    }

    private bool OwnsFloatingVideo(FloatingVideoSource source) => !source.Retired && floatingVideos.ContainsKey(source.Lease) &&
        CanOpenFloatingMedia(source.Tab) && MusicSourceSharesCurrentScope(source.Tab) && ReferenceEquals(source.Browser, source.Tab.Browser) &&
        (source.Browser as TabWebBrowser)?.NativeNavigationVersion == source.Navigation;

    private bool CanCaptureFloatingVideo(FloatingVideoSource source) => OwnsFloatingVideo(source) && IsVisible && WindowState != WindowState.Minimized &&
        source.Window.IsVisible && source.Window.WindowState != WindowState.Minimized;

    private void RefreshFloatingVideoVisibility()
    {
        foreach (var source in floatingVideos.Values.ToArray())
        {
            if (!OwnsFloatingVideo(source)) { CloseFloatingVideo(source); continue; }
            if (CanCaptureFloatingVideo(source)) { source.PollTimer.Start(); source.FrameTimer.Start(); }
            else { source.PollTimer.Stop(); source.FrameTimer.Stop(); }
        }
    }

    private async void PollFloatingVideo(FloatingVideoSource source)
    {
        if (!OwnsFloatingVideo(source)) { CloseFloatingVideo(source); return; }
        if (source.PollRunning || !CanCaptureFloatingVideo(source)) return;
        source.PollRunning = true;
        try
        {
            if (IsTabPresented(source.Tab) && floatingViewportOverrides.Contains(source.Browser)) await ClearFloatingViewportAsync(source.Browser);
            var state = await MediaRuntimeAsync(source.Browser, MusicPlaybackScripts.Poll(source.Lease));
            if (!OwnsFloatingVideo(source)) return;
            if (!state.GetProperty("exists").GetBoolean()) { CloseFloatingVideo(source); return; }
            var playback = MusicPlaybackState.Read(state); source.Paused = playback.Paused; source.Window.Update(playback);
        }
        catch { if (OwnsFloatingVideo(source)) CloseFloatingVideo(source); }
        finally { source.PollRunning = false; }
    }

    private async void ControlFloatingVideo(FloatingVideoSource source, MusicPlaybackAction action, double? volume)
    {
        if (!OwnsFloatingVideo(source)) return;
        source.PendingCommand = (action, volume);
        if (source.CommandRunning) return;
        source.CommandRunning = true;
        try
        {
            while (source.PendingCommand is { } pending && OwnsFloatingVideo(source))
            {
                source.PendingCommand = null;
                var result = await MediaRuntimeAsync(source.Browser, MusicPlaybackScripts.Command(source.Lease, pending.Action, pending.Volume), userGesture: true);
                if (!OwnsFloatingVideo(source)) return;
                if (result.TryGetProperty("applied", out var applied) && !applied.GetBoolean()) source.Window.ShowPlaybackError("This website does not expose that playback control.");
            }
            PollFloatingVideo(source);
        }
        catch (Exception error) { if (OwnsFloatingVideo(source)) source.Window.ShowPlaybackError(error.Message); }
        finally { source.CommandRunning = false; }
    }

    private async void CaptureFloatingVideo(FloatingVideoSource source)
    {
        if (source.FrameRunning || !CanCaptureFloatingVideo(source) || source.Paused && source.Window.HasFrame) return;
        source.FrameRunning = true;
        SemaphoreSlim? gate = null;
        var acquired = false;
        try
        {
            if (!videoCaptureGates.TryGetValue(source.Browser, out gate) || !(acquired = await gate.WaitAsync(0))) return;
            if (IsTabPresented(source.Tab) && floatingViewportOverrides.Contains(source.Browser)) await ClearFloatingViewportAsync(source.Browser);
            var frame = await MediaRuntimeAsync(source.Browser, MusicPlaybackScripts.Frame(source.Lease));
            if (!CanCaptureFloatingVideo(source)) return;
            if (!frame.GetProperty("exists").GetBoolean()) { CloseFloatingVideo(source); return; }
            if (frame.TryGetProperty("unsupported", out var unavailable)) { source.Window.ShowCaptureError(unavailable.GetString()!); return; }
            if (frame.TryGetProperty("needsViewport", out _) && !IsTabPresented(source.Tab) && !floatingViewportOverrides.Contains(source.Browser))
            {
                // Hiding a native source HWND can collapse vh/% layout to zero after a website mutation.
                // Keep its last real CSS viewport while presenting it; this changes no focus or browser ownership.
                var width = frame.GetProperty("width").GetDouble(); var height = frame.GetProperty("height").GetDouble();
                if (double.IsFinite(width) && double.IsFinite(height) && width >= 1 && height >= 1 && width <= 8192 && height <= 8192)
                {
                    using var client = source.Browser.GetDevToolsClient();
                    await client.Emulation.SetDeviceMetricsOverrideAsync((int)Math.Round(width), (int)Math.Round(height), 0, false).WaitObservedAsync(TimeSpan.FromSeconds(2));
                    floatingViewportOverrides.Add(source.Browser);
                    if (!CanCaptureFloatingVideo(source)) return;
                    frame = await MediaRuntimeAsync(source.Browser, MusicPlaybackScripts.Frame(source.Lease));
                    if (!CanCaptureFloatingVideo(source)) return;
                }
            }
            if (frame.TryGetProperty("needsViewport", out _)) { source.Window.ShowCaptureError("The source video is hidden by its website. Use its original tab."); return; }
            byte[]? bytes = null;
            if (frame.TryGetProperty("data", out var data))
            {
                var address = data.GetString() ?? "";
                const string prefix = "data:image/jpeg;base64,";
                if (address.StartsWith(prefix, StringComparison.Ordinal) && address.Length <= 1536 * 1024)
                    bytes = Convert.FromBase64String(address[prefix.Length..]);
            }
            else if (frame.TryGetProperty("surface", out var surface) && surface.GetBoolean())
            {
                var width = frame.GetProperty("width").GetDouble(); var height = frame.GetProperty("height").GetDouble();
                var scale = Math.Min(1, Math.Min(960 / width, 540 / height));
                if (!double.IsFinite(scale) || scale <= 0 || !CanCaptureFloatingVideo(source)) return;
                using var client = source.Browser.GetDevToolsClient();
                var capture = await client.Page.CaptureScreenshotAsync(CaptureScreenshotFormat.Jpeg, quality: 70,
                    clip: new Viewport { X = frame.GetProperty("x").GetDouble(), Y = frame.GetProperty("y").GetDouble(), Width = width, Height = height, Scale = 1 },
                    fromSurface: true, captureBeyondViewport: false, optimizeForSpeed: true).WaitObservedAsync(TimeSpan.FromSeconds(2));
                bytes = capture.Data;
            }
            if (bytes is null) return;
            try
            {
                if (bytes.Length == 0 || bytes.Length > 1024 * 1024 || !CanCaptureFloatingVideo(source)) return;
                var bitmap = await Task.Run(() => DecodeFloatingFrame(bytes));
                if (CanCaptureFloatingVideo(source)) source.Window.SetFrame(bitmap);
            }
            finally { Array.Clear(bytes); }
        }
        catch (Exception error)
        {
            System.Diagnostics.Trace.TraceWarning("Floating source capture failed: {0}", error);
            if (CanCaptureFloatingVideo(source)) source.Window.ShowCaptureError("Video capture is unavailable for this website. Use its source tab.");
        }
        finally { if (acquired) gate!.Release(); source.FrameRunning = false; }
    }

    private static BitmapSource DecodeFloatingFrame(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        var header = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
        var width = header.PixelWidth; var height = header.PixelHeight;
        if (width <= 0 || height <= 0 || width > 16384 || height > 16384) throw new InvalidDataException("Invalid source video frame dimensions.");
        var scale = Math.Min(1, Math.Min(960d / width, 540d / height));
        stream.Position = 0;
        var bitmap = new BitmapImage(); bitmap.BeginInit(); bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.DecodePixelWidth = Math.Max(1, (int)Math.Round(width * scale)); bitmap.DecodePixelHeight = Math.Max(1, (int)Math.Round(height * scale));
        bitmap.StreamSource = stream; bitmap.EndInit(); bitmap.Freeze(); return bitmap;
    }

    private void UpdateFloatingSourceFlag(BrowserTab tab) => tab.IsFloatingMedia = floatingMediaTab == tab || floatingVideos.Values.Any(source => source.Tab == tab);

    private void CloseFloatingVideo(FloatingVideoSource source)
    {
        if (source.Retired) return;
        source.Retired = true; source.PendingCommand = null;
        source.PollTimer.Stop(); source.FrameTimer.Stop(); floatingVideos.Remove(source.Lease);
        if (!floatingVideos.Values.Any(item => ReferenceEquals(item.Browser, source.Browser))) _ = RetireFloatingViewportAsync(source.Browser);
        source.Window.Close(); UpdateFloatingSourceFlag(source.Tab);
        _ = RetireMediaSourceAsync(source.Tab, source.Browser, source.Lease);
    }

    private async Task RetireFloatingViewportAsync(ChromiumWebBrowser browser)
    {
        if (!videoCaptureGates.TryGetValue(browser, out var gate)) return;
        await gate.WaitAsync();
        try
        {
            if (floatingVideos.Values.Any(source => ReferenceEquals(source.Browser, browser))) return;
            await ClearFloatingViewportAsync(browser);
            videoCaptureGates.Remove(browser);
        }
        finally { gate.Release(); }
    }

    private async Task ClearFloatingViewportAsync(ChromiumWebBrowser browser)
    {
        if (!floatingViewportOverrides.Remove(browser)) return;
        try
        {
            using var client = browser.GetDevToolsClient();
            await client.Emulation.ClearDeviceMetricsOverrideAsync().WaitObservedAsync(TimeSpan.FromSeconds(2));
        }
        catch { /* Disposing a source destroys its DevTools viewport override as well. */ }
    }
}
