using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Corion.Shell;

if (args.Contains("--live-video-fixture", StringComparer.Ordinal)) { await LiveVideoFixture.RunAsync(); return; }

static void Assert(bool condition, string message) { if (!condition) throw new Exception(message); }
var assembly = typeof(MusicRecognitionService).Assembly;
var widgetLayoutType = assembly.GetType("Corion.Shell.MediaWidgetLayout");
Assert(widgetLayoutType is not null, "Normalized editable music widget layout is missing.");
var layout = MediaWidgetLayout.Capture(new Rect(200, 100, 1000, 800), new Rect(700, 300, 300, 320));
Assert(layout == new MediaWidgetLayout(.5, .25, .3, .4), "Widget bounds were not normalized to owner client pixels.");
Assert(layout.Resolve(new Rect(-1200, 0, 2000, 1600)) == new Rect(-200, 400, 600, 640), "Widget layout did not scale on a different monitor.");
Assert(new MediaWidgetLayout(-3, 2, .2, 1.3).Normalize() == new MediaWidgetLayout(-3, 2, .2, 1.3), "Valid external widget positions were pulled inside the owner.");
Assert(new MediaWidgetLayout(double.NaN, double.PositiveInfinity, .01, 90).Normalize() == new MediaWidgetLayout(.66, .48, .12, 2), "Unsafe widget geometry was not normalized.");
try { MediaWidgetLayout.Validate(new(double.NaN)); throw new Exception("Invalid widget geometry accepted."); } catch (ArgumentException) { }
Console.WriteLine("PASS: editable widget geometry round trips owner pixels, scales across monitors, preserves external positions and bounds invalid input.");
Assert(assembly.GetType("Corion.Shell.MusicPlaybackPolicy") is not null, "Playback source and private-scope policy is missing.");
Assert(MusicPlaybackPolicy.Matches("https://open.spotify.com/track/fixture", "spotify", ""), "Spotify source did not match.");
Assert(!MusicPlaybackPolicy.Matches("https://open.spotify.com.evil.test/", "spotify", ""), "A lookalike provider matched.");
Assert(!MusicPlaybackPolicy.Matches("http://open.spotify.com/", "spotify", ""), "An insecure provider matched.");
Assert(MusicPlaybackPolicy.Matches("https://music.apple.com/us/song/example", "apple", ""), "Apple Music source did not match.");
Assert(MusicPlaybackPolicy.Matches("https://player.example/track/2", "custom", "https://player.example/library"), "Custom player changed its original origin.");
Assert(!MusicPlaybackPolicy.Matches("https://player.example:444/", "custom", "https://player.example/"), "A different custom origin matched.");
foreach (var invalid in new[] { "http://music.example/", "https://user:secret@music.example/", "javascript:alert(1)", "https://music.example/a b" })
{ try { MusicPlaybackPolicy.RequireCustomUrl(invalid); throw new Exception("Invalid custom URL accepted."); } catch (ArgumentException) { } }
Assert(MusicPlaybackPolicy.SameScope(false, "normal-one", false, "normal-two"), "Normal sources could not share their profile.");
Assert(!MusicPlaybackPolicy.SameScope(true, "private-a", false, "normal"), "Private artwork could leak to normal scope.");
Assert(!MusicPlaybackPolicy.SameScope(true, "private-a", true, "private-b"), "Independent private sessions shared music results.");
Assert(MusicPlaybackPolicy.SameScope(true, "private-a", true, "private-a"), "Private source could not control its own session.");
Console.WriteLine("PASS: provider URLs, spoofed origins, credential rejection and normal/private session boundaries.");

using (var match = JsonDocument.Parse("""{"track":{"title":"Fixture Song","subtitle":"Test Artist","images":{"coverarthq":"https://images.example/cover.png"}}}"""))
{
    var song = MusicRecognitionService.ParseResponse(match.RootElement)!;
    Assert(song.Title == "Fixture Song" && song.Artist == "Test Artist" && song.ArtworkUrl == "https://images.example/cover.png", "Recognition metadata was lost.");
    Assert(song.Spotify.Contains("Test%20Artist%20Fixture%20Song", StringComparison.Ordinal), "Search link was not escaped.");
}
using (var unsafeArt = JsonDocument.Parse("""{"track":{"title":"Song","images":{"coverart":"file:///secret.png"}}}"""))
    Assert(MusicRecognitionService.ParseResponse(unsafeArt.RootElement)!.ArtworkUrl == "", "Unsafe recognition artwork was accepted.");
using (var noMatch = JsonDocument.Parse("""{"matches":[]}""")) Assert(MusicRecognitionService.ParseResponse(noMatch.RootElement) is null, "No-match fixture produced a song.");
Console.WriteLine("PASS: recognition match, no-match, artwork validation and search escaping without a microphone or service request.");

