using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Net;
using System.Net.Http;

namespace Corion.Shell;

/// <summary>Page-declared icons only. Private sessions use a separate, disposable memory cache.</summary>
internal sealed class FaviconService : IDisposable
{
    private const int MaximumBytes = 262144;
    private const int MaximumIcons = 256;
    private readonly object gate = new();
    private readonly Dictionary<(string Scope, string Origin), (ImageSource Image, long Access)> cache = [];
    private readonly SemaphoreSlim requests = new(4);
    private readonly Func<string, string, string?, string?> prepareRequest;
    private readonly HttpClient client = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseCookies = false, Credentials = null,
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
        ConnectTimeout = TimeSpan.FromSeconds(4), PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    }) { Timeout = Timeout.InfiniteTimeSpan };

    public FaviconService(Func<string, string, string?, string?> prepareRequest)
    {
        this.prepareRequest = prepareRequest;
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Corion/" + ReleaseInfo.Number);
    }
    private readonly SemaphoreSlim diskGate = new(1);
    private readonly CancellationTokenSource lifetime = new();
    private readonly string directory = ProfilePaths.FilePath("Favicons");
    private readonly Dictionary<(string Scope, string Origin, string Icons), IconRequest> pending = [];
    private readonly Dictionary<(string Scope, string Origin, string Icons), (long Until, long Access)> misses = [];
    private readonly Dictionary<string, int> purgingOrigins = [];
    private int clearingCache;
    private sealed class IconRequest(CancellationToken lifetime)
    {
        internal readonly CancellationTokenSource Cancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        internal readonly TaskCompletionSource<ImageSource> Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Waiters;
    }
    private long access;
    private bool disposed;
    public static ImageSource GlobeIcon { get; } = CreateGlobe();
    public static ImageSource CorionIcon { get; } = CreateCorionIcon();
    public event Action? Changed;

    /// <summary>Restore saved bookmark icons without making network requests.</summary>
    public async Task PrimeCacheAsync(IEnumerable<string> addresses)
    {
        var origins = addresses.Select(Origin).OfType<string>().Distinct(StringComparer.Ordinal).Take(MaximumIcons).ToArray();
        var acquired = false;
        var changed = false;
        try
        {
            await diskGate.WaitAsync(lifetime.Token).ConfigureAwait(false);
            acquired = true;
            AssertCacheDirectory();
            foreach (var origin in origins)
            {
                lifetime.Token.ThrowIfCancellationRequested();
                lock (gate) { if (disposed) return; if (cache.ContainsKey((string.Empty, origin))) continue; }
                var file = DiskPath(origin);
                if (!File.Exists(file) || new FileInfo(file).Length is <= 0 or > MaximumBytes) continue;
                var bytes = await File.ReadAllBytesAsync(file, lifetime.Token).ConfigureAwait(false);
                if (Decode(bytes) is not { } image) continue;
                lock (gate)
                {
                    if (disposed) return;
                    cache[(string.Empty, origin)] = (image, ++access);
                    changed = true;
                    if (cache.Count > MaximumIcons) cache.Remove(cache.MinBy(pair => pair.Value.Access).Key);
                }
            }
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or UnauthorizedAccessException) { }
        finally { if (acquired) diskGate.Release(); }
        if (changed) Changed?.Invoke();
    }

    /// <summary>Called after all tab identity work has detached during a full data clear.</summary>
    public async Task ClearCacheAsync()
    {
        lock (gate)
        {
            if (disposed) return;
            clearingCache++;
            CancelRequests(_ => true);
            cache.Clear();
            misses.Clear();
        }
        var acquired = false;
        try
        {
            await diskGate.WaitAsync(lifetime.Token).ConfigureAwait(false);
            acquired = true;
            AssertCacheDirectory();
            lock (gate) cache.Clear();
            if (Directory.Exists(directory))
                foreach (var file in Directory.EnumerateFiles(directory).Where(file =>
                    Path.GetExtension(file) is ".icon" or ".tmp")) File.Delete(file);
        }
        finally
        {
            if (acquired) diskGate.Release();
            lock (gate) clearingCache--;
        }
        Changed?.Invoke();
    }

    public ImageSource GetCached(string address, bool isPrivate = false, string? privateScope = null)
    {
        if (IsInternalAddress(address)) return CorionIcon;
        var origin = Origin(address);
        if (origin is null || isPrivate && string.IsNullOrEmpty(privateScope)) return GlobeIcon;
        var key = (isPrivate ? privateScope! : string.Empty, origin);
        lock (gate)
        {
            if (!cache.TryGetValue(key, out var entry)) return GlobeIcon;
            cache[key] = (entry.Image, ++access);
            return entry.Image;
        }
    }

    public async Task<ImageSource> ResolveAsync(string address, IEnumerable<string> iconUrls, bool isPrivate,
        string privateScope, CancellationToken cancellationToken)
    {
        if (IsInternalAddress(address)) return CorionIcon;
        var origin = Origin(address);
        if (origin is null || cancellationToken.IsCancellationRequested || isPrivate && string.IsNullOrEmpty(privateScope)) return GlobeIcon;
        var cached = GetCached(address, isPrivate, privateScope);
        if (!ReferenceEquals(cached, GlobeIcon)) return cached;
        var urls = iconUrls.Where(url => !string.IsNullOrWhiteSpace(url) && url.Length <= MaximumBytes * 2)
            .Distinct(StringComparer.Ordinal).Take(3).ToArray();
        var key = (Scope: isPrivate ? privateScope : string.Empty, Origin: origin, Icons: DeclarationKey(urls));
        IconRequest work;
        bool start;
        lock (gate)
        {
            if (disposed || clearingCache > 0 || !isPrivate && purgingOrigins.ContainsKey(origin)) return GlobeIcon;
            if (cache.TryGetValue((key.Scope, origin), out var ready))
            {
                cache[(key.Scope, origin)] = (ready.Image, ++access);
                return ready.Image;
            }
            if (misses.TryGetValue(key, out var miss) && Environment.TickCount64 < miss.Until)
            {
                misses[key] = (miss.Until, ++access);
                return GlobeIcon;
            }
            start = !pending.TryGetValue(key, out work!);
            if (start)
            {
                // Bound waiting work as well as images; a page can emit arbitrarily many declarations.
                if (pending.Count >= MaximumIcons) return GlobeIcon;
                work = new IconRequest(lifetime.Token);
                work.Cancellation.CancelAfter(TimeSpan.FromSeconds(8));
                pending.Add(key, work);
            }
            work.Waiters++;
        }
        if (start) _ = CompleteRequestAsync();
        try { return await work.Completion.Task.WaitAsync(cancellationToken).ConfigureAwait(false); }
        catch (OperationCanceledException) { return GlobeIcon; }
        finally
        {
            lock (gate)
                if (--work.Waiters == 0 && !work.Completion.Task.IsCompleted)
                {
                    if (pending.TryGetValue(key, out var current) && ReferenceEquals(current, work)) pending.Remove(key);
                    work.Cancellation.Cancel();
                }
        }

        async Task CompleteRequestAsync()
        {
            var result = GlobeIcon;
            Exception? failure = null;
            try { result = await ResolveCoreAsync(address, origin, urls, isPrivate, privateScope, work.Cancellation.Token).ConfigureAwait(false); }
            catch (Exception error) { failure = error; } // Forward unexpected failures through the shared task.
            finally
            {
                lock (gate)
                {
                    if (pending.TryGetValue(key, out var current) && ReferenceEquals(current, work)) pending.Remove(key);
                    if (failure is null && !disposed && !work.Cancellation.IsCancellationRequested && urls.Length > 0 && ReferenceEquals(result, GlobeIcon))
                    {
                        misses[key] = (Environment.TickCount64 + 30_000, ++access);
                        if (misses.Count > MaximumIcons) misses.Remove(misses.MinBy(pair => pair.Value.Access).Key);
                    }
                    if (failure is null) work.Completion.TrySetResult(result);
                    else work.Completion.TrySetException(failure);
                    work.Cancellation.Dispose();
                }
            }
        }
    }

    private static string DeclarationKey(string[] urls)
    {
        // Data URL declarations may be large; never retain their text in the failure cache.
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var url in urls)
        {
            hash.AppendData(BitConverter.GetBytes(url.Length));
            hash.AppendData(Encoding.UTF8.GetBytes(url));
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private async Task<ImageSource> ResolveCoreAsync(string address, string origin, string[] iconUrls,
        bool isPrivate, string privateScope, CancellationToken token)
    {
        try
        {
            if (!isPrivate)
            {
                AssertCacheDirectory();
                var file = DiskPath(origin);
                if (File.Exists(file) && new FileInfo(file).Length is > 0 and <= MaximumBytes)
                {
                    var bytes = await File.ReadAllBytesAsync(file, token).ConfigureAwait(false);
                    var image = Decode(bytes);
                    if (image is not null) return Remember(origin, string.Empty, image, token);
                }
            }
            foreach (var url in iconUrls)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    var bytes = await DownloadAsync(address, url, isPrivate ? privateScope : null, token).ConfigureAwait(false);
                    var image = bytes is null ? null : Decode(bytes);
                    if (image is null) continue;
                    var result = Remember(origin, isPrivate ? privateScope : string.Empty, image, token);
                    if (!isPrivate && bytes is not null) await SaveAsync(origin, bytes, token).ConfigureAwait(false);
                    return result;
                }
                catch (Exception error) when (error is IOException or NotSupportedException or
                    ArgumentException or FormatException or OverflowException or InvalidOperationException or HttpRequestException) { }
            }
        }
        catch (Exception error) when (error is OperationCanceledException or ObjectDisposedException or IOException or UnauthorizedAccessException or HttpRequestException) { }
        return GlobeIcon;
    }

    private ImageSource Remember(string origin, string scope, ImageSource image, CancellationToken token)
    {
        lock (gate)
        {
            if (disposed || token.IsCancellationRequested) return GlobeIcon;
            cache[(scope, origin)] = (image, ++access);
            if (cache.Count > MaximumIcons) cache.Remove(cache.MinBy(pair => pair.Value.Access).Key);
        }
        Changed?.Invoke();
        return image;
    }

    private async Task<byte[]?> DownloadAsync(string pageAddress, string address, string? privateScope, CancellationToken token)
    {
        if (address.Length > MaximumBytes * 2) return null;
        if (address.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase))
        {
            var separator = address.IndexOf(',');
            if (separator < 0 || !address[..separator].EndsWith(";base64", StringComparison.OrdinalIgnoreCase)) return null;
            var bytes = Convert.FromBase64String(address[(separator + 1)..]);
            return bytes.Length <= MaximumBytes ? bytes : null;
        }
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri)) return null;
        await requests.WaitAsync(token).ConfigureAwait(false);
        try
        {
            for (var redirect = 0; redirect <= 3; redirect++)
            {
                if (uri.Scheme is not ("https" or "http") || uri.UserInfo.Length != 0) return null;
                var prepared = prepareRequest(uri.AbsoluteUri, pageAddress, privateScope);
                if (prepared is null || !Uri.TryCreate(prepared, UriKind.Absolute, out uri)) return null;
                // Anonymous image requests never copy a browser cookie jar or
                // credentials. Cancellation aborts header/body reads and frees
                // the concurrency slot, including slow streaming responses.
                using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                request.Headers.Accept.ParseAdd("image/*");
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                if ((int)response.StatusCode is >= 300 and < 400)
                {
                    if (redirect == 3 || response.Headers.Location is not { } location ||
                        !Uri.TryCreate(uri, location, out var destination)) return null;
                    if (uri.Scheme == "https" && destination.Scheme != "https") return null;
                    uri = destination;
                    continue;
                }
                if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > MaximumBytes) return null;
                await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
                using var buffer = new MemoryStream();
                var chunk = new byte[8192];
                while (true)
                {
                    var read = await stream.ReadAsync(chunk, token).ConfigureAwait(false);
                    if (read == 0) return buffer.ToArray();
                    if (buffer.Length + read > MaximumBytes) return null;
                    buffer.Write(chunk, 0, read);
                }
            }
        }
        finally { requests.Release(); }
        return null;
    }

    private static ImageSource? Decode(byte[] bytes)
    {
        if (bytes.Length is 0 or > MaximumBytes) return null;
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            // OnDemand reads dimensions before pixels; reject oversized rasters before CopyPixels.
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnDemand);
            if (decoder.Frames.Count is 0 or > 32) return null;
            var frame = decoder.Frames.Where(frame => frame.PixelWidth is > 0 and <= 1024 && frame.PixelHeight is > 0 and <= 1024)
                .OrderBy(frame => Math.Abs(frame.PixelWidth - 32)).FirstOrDefault();
            if (frame is null) return null;
            var scaled = new TransformedBitmap(frame, new ScaleTransform(32d / frame.PixelWidth, 32d / frame.PixelHeight));
            var normalized = new FormatConvertedBitmap(scaled, PixelFormats.Pbgra32, null, 0);
            var pixels = new byte[32 * 32 * 4];
            normalized.CopyPixels(pixels, 32 * 4, 0);
            var result = BitmapSource.Create(32, 32, 96, 96, PixelFormats.Pbgra32, null, pixels, 32 * 4);
            result.Freeze();
            return result;
        }
        catch (Exception error) when (error is NotSupportedException or ArgumentException or IOException or
            InvalidOperationException or System.Runtime.InteropServices.COMException) { return null; }
    }

    private async Task SaveAsync(string origin, byte[] bytes, CancellationToken token)
    {
        await diskGate.WaitAsync(token).ConfigureAwait(false);
        string? temporary = null;
        try
        {
            token.ThrowIfCancellationRequested();
            AssertCacheDirectory();
            Directory.CreateDirectory(directory);
            temporary = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
            await File.WriteAllBytesAsync(temporary, bytes, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            File.Move(temporary, DiskPath(origin), overwrite: true);
            foreach (var file in Directory.EnumerateFiles(directory, "*.icon").Select(path => new FileInfo(path))
                .OrderByDescending(file => file.LastWriteTimeUtc).Skip(MaximumIcons)) file.Delete();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        finally
        {
            if (temporary is not null)
                try { File.Delete(temporary); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            diskGate.Release();
        }
    }

    private void AssertCacheDirectory()
    {
        var localData = Path.GetFullPath(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        var cursor = Path.GetFullPath(directory);
        while (!string.Equals(cursor, localData, StringComparison.OrdinalIgnoreCase))
        {
            if (!cursor.StartsWith(localData.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase)) throw new IOException("Favicon cache is outside Corion's local data directory.");
            if (Directory.Exists(cursor) && (File.GetAttributes(cursor) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Favicon cache directories cannot be links.");
            cursor = Path.GetDirectoryName(cursor) ?? throw new IOException("Favicon cache directory is invalid.");
        }
    }

    private string DiskPath(string origin) => Path.Combine(directory,
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(origin))) + ".icon");
    private static string? Origin(string address) => Uri.TryCreate(address, UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) ? uri.GetLeftPart(UriPartial.Authority) : null;
    internal static bool IsInternalAddress(string address) => BrowserBootstrap.IsBootstrapAddress(address) ||
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.IsFile &&
        string.Equals(Path.GetDirectoryName(uri.LocalPath), Path.Combine(AppContext.BaseDirectory, "Pages"), StringComparison.OrdinalIgnoreCase) &&
        Path.GetFileName(uri.LocalPath) is "start.html" or "private.html" or "settings.html" or "error.html" or "hunting.html";

    public async Task ForgetOriginAsync(string address)
    {
        if (Origin(address) is not { } origin) return;
        lock (gate)
        {
            if (disposed) return;
            purgingOrigins[origin] = purgingOrigins.GetValueOrDefault(origin) + 1;
            CancelRequests(key => key.Scope.Length == 0 && key.Origin == origin);
            foreach (var key in misses.Keys.Where(key => key.Scope.Length == 0 && key.Origin == origin).ToArray()) misses.Remove(key);
        }
        var acquired = false;
        try
        {
            await diskGate.WaitAsync(lifetime.Token).ConfigureAwait(false);
            acquired = true;
            AssertCacheDirectory();
            lock (gate) cache.Remove((string.Empty, origin));
            if (File.Exists(DiskPath(origin))) File.Delete(DiskPath(origin));
        }
        finally
        {
            if (acquired) diskGate.Release();
            lock (gate)
                if (--purgingOrigins[origin] == 0) purgingOrigins.Remove(origin);
        }
        Changed?.Invoke();
    }

    public void ForgetPrivateScope(string scope)
    {
        if (string.IsNullOrEmpty(scope)) return;
        lock (gate)
        {
            CancelRequests(key => key.Scope == scope);
            foreach (var key in cache.Keys.Where(key => key.Scope == scope).ToArray()) cache.Remove(key);
            foreach (var key in misses.Keys.Where(key => key.Scope == scope).ToArray()) misses.Remove(key);
        }
    }

    // Called under gate, so retired work cannot pass Remember's token check later.
    private void CancelRequests(Func<(string Scope, string Origin, string Icons), bool> matches)
    {
        foreach (var pair in pending.Where(pair => matches(pair.Key)).ToArray())
        {
            pending.Remove(pair.Key);
            pair.Value.Cancellation.Cancel();
        }
    }

    public void Dispose()
    {
        lock (gate) { if (disposed) return; disposed = true; CancelRequests(_ => true); cache.Clear(); misses.Clear(); }
        lifetime.Cancel();
        client.Dispose();
        Changed = null;
    }

    private static ImageSource CreateCorionIcon()
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            // Tight-cropped mark: the full logo is mostly padding and looked tiny in tabs.
            image.UriSource = new Uri("pack://application:,,,/assets/brand/corion-mark.png", UriKind.Absolute);
            image.DecodePixelWidth = 32;
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or NotSupportedException) { return GlobeIcon; }
    }

    private static ImageSource CreateGlobe()
    {
        var group = new DrawingGroup();
        var pen = new Pen(new SolidColorBrush(Color.FromRgb(165, 165, 165)), 1.2);
        group.Children.Add(new GeometryDrawing(null, pen, new EllipseGeometry(new Point(8, 8), 6, 6)));
        group.Children.Add(new GeometryDrawing(null, pen, new EllipseGeometry(new Point(8, 8), 2.7, 6)));
        group.Children.Add(new GeometryDrawing(null, pen, Geometry.Parse("M2,8 L14,8 M3,5 L13,5 M3,11 L13,11")));
        var image = new DrawingImage(group);
        image.Freeze();
        return image;
    }
}
