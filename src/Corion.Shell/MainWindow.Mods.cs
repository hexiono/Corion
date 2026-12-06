using System.IO;
using System.Windows;
using System.Windows.Media;

namespace Corion.Shell;

public partial class MainWindow
{
    private MediaPlayer? ambientPlayer;
    private string? ambientSource;
    private bool ambientPrivate;
    private bool ambientPlaying, ambientFailed;
    private bool ambientCompleted;

    private void OpenModsManager() => OpenModsManager(false);
    private void OpenModsManager(bool privateSound)
    {
        OpenLiveModsEditor();
    }
    // 5.0-Chromium lean: the WPF MediaPlayer loads Windows Media Player into the main
    // process, so it is created only when a Mods sound is actually set.
    private bool modsAudioReady;
    private void InitializeModsAudio() => modsAudioReady = true;
    private MediaPlayer EnsureAmbientPlayer()
    {
        if (ambientPlayer is not null) return ambientPlayer;
        var player = new MediaPlayer(); ambientPlayer = player;
        player.MediaEnded += (_, _) =>
        {
            if (ambientPlayer != player) return;
            if (!ShouldPlayAmbient()) { StopAmbient(); return; }
            var loop=ambientPrivate?DraftPreferences.PrivateAudioLoop:DraftPreferences.ModAudioLoop;
            if(!loop){ambientCompleted=true;StopAmbient();return;}
            player.Position = TimeSpan.Zero; player.Play();
        };
        player.MediaFailed += (_, e) =>
        { if (ambientPlayer == player) { ambientFailed = true; StopAmbient(); CrashLog.Write("Mods audio could not be played", e.ErrorException); } };
        return player;
    }
    private object BuildModsDashboardPayload()
    {
        var current = AppearancePreferences;
        Uri? address = null;
        try { address = ModsMediaStore.Resolve(current.ModBackground); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { CrashLog.Write("Mods wallpaper could not be opened", error); }
        var extension = Path.GetExtension(current.ModBackground).ToLowerInvariant();
        return new { backgroundUrl = address?.AbsoluteUri,
            backgroundGifUrl = address is not null && extension == ".gif" ? AmbientBackgroundResources.GifUrl(current.ModBackground) : null,
            backgroundKind = address is null ? "none" : extension is ".mp4" or ".webm" ? "video" : extension == ".gif" ? "gif" : "image",
            uiAccentColor = current.UiAccentColor };
    }
    private void ApplyModsPreferences()
    {
        if (closed) return;
        var colorText = AppearancePreferences.UiAccentColor;
        if (!SystemParameters.HighContrast && settings.Current.UiContrast != "high" && colorText.Length == 7)
        {
            var color = (Color)ColorConverter.ConvertFromString(colorText);
            var brush = new SolidColorBrush(color); brush.Freeze();
            Resources["ChromeAccent"] = brush;
            Resources["ChromeSelectedEdge"] = brush;
            // Focus is independently contrast-validated by AppearanceOptions.
            // Preserve that choice instead of deriving it from the legacy accent.
        }
        RefreshModsVisibility();
    }
    private bool ShouldPlayAmbient()
    {
        var current = DraftPreferences;
        if (closed || !IsVisible || !IsActive || WindowState == WindowState.Minimized || ambientFailed || ambientCompleted) return false;
        if(modsEdit is not null)return modsSoundPreview&&activeTab==modsEditTab;
        // Only the focused private homepage owns its soundtrack. A retained
        // normal split pane must not introduce normal ambience into this scope.
        if (activeTab is { IsPrivate: true } privateTab)
            return current.PrivateAudioEnabled && !current.PrivateAudioMuted && current.PrivateAudioVolume > 0 &&
                current.PrivateAmbientTrack.Length > 0 && !privateTab.IsBurning &&
                IsTabPresented(privateTab) && IsPrivateStartPage(privateTab.Browser.Address);
        if (IsPrivateWindow ||
            !current.ModAudioEnabled || current.ModAudioMuted || current.ModAudioVolume <= 0 ||
            current.ModAmbientTrack.Length == 0) return false;
        return tabs.Any(tab => !tab.IsPrivate && IsTabPresented(tab) &&
            (current.ModAudioScope == "home" ? IsNormalStartPage(tab.Address) :
                current.ModAudioScope == "all" ? IsNormalStartPage(tab.Address) || IsAmbientWebAddress(tab.Address, null) :
                IsAmbientWebAddress(tab.Address, current.ModAudioHosts)));
    }
    private static bool IsAmbientWebAddress(string address, string[]? hosts) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" &&
        (hosts is null || hosts.Contains(uri.Host, StringComparer.OrdinalIgnoreCase));
    private void RefreshModsVisibility()
    {
        RefreshTabSkinPlayback();
        if (inspectorTab is not null && (inspectorTab != activeTab || isFullscreen)) CloseInspector();
        if (!modsAudioReady) return;
        var preferences = DraftPreferences;
        var usePrivate = modsEdit is not null&&modsSoundPreview?modsPrivateSoundPreview:activeTab?.IsPrivate == true || IsPrivateWindow;
        var track = usePrivate ? preferences.PrivateAmbientTrack : preferences.ModAmbientTrack;
        if (ambientPlayer is null && string.IsNullOrEmpty(track)) return;
        EnsureAmbientPlayer();
        if (ambientPrivate != usePrivate || ambientSource != track)
        {
            StopAmbient(); ambientPlayer!.Close(); ambientSource = track; ambientPrivate = usePrivate; ambientFailed = ambientCompleted = false;
            try
            {
                if (ModsMediaStore.Resolve(ambientSource) is { } source) ambientPlayer.Open(source);
                else if (ambientSource.Length > 0) ambientFailed = true;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
            { ambientFailed = true; CrashLog.Write("Mods audio could not be opened", error); }
        }
        ambientPlayer!.Volume = usePrivate ? preferences.PrivateAudioVolume : preferences.ModAudioVolume;
        ambientPlayer.IsMuted = usePrivate ? preferences.PrivateAudioMuted : preferences.ModAudioMuted;
        if (ShouldPlayAmbient())
        { if (!ambientPlaying) { ambientPlaying = true; ambientPlayer.Play(); } }
        else StopAmbient();
    }
    private void StopAmbient()
    { if (ambientPlaying) { ambientPlayer?.Stop(); ambientPlaying = false; } }
    private void DisposeModsAudio()
    { StopAmbient(); ambientPlayer?.Close(); ambientPlayer = null; modsAudioReady = false; }
}