var installedStart = "file:///C:/Corion/Pages/start.html";
var importedName = new string('a', 64) + ".gif";
Assert(AmbientBackgroundResources.TrustedFrame(installedStart, installedStart, true, installedStart), "Installed start frame could not read its GIF.");
foreach (var other in new[] { "https://site.example/", "file:///C:/Other/start.html", "file:///C:/Corion/Pages/private.html", installedStart + "?untrusted=1" })
    Assert(!AmbientBackgroundResources.TrustedFrame(other, installedStart, true, installedStart), "An unrelated document could read profile GIF bytes.");
Assert(!AmbientBackgroundResources.TrustedFrame(installedStart, "https://site.example/", true, installedStart), "A website top frame could read profile GIF bytes.");
Assert(!AmbientBackgroundResources.TrustedFrame(installedStart, installedStart, false, installedStart), "An iframe could read profile GIF bytes.");
Assert(AmbientBackgroundResources.AssetFromRequest(AmbientBackgroundResources.GifUrl(importedName), "GET") == importedName, "Hashed GIF resource URL failed.");
foreach (var invalid in new[] { "corion-bg://gif/settings.json", "corion-bg://gif/..%2Fsettings.json", "corion-bg://other/" + importedName, "corion-bg://gif/" + importedName + "?x=1", "corion-bg://user@ gif/" + importedName })
    Assert(AmbientBackgroundResources.AssetFromRequest(invalid, "GET") is null, "A non-GIF profile resource was accepted.");
Assert(AmbientBackgroundResources.AssetFromRequest(AmbientBackgroundResources.GifUrl(importedName), "POST") is null, "Non-GET GIF request accepted.");
Console.WriteLine("PASS: native GIF scheme restricts exact installed main frame, hashed GIF names and GET requests; websites/private pages/iframes cannot read profile bytes.");

foreach (var address in new[] { "http://images.example/cover.png", "https://localhost/x", "https://10.1.2.3/x", "https://192.168.1.2/x", "https://169.254.169.254/x", "https://user:pass@images.example/x", "data:image/png;base64,AAAA", "https://home.local/x" })
    Assert(!MemoryMusicArtwork.TryRemoteAddress(address, out _), "Private/unsafe artwork destination accepted: " + address);
Assert(MemoryMusicArtwork.IsPublicAddress(IPAddress.Parse("8.8.8.8")), "A public artwork destination was rejected.");
Assert(!MemoryMusicArtwork.IsPublicAddress(IPAddress.Parse("::ffff:192.168.1.1")), "Mapped private IPv4 destination accepted.");
var prepares = 0;
using (var loader = new MemoryMusicArtwork((address, _, _) => { prepares++; return address; }, new FixtureHandler((_, _) => Task.FromResult(ImageResponse(new byte[] { 1, 2, 3 })))))
{
    Assert((await loader.DownloadAsync("https://images.example/x", "https://player.example/", "private-a", CancellationToken.None))!.Length == 3, "Private memory image fixture failed.");
    Assert(prepares == 0, "Private artwork entered normal shield history.");
    Assert((await loader.DownloadAsync("https://images.example/x", "https://player.example/", null, CancellationToken.None))!.Length == 3 && prepares == 1, "Normal artwork bypassed its shield.");
}
using (var oversized = new MemoryMusicArtwork(handler: new FixtureHandler((_, _) => Task.FromResult(ImageResponse(new byte[MemoryMusicArtwork.MaximumBytes + 1])))))
    Assert(await oversized.DownloadAsync("https://images.example/x", "https://player.example/", null, CancellationToken.None) is null, "Artwork header byte limit failed.");
using (var streamed = new MemoryMusicArtwork(handler: new FixtureHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new FixtureStreamContent(MemoryMusicArtwork.MaximumBytes + 1) }))))
    Assert(await streamed.DownloadAsync("https://images.example/x", "https://player.example/", null, CancellationToken.None) is null, "Chunked artwork exceeded the streamed byte limit.");
using (var redirect = new MemoryMusicArtwork(handler: new FixtureHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Redirect) { Headers = { Location = new Uri("http://images.example/x") } }))))
    Assert(await redirect.DownloadAsync("https://images.example/x", "https://player.example/", null, CancellationToken.None) is null, "Artwork HTTPS downgrade followed.");
using (var cancellation = new CancellationTokenSource())
using (var slow = new MemoryMusicArtwork(handler: new FixtureHandler(async (_, token) => { await Task.Delay(Timeout.Infinite, token); return ImageResponse([]); })))
{
    cancellation.CancelAfter(30);
    try { await slow.DownloadAsync("https://images.example/x", "https://player.example/", null, cancellation.Token); throw new Exception("Artwork cancellation did not abort."); } catch (OperationCanceledException) { }
}
Console.WriteLine("PASS: bounded anonymous artwork, normal shield use, no private history callback, HTTPS redirects and cancellation.");

