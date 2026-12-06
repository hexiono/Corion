using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Corion.Shell;

internal interface IReleaseFeedClient
{
    Task<UpdateCheckResult> CheckAsync(Uri endpoint, CancellationToken cancellationToken);
}

/// <summary>Explicit metadata checks only. Never downloads or executes an installer.</summary>
internal sealed class ReleaseFeedClient : IReleaseFeedClient
{
    internal const int MaximumResponseBytes = 256 * 1024;
    private const int MaximumCacheBytes = 384 * 1024;
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, MaxDepth = 8,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, WriteIndented = true
    };
    private static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseCookies = false, Credentials = null,
        AutomaticDecompression = DecompressionMethods.None, ConnectTimeout = TimeSpan.FromSeconds(5)
    }) { Timeout = Timeout.InfiniteTimeSpan };
    private readonly string cachePath = ProfilePaths.FilePath("release-feed-cache.json");
    private readonly SemaphoreSlim cacheGate = new(1, 1);
    private readonly object cacheCommitGate = new();
    private sealed class CacheDocumentGeneration { internal bool Retired; }
    private readonly Dictionary<string, CacheDocumentGeneration> documentGenerations = new(StringComparer.Ordinal);

    // Native document retirement and the final cache rename share this gate.
    internal void RetireDocument(string sessionId)
    {
        lock (cacheCommitGate)
            if (documentGenerations.Remove(sessionId, out var generation)) generation.Retired = true;
    }

    // Populate only when the reviewed public feed has actually been published.
    internal static Uri? ConfiguredEndpoint => null;
    internal static UpdateCheckResult Unconfigured() => new(UpdateCheckState.Unconfigured,
        "Public release information is not configured yet. Bundled notes remain available; no online version check was performed.", null, null, false);

    internal UpdateCheckResult ReadCached(Uri? endpoint)
    {
        if (endpoint is null) return Unconfigured();
        try
        {
            RequirePublicHttps(endpoint);
            var cache = ReadCache(endpoint);
            return cache is null ? new(UpdateCheckState.Offline, "No saved release information. Choose Check for updates.", null, null, false) :
                new(UpdateCheckState.Offline, "Saved release information; no online check performed in this view.",
                    cache.Release, cache.CheckedUtc, true);
        }
        catch (Exception error) when (IsReadFailure(error))
        {
            return new(UpdateCheckState.Invalid, "Saved release information could not be read. The original cache is preserved.",
                null, null, false, error.Message);
        }
    }

    public async Task<UpdateCheckResult> CheckAsync(Uri endpoint, CancellationToken cancellationToken) =>
        await CheckAsync(endpoint, persistCache: true, cancellationToken).ConfigureAwait(false);

    internal async Task<UpdateCheckResult> CheckAsync(Uri endpoint, bool persistCache, CancellationToken cancellationToken,
        string? ownerSessionId = null, Func<bool>? isCurrentOwner = null)
    {
        CacheDocumentGeneration? generation = null;
        lock (cacheCommitGate)
        {
            if (persistCache && ownerSessionId is not null && !documentGenerations.TryGetValue(ownerSessionId, out generation))
                documentGenerations[ownerSessionId] = generation = new();
        }
        bool OwnerRetired()
        {
            lock (cacheCommitGate) return generation?.Retired == true || isCurrentOwner is not null && !isCurrentOwner();
        }
        try { RequirePublicHttps(endpoint); }
        catch (ArgumentException error) { return new(UpdateCheckState.Invalid, error.Message, null, null, false); }
        ReleaseFeedCache? previous = null;
        try { previous = await Task.Run(() => ReadCache(endpoint), cancellationToken).ConfigureAwait(false); }
        catch (Exception error) when (IsReadFailure(error)) { CrashLog.Write("Release metadata cache unreadable; preserved", error); }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
            request.Headers.Accept.ParseAdd("application/json");
            request.Headers.UserAgent.ParseAdd("Corion/" + ReleaseInfo.Number);
            using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength is > MaximumResponseBytes)
                throw new InvalidDataException("The release feed exceeds 256 KiB.");
            var mediaType = response.Content.Headers.ContentType?.MediaType;
            if (mediaType is not null && mediaType is not ("application/json" or "application/octet-stream" or "text/plain"))
                throw new InvalidDataException("The release feed is not JSON metadata.");
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            using var buffer = new MemoryStream();
            var chunk = new byte[8192];
            int count;
            while ((count = await stream.ReadAsync(chunk, timeout.Token).ConfigureAwait(false)) != 0)
            {
                if (buffer.Length + count > MaximumResponseBytes) throw new InvalidDataException("The release feed exceeds 256 KiB.");
                buffer.Write(chunk, 0, count);
            }
            var document = JsonSerializer.Deserialize<ReleaseFeedDocument>(buffer.ToArray(), Json)
                ?? throw new InvalidDataException("The release feed is empty.");
            Validate(document);
            timeout.Token.ThrowIfCancellationRequested();
            var checkedUtc = DateTimeOffset.UtcNow;
            string? cacheError = null;
            if (persistCache)
            {
                try
                {
                    await cacheGate.WaitAsync(timeout.Token).ConfigureAwait(false);
                    try
                    {
                        timeout.Token.ThrowIfCancellationRequested();
                        await Task.Run(() => SaveCache(new(1, endpoint.AbsoluteUri, checkedUtc, document), timeout.Token,
                            generation, isCurrentOwner), timeout.Token).ConfigureAwait(false);
                    }
                    finally { cacheGate.Release(); }
                }
                catch (Exception error) when (IsReadFailure(error))
                { cacheError = "Checked successfully, but could not save metadata: " + error.Message; }
            }
            var comparison = ReleaseVersion.Hundredths(document.AppVersion).CompareTo(ReleaseVersion.Hundredths(ReleaseVersion.Installed));
            var installer = document.Artifacts.Any(item => item.Os == "windows" && item.Architecture == "x64" &&
                item.Kind == "installer" && item.Version == document.AppVersion);
            var state = comparison < 0 ? UpdateCheckState.NewerDevelopment : comparison == 0 ? UpdateCheckState.Current :
                installer ? UpdateCheckState.Available : UpdateCheckState.InstallerNotPublished;
            var message = state switch
            {
                UpdateCheckState.NewerDevelopment => "This installed build is newer than the published release information.",
                UpdateCheckState.Current => installer ? "This version matches the published release." : "This version matches the feed. Installer not published.",
                UpdateCheckState.Available => "A newer release and Windows x64 installer are published.",
                _ => "New release information is available. Its installer is not published."
            };
            return new(state, message, document, checkedUtc, false, cacheError);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested || OwnerRetired())
        { return new(UpdateCheckState.Cancelled, "Update check cancelled.", previous?.Release, previous?.CheckedUtc, previous is not null); }
        catch (OperationCanceledException)
        { return new(UpdateCheckState.Offline, "Update check timed out. Saved information may be older; update status is unknown.", previous?.Release, previous?.CheckedUtc, previous is not null); }
        catch (Exception error) when (error is JsonException or InvalidDataException or ArgumentException or OverflowException)
        { return new(UpdateCheckState.Invalid, "The release feed is invalid. Update status is unknown. " + error.Message,
            previous?.Release, previous?.CheckedUtc, previous is not null); }
        catch (Exception error) when (error is HttpRequestException or IOException)
        { return new(UpdateCheckState.Offline, "Could not reach the release feed. Update status is unknown. " + error.Message,
            previous?.Release, previous?.CheckedUtc, previous is not null); }
    }

    internal static void Validate(ReleaseFeedDocument document)
    {
        if (document is null || document.SchemaVersion != 1 || document.Channel is not ("stable" or "development"))
            throw new InvalidDataException("Unsupported release feed schema or channel.");
        ReleaseVersion.Hundredths(document.AppVersion);
        if (string.IsNullOrWhiteSpace(document.DisplayName) || document.DisplayName.Length > 120 || document.DisplayName.Any(char.IsControl) ||
            document.ReleaseNotes is null || document.ReleaseNotes.Length > 32000 ||
            document.ReleaseNotes.Any(character => char.IsControl(character) && character is not ('\r' or '\n' or '\t')) ||
            document.PublishedUtc < new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero) ||
            document.PublishedUtc > DateTimeOffset.UtcNow.AddDays(1) || document.Artifacts is null || document.Artifacts.Length > 8)
            throw new InvalidDataException("Release metadata is outside its allowed bounds.");
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var artifact in document.Artifacts)
        {
            if (artifact is null || artifact.Os != "windows" || artifact.Architecture != "x64" || artifact.Kind is not ("installer" or "portable") ||
                artifact.ByteLength is < 1 or > 4L * 1024 * 1024 * 1024 || artifact.Sha256 is null || artifact.Sha256.Length != 64 ||
                artifact.Sha256.Any(character => !Uri.IsHexDigit(character)) || artifact.Url is null || artifact.Url.Length > 2048 ||
                !Uri.TryCreate(artifact.Url, UriKind.Absolute, out var destination))
                throw new InvalidDataException("Invalid Windows artifact metadata.");
            RequirePublicHttps(destination);
            ReleaseVersion.Hundredths(artifact.Version);
            if (artifact.Version > document.AppVersion || !keys.Add(artifact.Os + "/" + artifact.Architecture + "/" + artifact.Kind + "/" + artifact.Version))
                throw new InvalidDataException("Duplicate artifact or artifact version newer than the announced application.");
        }
    }

    internal static void RequirePublicHttps(Uri endpoint)
    {
        if (!endpoint.IsAbsoluteUri || endpoint.Scheme != "https" || !string.IsNullOrEmpty(endpoint.UserInfo) ||
            !string.IsNullOrEmpty(endpoint.Fragment) || endpoint.AbsoluteUri.Length > 2048 ||
            string.IsNullOrWhiteSpace(endpoint.Host) || endpoint.IsLoopback || endpoint.HostNameType != UriHostNameType.Dns ||
            !endpoint.IdnHost.Contains('.') || endpoint.IdnHost.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ||
            endpoint.IdnHost.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Release information must use a public HTTPS URL without credentials or fragments.");
    }

    private ReleaseFeedCache? ReadCache(Uri endpoint)
    {
        ProfilePaths.AssertNoLinks(cachePath);
        if (!File.Exists(cachePath)) return null;
        using var stream = new FileStream(cachePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length > MaximumCacheBytes) throw new InvalidDataException("The cached release feed is too large.");
        var cache = JsonSerializer.Deserialize<ReleaseFeedCache>(stream, Json) ?? throw new InvalidDataException("Empty release metadata cache.");
        if (cache.SchemaVersion != 1 || cache.Endpoint != endpoint.AbsoluteUri || cache.CheckedUtc > DateTimeOffset.UtcNow.AddDays(1) ||
            cache.CheckedUtc < new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero))
            throw new InvalidDataException("Release cache identity or timestamp is invalid.");
        Validate(cache.Release);
        return cache;
    }

    private void SaveCache(ReleaseFeedCache cache, CancellationToken cancellationToken,
        CacheDocumentGeneration? generation, Func<bool>? isCurrentOwner)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var bytes = JsonSerializer.SerializeToUtf8Bytes(cache, Json);
        if (bytes.Length > MaximumCacheBytes) throw new InvalidDataException("The metadata cache exceeds its limit.");
        ProfilePaths.AssertNoLinks(cachePath);
        Directory.CreateDirectory(Path.GetDirectoryName(cachePath)!);
        var temporary = cachePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var cancelled = false;
        using var registration = cancellationToken.Register(() => { lock (cacheCommitGate) cancelled = true; });
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                output.Write(bytes);
                cancellationToken.ThrowIfCancellationRequested();
                output.Flush(true);
            }
            lock (cacheCommitGate)
            {
                void RequireCurrent()
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (cancelled || generation?.Retired == true ||
                        isCurrentOwner is not null && !isCurrentOwner())
                        throw new OperationCanceledException("The release check owner has retired.", cancellationToken);
                }
                RequireCurrent();
                ProfilePaths.AssertNoLinks(cachePath);
                // Keep a damaged prior cache before replacing it after a successful explicit check.
                if (File.Exists(cachePath))
                {
                    try { _ = ReadCache(new Uri(cache.Endpoint)); }
                    catch (Exception error) when (IsReadFailure(error))
                    {
                        var preserved = ProfilePaths.FilePath("release-feed-cache-preserved.json");
                        if (new FileInfo(cachePath).Length <= MaximumCacheBytes && !File.Exists(preserved))
                        {
                            RequireCurrent();
                            File.Copy(cachePath, preserved, overwrite: false);
                        }
                        else throw new IOException("The unreadable release cache is preserved. Remove it deliberately before saving another cache.", error);
                    }
                }
                RequireCurrent();
                File.Move(temporary, cachePath, overwrite: true);
            }
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    private static bool IsReadFailure(Exception error) => error is IOException or InvalidDataException or
        UnauthorizedAccessException or JsonException or ArgumentException or OverflowException;
}
