using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using CefSharp;

namespace Corion.Shell;

/// <summary>
/// Ads in YouTube videos embedded on other sites (6 Dec 2026: a skippable "Sponsored" video before a YouTube post on
/// Reddit). Shield's page scripts don't reach a cross-site iframe (see BravePageFilter), so the embed's player answer
/// (/youtubei/v1/player) is cleaned on the network instead: the ad lists are removed and the video plays without them.
/// Anything that isn't JSON passes through untouched.
/// </summary>
internal static class YouTubeEmbedAds
{
    private const int MaximumBytes = 8 * 1024 * 1024;
    private static readonly string[] AdKeys = ["adPlacements", "playerAds", "adSlots", "adBreakHeartbeatParams"];

    internal static bool IsYouTubeHost(string host) =>
        host is "youtube.com" or "youtube-nocookie.com" ||
        host.EndsWith(".youtube.com", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".youtube-nocookie.com", StringComparison.OrdinalIgnoreCase);

    /// <summary>The player answer of a YouTube embed on another site.</summary>
    internal static bool Applies(string url, string pageHost) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == "https" && IsYouTubeHost(uri.Host) &&
        uri.AbsolutePath == "/youtubei/v1/player" && !IsYouTubeHost(pageHost);

    /// <summary>The same JSON without its ad lists; null when nothing changed or it isn't a JSON object.</summary>
    internal static byte[]? Prune(byte[] body)
    {
        try
        {
            if (JsonNode.Parse(body) is not JsonObject root) return null;
            var changed = false;
            foreach (var key in AdKeys) changed |= root.Remove(key);
            if (!changed) return null; using var buffer = new MemoryStream(); using (var writer = new Utf8JsonWriter(buffer)) root.WriteTo(writer); return buffer.ToArray();
        }
        catch (JsonException) { return null; }
    }

    /// <summary>Holds the whole answer, then writes it out cleaned (or as it came).</summary>
    internal sealed class AdFilter(string url) : IResponseFilter
    {
        private readonly MemoryStream received = new();
        private byte[]? output;
        private int written;
        private bool tooLarge;

        public bool InitFilter() => true;

        public FilterStatus Filter(Stream? dataIn, out long dataInRead, Stream? dataOut, out long dataOutWritten)
        {
            dataInRead = 0; dataOutWritten = 0;
            if (dataIn is not null && dataIn.Length > 0 && output is null)
            {
                dataInRead = dataIn.Length;
                if (received.Length + dataIn.Length > MaximumBytes) tooLarge = true;
                dataIn.CopyTo(received);
                return FilterStatus.NeedMoreData;
            }
            // CEF calls with no input once the response has fully arrived.
            if (output is null)
            {
                var original = received.ToArray();
                var pruned = tooLarge ? null : Prune(original);
                output = pruned ?? original;
                ShieldTrace.Step(url, pruned is null ? "youtube embed player: no ads" : "youtube embed player: ads removed", System.Diagnostics.Stopwatch.StartNew());
            }
            if (dataOut is null) return FilterStatus.Done;
            var count = (int)Math.Min(dataOut.Length, output.Length - written);
            dataOut.Write(output, written, count);
            written += count; dataOutWritten = count;
            return written < output.Length ? FilterStatus.NeedMoreData : FilterStatus.Done;
        }

        public void Dispose() => received.Dispose();
    }
}