var output = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../obj/fixtures")); Directory.CreateDirectory(output);
await RunSta(() =>
{
    var pixels = new byte[16 * 16 * 4];
    for (var y = 0; y < 16; y++) for (var x = 0; x < 16; x++)
    { var offset = (y * 16 + x) * 4; pixels[offset] = (byte)(60 + x * 10); pixels[offset + 1] = (byte)(30 + y * 12); pixels[offset + 2] = (byte)(235 - x * 6); }
    var bitmap = BitmapSource.Create(16, 16, 96, 96, PixelFormats.Bgr32, null, pixels, 16 * 4);
    var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap)); using var memory = new MemoryStream(); encoder.Save(memory);
    var cover = (BitmapSource)MemoryMusicArtwork.Decode(memory.ToArray())!;
    var tallPixels = new byte[100 * 1000 * 4];
    var tall = BitmapSource.Create(100, 1000, 96, 96, PixelFormats.Bgr32, null, tallPixels, 400);
    var tallEncoder = new PngBitmapEncoder(); tallEncoder.Frames.Add(BitmapFrame.Create(tall)); using var tallStream = new MemoryStream(); tallEncoder.Save(tallStream);
    var decodedFrame = (BitmapSource)typeof(MainWindow).GetMethod("DecodeFloatingFrame", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, [tallStream.ToArray()])!;
    Assert(decodedFrame.PixelWidth == 54 && decodedFrame.PixelHeight == 540 && decodedFrame.IsFrozen, "Portrait video frames exceeded capture bounds or changed aspect ratio.");
    Assert(cover.IsFrozen && cover.PixelWidth == 320 && cover.PixelHeight == 320, "Artwork was not bounded and frozen.");
    var vinyl = new VinylArtworkView(withSleeve: true); vinyl.SetArtwork(cover); vinyl.SetSpinning(true);
    Assert(ReferenceEquals(vinyl.Artwork, cover), "The sleeve replaced its transient artwork.");
    var canvas = (System.Windows.Controls.Canvas)vinyl.Child;
    var record = (System.Windows.Controls.Canvas)canvas.Children[0];
    var label = (System.Windows.Shapes.Ellipse)record.Children[record.Children.Count - 2];
    Assert(ReferenceEquals(((ImageBrush)label.Fill).ImageSource, cover), "Record center and sleeve use different covers.");
    Render(vinyl, Path.Combine(output, "vinyl-sleeve.png"));
    vinyl.Dispose(); Assert(vinyl.Artwork is null && !vinyl.IsSpinning, "Artwork or rotation survived disposal.");
    var finder = new VinylArtworkView(withSleeve: false); Render(finder, Path.Combine(output, "finder-vinyl.png")); finder.Dispose();

    var owner = new MainWindow();
    owner.Resources["ChromeText"] = Brushes.WhiteSmoke; owner.Resources["ChromeSecondaryText"] = Brushes.LightGray;
    var buttonStyle = new Style(typeof(System.Windows.Controls.Button)); buttonStyle.Setters.Add(new Setter(System.Windows.Controls.Control.BackgroundProperty, new SolidColorBrush(Color.FromRgb(38, 38, 40))));
    buttonStyle.Setters.Add(new Setter(System.Windows.Controls.Control.ForegroundProperty, Brushes.White)); buttonStyle.Setters.Add(new Setter(System.Windows.Controls.Control.PaddingProperty, new Thickness(11, 5, 11, 5)));
    owner.Resources["BookmarkDialogButton"] = buttonStyle; owner.Resources["FlyoutPrimaryButton"] = buttonStyle; owner.Resources["FlyoutSurfaceStyle"] = new Style(typeof(System.Windows.Controls.Border));
    var flags = BindingFlags.Instance | BindingFlags.NonPublic;
    void Invoke(string method, params object[] args) => typeof(MainWindow).GetMethod(method, flags)!.Invoke(owner, args);
    void Set(string field, object value) => typeof(MainWindow).GetField(field, flags)!.SetValue(owner, value);
    object? Get(string field) => typeof(MainWindow).GetField(field, flags)!.GetValue(owner);
    Invoke("InitializeMusicFinder");
    owner.activeTab = new BrowserTab { IsPrivate = true, Session = new SessionFixture { SessionId = "private-a" } };
    Set("musicRecognitionPrivate", true); Set("musicRecognitionScope", "private-a"); Set("recognizedMusic", new RecognizedMusic("Secret fixture song", "Test artist"));
    Invoke("OpenRecognizedMusic", true);
    Assert(owner.LastOpenedPrivate && owner.LastOpenedAddress!.StartsWith("https://open.spotify.com/", StringComparison.Ordinal), "A private recognition search opened in normal scope.");
    var finderView = (VinylArtworkView)Get("musicFinderVinyl")!; finderView.SetArtwork(cover);
    Set("recognizedMusic", new RecognizedMusic("Secret fixture song", "Test artist"));
    owner.activeTab = new BrowserTab { IsPrivate = false }; Invoke("RefreshMusicPlaybackScope");
    Assert(Get("recognizedMusic") is null && finderView.Artwork is null, "Private recognition metadata/artwork survived a normal scope switch.");
    Invoke("DisposeMusicFinder"); Invoke("DisposeMusicPlaybackWidget");
    var window = new FloatingAudioWindow(owner, _ => { }, () => { }, isPrivate: false, automatic: true);
    window.SetArtwork(cover); window.Update(new MusicPlaybackState("Fixture track", "Test artist", "", false, true, true, false, false, true, false));
    Render((FrameworkElement)window.Content, Path.Combine(output, "playback-widget.png"), 450, 385); window.Close(); owner.Close();
});
Console.WriteLine("PASS: bounded WPF artwork decode, identical sleeve/record cover, render and disposal.");
Console.WriteLine("PASS: delivered finder private search action retains private scope; normal scope switch clears recognition metadata and artwork.");
var scripts = new { attach = MusicPlaybackScripts.Attach("fixture-lease", "custom"), attachSecond = MusicPlaybackScripts.Attach("second-lease", "custom"), pollSecond = MusicPlaybackScripts.Poll("second-lease"), retireSecond = MusicPlaybackScripts.Retire("second-lease"), attachAutomatic = MusicPlaybackScripts.Attach("fixture-lease", "custom", audioOnly: true), attachSpotify = MusicPlaybackScripts.Attach("fixture-lease", "spotify"),
    attachApple = MusicPlaybackScripts.Attach("fixture-lease", "apple"), poll = MusicPlaybackScripts.Poll("fixture-lease"), stale = MusicPlaybackScripts.Command("retired-lease", MusicPlaybackAction.Toggle),
    toggle = MusicPlaybackScripts.Command("fixture-lease", MusicPlaybackAction.Toggle), stop = MusicPlaybackScripts.Command("fixture-lease", MusicPlaybackAction.Stop),
    previous = MusicPlaybackScripts.Command("fixture-lease", MusicPlaybackAction.Previous), next = MusicPlaybackScripts.Command("fixture-lease", MusicPlaybackAction.Next),
    repeat = MusicPlaybackScripts.Command("fixture-lease", MusicPlaybackAction.Repeat), retire = MusicPlaybackScripts.Retire("fixture-lease"),
    volume = MusicPlaybackScripts.Command("fixture-lease", MusicPlaybackAction.Volume, .25), mute = MusicPlaybackScripts.Command("fixture-lease", MusicPlaybackAction.ToggleMute),
    frame = MusicPlaybackScripts.Frame("fixture-lease"), frameSecond = MusicPlaybackScripts.Frame("second-lease") };
