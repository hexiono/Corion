using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Corion.Shell;

/// <summary>Offline-first rules, bounded HTTPS updates and one synchronized native engine generation.</summary>
internal sealed class BraveAdblockService : IDisposable
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private const int MaximumListBytes = 16 * 1024 * 1024;
    private const int MaximumBundleBytes = 64 * 1024 * 1024;
    private readonly object gate = new();
    private readonly SemaphoreSlim refreshGate = new(1, 1);
    private readonly CancellationTokenSource shutdown = new();
    private readonly string bundleDirectory = Path.Combine(AppContext.BaseDirectory, "assets", "adblock");
    private readonly string cachePath = ProfilePaths.FilePath("Shield", "filter-cache.json");
    private readonly HttpClient http = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        { Timeout = TimeSpan.FromSeconds(30) };
    private BraveNativeEngine? native;
    private BundleManifest? manifest;
    private JsonElement resources;
    private bool disposed;
    private string status = "Loading Brave filter engine…";
    private DateTimeOffset? lastUpdated;
    private long? lastAutomaticAttempt;

    internal BraveAdblockService()
    {
        Microsoft.Win32.SystemEvents.TimeChanged += SystemClockChanged;
        Initialization = Task.Run(Initialize);
        _ = MonitorRulesAsync();
    }
    internal Task Initialization { get; }
    internal bool IsReady { get { lock (gate) return native is not null && !disposed; } }
    internal string StatusText { get { lock (gate) return status; } }
    internal DateTimeOffset? LastUpdatedUtc { get { lock (gate) return lastUpdated; } }
    internal event Action? StatusChanged;

    private static void SystemClockChanged(object? sender, EventArgs e) => TimeZoneInfo.ClearCachedData();

    private void Initialize()
    {
        StartupTrace.Mark("shield: init start");
        try
        {
            var loaded = JsonSerializer.Deserialize<BundleManifest>(ReadBounded(Path.Combine(bundleDirectory, "manifest.json"), MaximumBundleBytes), Json)
                ?? throw new InvalidDataException("Missing filter manifest.");
            if (loaded.SchemaVersion != 1 || loaded.Lists.Length is 0 or > 80) throw new InvalidDataException("Unsupported filter manifest.");
            var texts = loaded.Lists.Select(list =>
            {
                if (list.PermissionMask > 3) throw new InvalidDataException("Unsupported trusted-list permission.");
                var text = ReadBounded(BundledFile(list.FileName), MaximumListBytes);
                VerifyHash(text, list.Sha256);
                return new CachedList { Id = list.Id, Text = text, Sha256 = Hash(text) };
            }).ToArray();
            var resourceText = ReadBounded(BundledFile(loaded.Resources.FileName), MaximumBundleBytes);
            VerifyHash(resourceText, loaded.Resources.Sha256);
            using var resourceDocument = JsonDocument.Parse(resourceText);
            if (resourceDocument.RootElement.ValueKind != JsonValueKind.Array) throw new InvalidDataException("Invalid scriptlet resources.");
            resources = resourceDocument.RootElement.Clone();
            manifest = loaded;
            DateTimeOffset date = DateTimeOffset.TryParse(loaded.BundledAtUtc, out var bundleDate) ? bundleDate : DateTimeOffset.UtcNow;
            try
            {
                if (ReadCache(loaded) is { } cached) { texts = cached.Lists; date = cached.UpdatedAtUtc; }
            }
            catch (Exception error) { CrashLog.Write("Shield filter cache ignored; using bundled rules", error); }
            StartupTrace.Mark("shield: engine build start");
            var engine = Build(loaded, texts);
            StartupTrace.Mark("shield: engine build done");
            if (!Replace(engine, date)) return;
            texts = []; ReleaseStartupMemory();
        }
        catch (Exception error)
        {
            SetStatus("Brave engine unavailable; limited host protection only. " + error.Message);
            CrashLog.Write("Brave engine initialization failed", error);
        }
    }

    private async Task MonitorRulesAsync()
    {
        try
        {
            await Initialization.ConfigureAwait(false);
            // Short, idle waits also catch sleep/resume and offline startup.
            // Work is profile-owned, never started separately for every tab.
            do
            {
                try { await RefreshCoreAsync(automatic: true).ConfigureAwait(false); }
                catch (OperationCanceledException) when (shutdown.IsCancellationRequested) { break; }
                catch (Exception) { /* Working rules are retained; retry after 15 minutes. */ }
                await Task.Delay(ShieldUpdateSchedule.NextCheckDelay(DateTimeOffset.UtcNow, TimeZoneInfo.Local), shutdown.Token).ConfigureAwait(false);
            } while (!shutdown.IsCancellationRequested);
        }
        catch (OperationCanceledException) when (shutdown.IsCancellationRequested) { }
        catch (Exception error) { CrashLog.Write("Automatic Shield update monitor failed", error); }
    }

    internal Task RefreshAsync() => RefreshCoreAsync(automatic: false);

    private async Task RefreshCoreAsync(bool automatic)
    {
        await Initialization.ConfigureAwait(false);
        if (automatic && !AutomaticRefreshDue()) return;
        await refreshGate.WaitAsync(shutdown.Token).ConfigureAwait(false);
        try
        {
            // A manual refresh may have completed while this call waited.
            if (automatic)
            {
                if (!AutomaticRefreshDue()) return;
                lock (gate) lastAutomaticAttempt = System.Diagnostics.Stopwatch.GetTimestamp();
            }
            using var updateTimeout = CancellationTokenSource.CreateLinkedTokenSource(shutdown.Token);
            updateTimeout.CancelAfter(TimeSpan.FromMinutes(3));
            var updateToken = updateTimeout.Token;
            var current = manifest ?? throw new InvalidOperationException("Bundled filters could not be loaded. Rebuild Corion.");
            SetStatus("Updating Brave filter lists…");
            var updated = new List<CachedList>();
            foreach (var list in current.Lists)
            {
                using var sourceTimeout = CancellationTokenSource.CreateLinkedTokenSource(updateToken);
                sourceTimeout.CancelAfter(TimeSpan.FromSeconds(30));
                var sourceToken = sourceTimeout.Token;
                var url = TrustedSource(list.Url);
                using var response = await TrustedFilterDownload.SendAsync(http, url, TrustedSource, sourceToken).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                _ = TrustedSource(response.RequestMessage?.RequestUri?.AbsoluteUri ?? list.Url);
                if (response.Content.Headers.ContentLength > MaximumListBytes) throw new InvalidDataException("Oversized filter download.");
                await using var stream = await response.Content.ReadAsStreamAsync(sourceToken).ConfigureAwait(false);
                using var bytes = new MemoryStream();
                var buffer = new byte[32768];
                int read;
                while ((read = await stream.ReadAsync(buffer, sourceToken).ConfigureAwait(false)) != 0)
                {
                    if (bytes.Length + read > MaximumListBytes) throw new InvalidDataException("Oversized filter download.");
                    bytes.Write(buffer, 0, read);
                }
                var text = new UTF8Encoding(false, true).GetString(bytes.ToArray()).TrimStart('\uFEFF');
                if (string.IsNullOrWhiteSpace(text) || text.AsSpan(0, Math.Min(300, text.Length)).Contains("<html", StringComparison.OrdinalIgnoreCase) ||
                    text.AsSpan(0, Math.Min(300, text.Length)).Contains("<!doctype", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("The source returned a page instead of a filter list.");
                text = FilterPreprocessor.Apply(text, current.EnabledConditions, current.DisabledConditions);
                updated.Add(new() { Id = list.Id, Text = text, Sha256 = Hash(text) });
            }
            var cache = new CachedBundle { BundleFingerprint = Fingerprint(current), UpdatedAtUtc = DateTimeOffset.UtcNow, Lists = updated.ToArray() };
            var engine = await Task.Run(() => Build(current, cache.Lists), shutdown.Token).ConfigureAwait(false);
            try
            {
                if (cache.Lists.Sum(list => (long)Encoding.UTF8.GetByteCount(list.Text)) > MaximumBundleBytes) throw new InvalidDataException("Oversized filter bundle.");
                shutdown.Token.ThrowIfCancellationRequested();
                WriteCache(cache);
                if (Replace(engine, cache.UpdatedAtUtc)) engine = null;
            }
            finally { engine?.Dispose(); }
            ReleaseStartupMemory();
        }
        catch (Exception error)
        {
            if (!shutdown.IsCancellationRequested)
            {
                SetStatus((IsReady ? "Brave engine active; update failed. Previous filters kept. " : "Brave engine unavailable. ") + error.Message);
                CrashLog.Write("Shield rule refresh failed", error);
            }
            throw;
        }
        finally { refreshGate.Release(); }
    }

    private bool AutomaticRefreshDue()
    {
        lock (gate)
        {
            return !disposed && native is not null &&
                System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable() &&
                ShieldUpdateSchedule.IsDue(lastUpdated, DateTimeOffset.UtcNow, TimeZoneInfo.Local) &&
                (lastAutomaticAttempt is null || System.Diagnostics.Stopwatch.GetElapsedTime(lastAutomaticAttempt.Value) >= TimeSpan.FromMinutes(15));
        }
    }

    private BraveNativeEngine Build(BundleManifest bundle, CachedList[] texts) => BraveNativeEngine.Create(
        bundle.Lists.Select(list => (texts.Single(item => item.Id == list.Id).Text, list.PermissionMask)).ToArray(), resources.GetRawText());

    private bool Replace(BraveNativeEngine engine, DateTimeOffset updated)
    {
        BraveNativeEngine? old;
        lock (gate)
        {
            if (disposed) { engine.Dispose(); return false; }
            old = native; native = engine;
            lastUpdated = updated;
            status = $"Brave adblock-rust {manifest?.EngineVersion ?? "0.13.3"} · {manifest?.Lists.Length} filter sources · {updated.ToLocalTime():g}";
        }
        old?.Dispose();
        Notify(); return true;
    }

    internal NetworkDecision Check(string url, string sourceUrl, string requestType, string method)
    {
        lock (gate)
        {
            if (native is null || disposed) return new();
            try { return native.Check(url, sourceUrl, requestType, method); }
            catch (Exception error) { System.Diagnostics.Trace.TraceWarning("Shield match failed open: {0}", error.Message); return new(); }
        }
    }

    internal CosmeticRules GetCosmetics(string url)
    {
        lock (gate)
        {
            if (native is null || disposed) return new();
            try { return native.Cosmetics(url); }
            catch (Exception error) { System.Diagnostics.Trace.TraceWarning("Shield cosmetics failed open: {0}", error.Message); return new(); }
        }
    }
    internal string[] GetSelectors(string[] classes, string[] ids, string[] exceptions)
    {
        lock (gate)
        {
            if (native is null || disposed) return [];
            try { return native.Selectors(classes, ids, exceptions); }
            catch (Exception error) { System.Diagnostics.Trace.TraceWarning("Shield generic selectors failed open: {0}", error.Message); return []; }
        }
    }
    private void SetStatus(string value) { lock (gate) { if (disposed) return; status = value; } Notify(); }
    private void Notify() { try { StatusChanged?.Invoke(); } catch (Exception error) { System.Diagnostics.Trace.TraceError("Shield status observer failed: {0}", error); } }
    private string BundledFile(string fileName)
    {
        if (string.IsNullOrEmpty(fileName) || Path.GetFileName(fileName) != fileName) throw new InvalidDataException("Invalid bundled filter filename.");
        return Path.Combine(bundleDirectory, fileName);
    }
    private static string ReadBounded(string path, int limit)
    {
        if (new FileInfo(path).Length > limit) throw new InvalidDataException("Oversized filter asset.");
        return File.ReadAllText(path, new UTF8Encoding(false, true));
    }
    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
    private static void VerifyHash(string text, string expected)
    {
        if (!Hash(text).Equals(expected, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Filter checksum mismatch.");
    }
    private static string Fingerprint(BundleManifest bundle) => Hash(JsonSerializer.Serialize(bundle, Json));

    // Updated lists live as one text file per list plus a small index (Shield\filter-cache\).
    // The old single filter-cache.json (~8 MB of JSON) had to be decoded through .NET's pooled
    // buffers on every start, and those buffers stayed allocated (measured 26 Nov 2026).
    private string CacheDirectory => Path.Combine(Path.GetDirectoryName(cachePath)!, "filter-cache");
    private string CacheIndexPath => Path.Combine(CacheDirectory, "index.json");
    private string CacheFile(string id)
    {
        if (string.IsNullOrEmpty(id) || Path.GetFileName(id) != id || id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new InvalidDataException("Invalid filter list id.");
        return Path.Combine(CacheDirectory, id + ".txt");
    }

    private CachedBundle? ReadCache(BundleManifest loaded)
    {
        if (File.Exists(CacheIndexPath))
        {
            if (File.Exists(cachePath)) File.Delete(cachePath);
            var index = JsonSerializer.Deserialize<CacheIndex>(ReadBounded(CacheIndexPath, 1024 * 1024), Json);
            if (index is null || index.BundleFingerprint != Fingerprint(loaded) || index.Lists.Length != loaded.Lists.Length) return null;
            var lists = loaded.Lists.Select(list =>
            {
                var entry = index.Lists.Single(item => item.Id == list.Id);
                var text = ReadBounded(CacheFile(list.Id), MaximumListBytes);
                VerifyHash(text, entry.Sha256);
                return new CachedList { Id = list.Id, Text = text, Sha256 = entry.Sha256 };
            }).ToArray();
            return new CachedBundle { BundleFingerprint = index.BundleFingerprint, UpdatedAtUtc = index.UpdatedAtUtc, Lists = lists };
        }
        if (!File.Exists(cachePath)) return null;
        // One-time move from the old single-file cache.
        var cached = JsonSerializer.Deserialize<CachedBundle>(ReadBounded(cachePath, MaximumBundleBytes), Json);
        if (cached is null || cached.BundleFingerprint != Fingerprint(loaded) || cached.Lists.Length != loaded.Lists.Length) return null;
        foreach (var list in loaded.Lists)
        {
            var entry = cached.Lists.Single(item => item.Id == list.Id);
            if (Encoding.UTF8.GetByteCount(entry.Text) > MaximumListBytes) throw new InvalidDataException("Oversized cached list.");
            VerifyHash(entry.Text, entry.Sha256);
        }
        WriteCache(cached);
        return cached;
    }

    /// <summary>List files first, the index last: a half-written update fails its checksum and falls back to bundled rules.</summary>
    private void WriteCache(CachedBundle cache)
    {
        Directory.CreateDirectory(CacheDirectory);
        foreach (var list in cache.Lists) WriteAtomic(CacheFile(list.Id), list.Text);
        var index = new CacheIndex { BundleFingerprint = cache.BundleFingerprint, UpdatedAtUtc = cache.UpdatedAtUtc,
            Lists = cache.Lists.Select(list => new CacheEntry { Id = list.Id, Sha256 = list.Sha256 }).ToArray() };
        WriteAtomic(CacheIndexPath, JsonSerializer.Serialize(index, Json));
        if (File.Exists(cachePath)) File.Delete(cachePath);
    }

    private static void WriteAtomic(string path, string text)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllText(temporary, text, new UTF8Encoding(false)); File.Move(temporary, path, overwrite: true); }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    /// <summary>
    /// Building the engine briefly needs ~40 MB of .NET memory (list texts, the engine's input). Give it back to
    /// Windows once Corion has settled: one full, compacting collection 20 s later, off the UI's busy start.
    /// </summary>
    private void ReleaseStartupMemory() => _ = Task.Delay(TimeSpan.FromSeconds(20), shutdown.Token).ContinueWith(_ =>
        GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true), TaskContinuationOptions.OnlyOnRanToCompletion);

    private sealed class CacheIndex
    {
        public CacheIndex() { }
        public string BundleFingerprint { get; set; } = "";
        public DateTimeOffset UpdatedAtUtc { get; set; }
        public CacheEntry[] Lists { get; set; } = [];
    }
    private sealed class CacheEntry
    {
        public CacheEntry() { }
        public string Id { get; set; } = "";
        public string Sha256 { get; set; } = "";
    }
    private Uri TrustedSource(string address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(uri.UserInfo) ||
            !uri.IsDefaultPort || manifest is null || !manifest.Lists.Any(list => Uri.TryCreate(list.Url, UriKind.Absolute, out var allowed) &&
                allowed.Scheme == Uri.UriSchemeHttps && allowed.IdnHost == uri.IdnHost)) throw new InvalidDataException("Unapproved filter download source.");
        return uri;
    }
    public void Dispose()
    {
        lock (gate) { if (disposed) return; disposed = true; native?.Dispose(); native = null; }
        Microsoft.Win32.SystemEvents.TimeChanged -= SystemClockChanged;
        shutdown.Cancel(); http.Dispose();
        // A cancelled refresh may still release its gate; leave synchronization objects alive.
    }

    private sealed class BundleManifest
    {
        public BundleManifest() { }
        public int SchemaVersion { get; set; }
        public string EngineVersion { get; set; } = "0.13.3";
        public string BundledAtUtc { get; set; } = "";
        public FilterSource[] Lists { get; set; } = [];
        public ResourceSource Resources { get; set; } = new();
        public string[] EnabledConditions { get; set; } = [];
        public string[] DisabledConditions { get; set; } = [];
    }
    private sealed class FilterSource
    {
        public FilterSource() { }
        public string Id { get; set; } = "";
        public string FileName { get; set; } = "";
        public string Url { get; set; } = "";
        public byte PermissionMask { get; set; }
        public string Sha256 { get; set; } = "";
    }
    private sealed class ResourceSource
    {
        public ResourceSource() { }
        public string FileName { get; set; } = "resources.json";
        public string Sha256 { get; set; } = "";
    }
    private sealed class CachedList
    {
        public CachedList() { }
        public string Id { get; set; } = "";
        public string Text { get; set; } = "";
        public string Sha256 { get; set; } = "";
    }
    private sealed class CachedBundle
    {
        public CachedBundle() { }
        public string BundleFingerprint { get; set; } = "";
        public DateTimeOffset UpdatedAtUtc { get; set; }
        public CachedList[] Lists { get; set; } = [];
    }
}
