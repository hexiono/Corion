using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Corion.Shell;

/// <summary>Bounded anonymous artwork requests. No browser cookies, disk writes or shared artwork cache.</summary>
internal sealed class MemoryMusicArtwork : IDisposable
{
    internal const int MaximumBytes = 1024 * 1024;
    private readonly HttpClient client;
    private readonly Func<string, string, string?, string?>? prepare;
    private readonly CancellationTokenSource lifetime = new();
    private readonly SemaphoreSlim requests = new(2);
    private bool disposed;

    internal MemoryMusicArtwork(Func<string, string, string?, string?>? prepare = null, HttpMessageHandler? handler = null)
    {
        this.prepare = prepare;
        client = new HttpClient(handler ?? new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseCookies = false, Credentials = null,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            ConnectTimeout = TimeSpan.FromSeconds(4), PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            ConnectCallback = async (context, cancellation) =>
            {
                var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, cancellation).ConfigureAwait(false);
                foreach (var address in addresses.Where(IsPublicAddress))
                {
                    var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
                    try { await socket.ConnectAsync(address, context.DnsEndPoint.Port, cancellation).ConfigureAwait(false); return new NetworkStream(socket, ownsSocket: true); }
                    catch { socket.Dispose(); cancellation.ThrowIfCancellationRequested(); }
                }
                throw new HttpRequestException("Artwork must be served from a public website.");
            }
        }) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Corion/" + ReleaseInfo.Number);
    }

    internal async Task<ImageSource?> LoadAsync(string address, string pageAddress, string? privateScope, CancellationToken cancellation)
    {
        byte[]? bytes = null;
        try
        {
            bytes = await DownloadAsync(address, pageAddress, privateScope, cancellation).ConfigureAwait(false);
            cancellation.ThrowIfCancellationRequested();
            return bytes is null ? null : Decode(bytes);
        }
        catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException or ObjectDisposedException or ArgumentException) { return null; }
        finally { if (bytes is not null) Array.Clear(bytes); }
    }

    internal async Task<byte[]?> DownloadAsync(string address, string pageAddress, string? privateScope, CancellationToken cancellation)
    {
        if (disposed || !TryRemoteAddress(address, out var uri)) return null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation, lifetime.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(8)); var token = timeout.Token;
        await requests.WaitAsync(token).ConfigureAwait(false);
        try
        {
            for (var redirect = 0; redirect <= 2; redirect++)
            {
                // The existing shield records blocked hosts in normal profile state.
                // Private artwork must never enter that recording path.
                var prepared = privateScope is null && prepare is not null ? prepare(uri!.AbsoluteUri, pageAddress, null) : uri!.AbsoluteUri;
                if (!TryRemoteAddress(prepared, out uri)) return null;
                using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                request.Headers.Accept.ParseAdd("image/*");
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                if ((int)response.StatusCode is >= 300 and < 400)
                {
                    if (redirect == 2 || response.Headers.Location is not { } location || !Uri.TryCreate(uri, location, out var target) ||
                        !TryRemoteAddress(target.AbsoluteUri, out uri)) return null;
                    continue;
                }
                if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > MaximumBytes ||
                    response.Content.Headers.ContentType?.MediaType is not { } type || !type.StartsWith("image/", StringComparison.OrdinalIgnoreCase)) return null;
                await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
                using var memory = new MemoryStream(); var buffer = new byte[8192]; int read;
                try
                {
                    while ((read = await stream.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
                    {
                        if (memory.Length + read > MaximumBytes) return null;
                        await memory.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                    }
                    return memory.ToArray();
                }
                finally { Array.Clear(buffer); Array.Clear(memory.GetBuffer()); }
            }
        }
        finally { requests.Release(); }
        return null;
    }

    internal static bool TryRemoteAddress(string? address, out Uri? uri)
    {
        uri = null;
        if (address is not { Length: > 0 and <= 4096 } || !Uri.TryCreate(address, UriKind.Absolute, out var remote) ||
            remote.Scheme != Uri.UriSchemeHttps || remote.UserInfo.Length != 0 || remote.IsLoopback || remote.HostNameType == UriHostNameType.Unknown ||
            remote.IdnHost.IndexOf('.') < 0 || remote.IdnHost.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ||
            remote.IdnHost.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase) ||
            IPAddress.TryParse(remote.DnsSafeHost, out var addressValue) && !IsPublicAddress(addressValue)) return false;
        uri = remote; return true;
    }

    internal static bool IsPublicAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address)) return false;
        var bytes = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetwork)
            return bytes[0] is not (0 or 10 or 127) && bytes[0] < 224 && !(bytes[0] == 169 && bytes[1] == 254) &&
                !(bytes[0] == 172 && bytes[1] is >= 16 and <= 31) && !(bytes[0] == 192 && bytes[1] == 168) &&
                !(bytes[0] == 100 && bytes[1] is >= 64 and <= 127);
        return address.AddressFamily == AddressFamily.InterNetworkV6 && !address.Equals(IPAddress.IPv6Any) &&
            !address.IsIPv6LinkLocal && !address.IsIPv6SiteLocal && !address.IsIPv6Multicast && (bytes[0] & 0xfe) != 0xfc;
    }

    internal static ImageSource? Decode(byte[] bytes)
    {
        if (bytes.Length is 0 or > MaximumBytes) return null;
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnDemand);
            if (decoder.Frames.Count is 0 or > 8) return null;
            var frame = decoder.Frames[0];
            if (frame.PixelWidth is <= 0 or > 4096 || frame.PixelHeight is <= 0 or > 4096 || (long)frame.PixelWidth * frame.PixelHeight > 16_777_216) return null;
            var side = Math.Min(frame.PixelWidth, frame.PixelHeight);
            var crop = new CroppedBitmap(frame, new Int32Rect((frame.PixelWidth - side) / 2, (frame.PixelHeight - side) / 2, side, side));
            var scaled = new TransformedBitmap(crop, new ScaleTransform(320d / side, 320d / side));
            var converted = new FormatConvertedBitmap(scaled, PixelFormats.Pbgra32, null, 0);
            var pixels = new byte[320 * 320 * 4]; converted.CopyPixels(pixels, 320 * 4, 0);
            var image = BitmapSource.Create(320, 320, 96, 96, PixelFormats.Pbgra32, null, pixels, 320 * 4); image.Freeze(); return image;
        }
        catch (Exception error) when (error is NotSupportedException or ArgumentException or IOException or InvalidOperationException or System.Runtime.InteropServices.COMException) { return null; }
    }

    public void Dispose() { if (disposed) return; disposed = true; lifetime.Cancel(); client.Dispose(); lifetime.Dispose(); }
}