await File.WriteAllTextAsync(Path.Combine(output, "scripts.json"), JsonSerializer.Serialize(scripts));
Console.WriteLine("Playback scripts and isolated WPF renders: " + output);

static HttpResponseMessage ImageResponse(byte[] bytes)
{ var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) }; response.Content.Headers.ContentType = new("image/png"); return response; }
static Task RunSta(Action action)
{
    var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var thread = new Thread(() => { try { action(); ready.SetResult(); } catch (Exception error) { ready.SetException(error); } }); thread.SetApartmentState(ApartmentState.STA); thread.Start(); return ready.Task;
}
static void Render(FrameworkElement element, string path, int width = 310, int height = 220)
{
    element.Width = width; element.Height = height; element.Measure(new Size(width, height)); element.Arrange(new Rect(0, 0, width, height)); element.UpdateLayout();
    var target = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32); target.Render(element);
    var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(target)); using var file = File.Create(path); encoder.Save(file);
}

internal sealed class FixtureHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
{ protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation) => send(request, cancellation); }
internal sealed class FixtureStreamContent : HttpContent
{
    private readonly byte[] content;
    internal FixtureStreamContent(int count) { content = new byte[count]; Headers.ContentType = new("image/png"); }
    protected override bool TryComputeLength(out long length) { length = 0; return false; }
    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => stream.WriteAsync(content).AsTask();
}

namespace Corion.Shell
{
    internal static class MicrophoneSampleCapture
    {
        internal const int SampleRate = 16000;
        internal static void Wipe(short[] samples) => Array.Clear(samples);
        internal static Task<short[]> CaptureAsync(IProgress<int> progress, CancellationToken cancellation) => throw new Exception("This isolated test never opens a physical microphone.");
    }
    internal static class ReleaseInfo { internal const string Number = "3.00"; }
}
