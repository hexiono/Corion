using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Corion.Shell;

public partial class MainWindow
{
    private Popup? musicFinderPopup;
    private TextBlock? musicFinderStatus, musicFinderResult;
    private Button? musicListen, musicCancel, musicYouTube, musicSpotify;
    private VinylArtworkView? musicFinderVinyl;
    private CancellationTokenSource? musicRecognitionCancellation;
    private RecognizedMusic? recognizedMusic;
    private bool musicConsentPending, musicRecognitionPrivate;
    private string? musicRecognitionScope;
    private long musicFinderGeneration;
    private const string MusicFinderIntroduction = "Identify a song with a short microphone sample. Uses the unofficial community Shazam service.";

    private void InitializeMusicFinder()
    {
        // UI preview: rebuilt in the installer style. Centred: heading, record with a glow ring that pulses while
        // listening, a full-width white button, then the result and YouTube / Spotify side by side.
        var body = new StackPanel { Margin = new Thickness(26, 24, 26, 24), Width = 320 };
        var heading = new TextBlock { Text = "Music finder", FontSize = 24, FontWeight = FontWeights.SemiBold, FontFamily = CorionStyledWindow.Display, HorizontalAlignment = HorizontalAlignment.Center };
        heading.SetResourceReference(TextBlock.ForegroundProperty, "ChromeText"); body.Children.Add(heading);
        var subtitle = new TextBlock { Text = "Listen. Find. Play.", FontSize = 13, Margin = new Thickness(0, 4, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
        subtitle.SetResourceReference(TextBlock.ForegroundProperty, "ChromeSecondaryText"); body.Children.Add(subtitle);
        var stage = new Grid { Width = 230, Height = 230, Margin = new Thickness(0, 14, 0, 10), HorizontalAlignment = HorizontalAlignment.Center };
        var glow = new System.Windows.Shapes.Ellipse { Opacity = 0.35, IsHitTestVisible = false, RenderTransformOrigin = new Point(0.5, 0.5),
            Fill = new RadialGradientBrush(Color.FromArgb(0x55, 0xE0, 0xA7, 0x74), Color.FromArgb(0, 0xE0, 0xA7, 0x74)), RenderTransform = new ScaleTransform(1, 1) };
        var ring = new System.Windows.Shapes.Ellipse { Width = 200, Height = 200, Stroke = CorionStyledWindow.Frozen("#26FFFFFF"), StrokeThickness = 1, IsHitTestVisible = false };
        stage.Children.Add(glow); stage.Children.Add(ring);
        musicFinderVinyl = new VinylArtworkView(withSleeve: false) { Width = 164, Height = 176, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        stage.Children.Add(musicFinderVinyl); body.Children.Add(stage);
        musicListen = MusicButton("Look for music", (_, _) => ListenForMusic()); musicListen.Style = (Style)FindResource("FlyoutPrimaryButton");
        musicListen.HorizontalAlignment = HorizontalAlignment.Stretch; musicListen.MinHeight = 40; body.Children.Add(musicListen);
        musicCancel = MusicButton("Stop listening", (_, _) => musicRecognitionCancellation?.Cancel()); musicCancel.Visibility = Visibility.Collapsed;
        musicCancel.HorizontalAlignment = HorizontalAlignment.Stretch; musicCancel.MinHeight = 40; body.Children.Add(musicCancel);
        // Pulse the glow while a recognition runs (the Stop button is only visible then).
        musicCancel.IsVisibleChanged += (_, _) =>
        {
            var scale = (ScaleTransform)glow.RenderTransform;
            if (musicCancel.IsVisible && MotionEnabled)
            {
                var pulse = new System.Windows.Media.Animation.DoubleAnimation(0.9, 1.12, TimeSpan.FromMilliseconds(900)) { AutoReverse = true, RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever, EasingFunction = new System.Windows.Media.Animation.SineEase() };
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, pulse); scale.BeginAnimation(ScaleTransform.ScaleYProperty, pulse);
                glow.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0.35, 1, TimeSpan.FromMilliseconds(300)));
            }
            else
            {
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, null); scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                glow.BeginAnimation(OpacityProperty, null); glow.Opacity = musicCancel.IsVisible ? 1 : 0.35;
            }
        };
        musicFinderStatus = new TextBlock { Text = MusicFinderIntroduction, TextWrapping = TextWrapping.Wrap, FontSize = 12.5, Margin = new Thickness(0, 12, 0, 0), TextAlignment = TextAlignment.Center, LineHeight = 18 };
        musicFinderStatus.SetResourceReference(TextBlock.ForegroundProperty, "ChromeSecondaryText"); body.Children.Add(musicFinderStatus);
        musicFinderResult = new TextBlock { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold, FontSize = 17, Margin = new Thickness(0, 14, 0, 6), TextAlignment = TextAlignment.Center, FontFamily = CorionStyledWindow.Display };
        musicFinderResult.SetResourceReference(TextBlock.ForegroundProperty, "ChromeText"); body.Children.Add(musicFinderResult);
        musicYouTube = MusicButton("YouTube", (_, _) => OpenRecognizedMusic(false)); musicSpotify = MusicButton("Spotify", (_, _) => OpenRecognizedMusic(true));
        musicYouTube.Visibility = musicSpotify.Visibility = Visibility.Collapsed;
        var links = new UniformGrid { Columns = 2, Margin = new Thickness(0, 4, 0, 0) };
        musicYouTube.Margin = new Thickness(0, 6, 5, 0); musicSpotify.Margin = new Thickness(5, 6, 0, 0);
        links.Children.Add(musicYouTube); links.Children.Add(musicSpotify); body.Children.Add(links);
        var scroll = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var surface = new Border { Child = scroll, MaxHeight = Math.Max(180, SystemParameters.WorkArea.Height - 100), Style = (Style)FindResource("FlyoutSurfaceStyle"), Padding = new Thickness(0), CornerRadius = new CornerRadius(16) };
        musicFinderPopup = new Popup { Child = surface, Placement = PlacementMode.Bottom, PlacementTarget = MusicFinderButton, StaysOpen = false, AllowsTransparency = true };
        musicFinderPopup.Resources.MergedDictionaries.Add(Resources);
        surface.PreviewKeyDown += ToolbarPopupKeyDown; musicFinderPopup.Opened += ToolbarPopupOpened;
        musicFinderPopup.Opened += (_, _) => surface.MaxHeight = Math.Max(180, SystemParameters.WorkArea.Height - 100); musicFinderPopup.Closed += ToolbarPopupClosed;
        musicFinderPopup.Closed += (_, _) => { if (!musicConsentPending) ResetMusicFinder(); };
    }

    private Button MusicButton(string title, RoutedEventHandler click)
    { var button = new Button { Content = title, Style = (Style)FindResource("BookmarkDialogButton"), Margin = new Thickness(0, 6, 0, 0) }; button.Click += click; return button; }

    private void OpenMusicFinder(object sender, RoutedEventArgs e)
    {
        if (closed || musicFinderPopup is null) return;
        RefreshMusicFinderScope();
        var anchor = MusicFinderButton.IsVisible ? MusicFinderButton : MenuButton;
        musicFinderPopup.PlacementTarget = anchor;
        // From the ≡ menu: right-align under ≡ (body 320 + margins 52), as Downloads does, so it stays inside the window.
        musicFinderPopup.HorizontalOffset = anchor == MenuButton ? MenuButton.ActualWidth - 372 : 0;
        ToggleToolbarPopup(musicFinderPopup, anchor);
    }

    private bool MusicFinderSharesCurrentScope() => MusicPlaybackPolicy.SameScope(musicRecognitionPrivate, musicRecognitionScope,
        activeTab?.IsPrivate ?? IsPrivateWindow, activeTab?.Session.SessionId);
    private void RefreshMusicFinderScope()
    { if ((musicRecognitionCancellation is not null || recognizedMusic is not null) && !MusicFinderSharesCurrentScope()) ResetMusicFinder(); }

    private async void ListenForMusic()
    {
        if (closed || clearingBrowsingData || musicRecognitionCancellation is not null || musicFinderPopup is null) return;
        var source = activeTab;
        var privateScope = source?.IsPrivate ?? IsPrivateWindow; var session = source?.Session.SessionId;
        musicConsentPending = true;
        MessageBoxResult permission;
        try
        {
            permission = CorionMessageBox.Show(this, "Allow Corion to use your microphone for 12 seconds to find this song?\n\nAn acoustic fingerprint is sent to Shazam's online service through an unofficial community integration. The recording stays in memory and is discarded; no recording file or music history is saved.\n\nWindows microphone privacy settings still apply.", "Corion · Microphone permission", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        }
        finally { musicConsentPending = false; }
        if (closed || clearingBrowsingData || permission != MessageBoxResult.Yes ||
            !MusicPlaybackPolicy.SameScope(privateScope, session, activeTab?.IsPrivate ?? IsPrivateWindow, activeTab?.Session.SessionId)) return;
        if (!musicFinderPopup.IsOpen) OpenMusicFinder(MusicFinderButton, new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        if (!musicFinderPopup.IsOpen) return;
        using var cancellation = new CancellationTokenSource(); musicRecognitionCancellation = cancellation; short[]? pcm = null;
        var generation = ++musicFinderGeneration; musicRecognitionPrivate = privateScope; musicRecognitionScope = session;
        recognizedMusic = null; musicFinderResult!.Text = string.Empty; musicYouTube!.Visibility = musicSpotify!.Visibility = Visibility.Collapsed;
        musicFinderVinyl!.SetArtwork(null); musicFinderVinyl.SetSpinning(AppearanceOptions.From(AppearancePreferences).Playback != "still");
        musicListen!.IsEnabled = false; musicCancel!.Visibility = Visibility.Visible;
        bool Current() => !closed && !clearingBrowsingData && generation == musicFinderGeneration && musicRecognitionCancellation == cancellation && musicFinderPopup.IsOpen && MusicFinderSharesCurrentScope();
        var progress = new Progress<int>(seconds => { if (Current() && !cancellation.IsCancellationRequested) musicFinderStatus!.Text = "Listening · " + seconds + " seconds remaining"; });
        try
        {
            pcm = await MicrophoneSampleCapture.CaptureAsync(progress, cancellation.Token); cancellation.Token.ThrowIfCancellationRequested();
            if (!Current()) return;
            musicFinderStatus!.Text = "Finding the song…";
            var result = await MusicRecognitionService.RecognizeAsync(pcm, cancellation.Token); cancellation.Token.ThrowIfCancellationRequested();
            if (!Current()) return;
            recognizedMusic = result; musicFinderVinyl.SetSpinning(false);
            musicFinderStatus.Text = result is null ? "No match found. Try clearer music, then listen again." : "Song found. Choose where to search for it.";
            if (result is not null)
            {
                musicFinderResult.Text = result.Title + "\n" + result.Artist; musicYouTube.Visibility = musicSpotify.Visibility = Visibility.Visible;
                if (result.ArtworkUrl.Length > 0)
                {
                    var image = await MusicArtwork.LoadAsync(result.ArtworkUrl, "https://www.shazam.com/", privateScope ? session ?? "private" : null, cancellation.Token);
                    if (Current() && !cancellation.IsCancellationRequested) musicFinderVinyl.SetArtwork(image);
                }
            }
        }
        catch (OperationCanceledException) { if (Current()) musicFinderStatus!.Text = cancellation.IsCancellationRequested ? "Listening stopped. No recording was saved." : "The recognition service timed out. Try again later."; }
        catch (Exception error) { if (Current()) musicFinderStatus!.Text = error is System.Net.Http.HttpRequestException ? "Cannot reach the recognition service. Check your connection and try again." : "Recognition failed. " + error.Message; }
        finally
        {
            if (pcm is not null) MicrophoneSampleCapture.Wipe(pcm);
            if (musicRecognitionCancellation == cancellation) musicRecognitionCancellation = null;
            if (!closed && generation == musicFinderGeneration)
            { musicFinderVinyl.SetSpinning(false); musicListen!.IsEnabled = true; musicCancel!.Visibility = Visibility.Collapsed; }
            else if (!closed && musicRecognitionCancellation is null) { musicListen!.IsEnabled = true; musicCancel!.Visibility = Visibility.Collapsed; }
        }
    }

    private void OpenRecognizedMusic(bool spotify)
    {
        if (recognizedMusic is not { } song || closed || clearingBrowsingData || !MusicFinderSharesCurrentScope()) return;
        var isPrivate = musicRecognitionPrivate; var address = spotify ? song.Spotify : song.YouTube;
        CloseAllPopups(); AddTab(address, isPrivate: isPrivate);
    }

    private void ResetMusicFinder()
    {
        musicFinderGeneration++; musicRecognitionCancellation?.Cancel(); recognizedMusic = null; musicRecognitionScope = null;
        musicFinderVinyl?.Dispose();
        if (musicFinderResult is not null) musicFinderResult.Text = string.Empty;
        if (musicFinderStatus is not null) musicFinderStatus.Text = MusicFinderIntroduction;
        if (musicYouTube is not null) musicYouTube.Visibility = Visibility.Collapsed;
        if (musicSpotify is not null) musicSpotify.Visibility = Visibility.Collapsed;
    }
    private void DisposeMusicFinder() { ResetMusicFinder(); if (musicFinderPopup is not null) musicFinderPopup.IsOpen = false; }
}
