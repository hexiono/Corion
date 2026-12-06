using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace Corion.Shell;

internal sealed record RecognizedMusic(string Title, string Artist, string ArtworkUrl = "")
{
    internal string YouTube => "https://www.youtube.com/results?search_query=" + Uri.EscapeDataString(Artist + " " + Title);
    internal string Spotify => "https://open.spotify.com/search/" + Uri.EscapeDataString(Artist + " " + Title);
}

internal static class MusicRecognitionService
{
    [DllImport("corion_music.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int corion_music_signature([In] short[] samples, int count, [Out] byte[] output, int capacity);
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false,
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate }) { Timeout = TimeSpan.FromSeconds(20) };

    internal static async Task<RecognizedMusic?> RecognizeAsync(short[] pcm, CancellationToken cancellation)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation); timeout.CancelAfter(TimeSpan.FromSeconds(20)); cancellation = timeout.Token;
        var output = new byte[262144]; string signature;
        try
        {
            cancellation.ThrowIfCancellationRequested();
            var length = await Task.Run(() => corion_music_signature(pcm, pcm.Length, output, output.Length), cancellation).ConfigureAwait(false);
            if (length <= 0 || length > output.Length) throw new InvalidOperationException("The audio fingerprint could not be created. Try again with clearer music.");
            signature = Encoding.UTF8.GetString(output, 0, length);
        }
        finally { MicrophoneSampleCapture.Wipe(pcm); Array.Clear(output); }
        cancellation.ThrowIfCancellationRequested();
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var endpoint = "https://amp.shazam.com/discovery/v5/en/US/iphone/-/tag/" + Guid.NewGuid().ToString().ToUpperInvariant() + "/" + Guid.NewGuid().ToString().ToUpperInvariant() + "?sync=true";
        var payload = JsonSerializer.Serialize(new { timezone = "Etc/UTC", signature = new { uri = signature, samplems = pcm.Length * 1000 / MicrophoneSampleCapture.SampleRate }, timestamp, context = new { }, geolocation = new { } });
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = new StringContent(payload, Encoding.UTF8, "application/json") };
        request.Headers.TryAddWithoutValidation("User-Agent", "Shazam/14.1.0 Corion/" + ReleaseInfo.Number); request.Headers.TryAddWithoutValidation("X-Shazam-Platform", "IPHONE"); request.Headers.TryAddWithoutValidation("X-Shazam-AppVersion", "14.1.0"); request.Headers.TryAddWithoutValidation("Accept-Language", "en-US");
        using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException("The community recognition service is unavailable (HTTP " + (int)response.StatusCode + "). Try later.");
        if (response.Content.Headers.ContentLength is > 1048576) throw new InvalidDataException("Recognition response exceeded its limit.");
        await using var stream = await response.Content.ReadAsStreamAsync(cancellation).ConfigureAwait(false);
        using var memory = new MemoryStream(); var buffer = new byte[8192]; int read;
        while ((read = await stream.ReadAsync(buffer, cancellation).ConfigureAwait(false)) > 0) { if (memory.Length + read > 1048576) throw new InvalidDataException("Recognition response exceeded its limit."); await memory.WriteAsync(buffer.AsMemory(0, read), cancellation).ConfigureAwait(false); }
        using var json = JsonDocument.Parse(memory.ToArray(), new JsonDocumentOptions { MaxDepth = 32 });
        return ParseResponse(json.RootElement);
    }
    internal static RecognizedMusic? ParseResponse(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("track", out var track) || track.ValueKind != JsonValueKind.Object) return null;
        var title = Text(track, "title"); var artist = Text(track, "subtitle"); var artwork = string.Empty;
        if (track.TryGetProperty("images", out var images) && images.ValueKind == JsonValueKind.Object)
        {
            foreach (var key in new[] { "coverarthq", "coverart" })
                if (images.TryGetProperty(key, out var image) && image.ValueKind == JsonValueKind.String && MemoryMusicArtwork.TryRemoteAddress(image.GetString(), out var uri))
                { artwork = uri!.AbsoluteUri; break; }
        }
        return string.IsNullOrWhiteSpace(title) ? null : new RecognizedMusic(title, artist, artwork);
    }
    private static string Text(JsonElement element, string key) => element.TryGetProperty(key, out var text) && text.ValueKind == JsonValueKind.String ? (text.GetString() ?? string.Empty)[..Math.Min(text.GetString()?.Length ?? 0, 256)] : string.Empty;
}
