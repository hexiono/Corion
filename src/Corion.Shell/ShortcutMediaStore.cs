using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Corion.Shell;

internal sealed record ShortcutMediaImport(ShortcutAsset Asset, IDisposable Lease);

/// <summary>Purpose-specific profile-local covers. Only native picked files enter this store.</summary>
internal sealed class ShortcutMediaStore
{
    private readonly HomeShortcutStore shortcuts;
    internal Func<string,bool>? ExtraReference { get; set; }
    public ShortcutMediaStore(HomeShortcutStore shortcuts) { this.shortcuts = shortcuts; shortcuts.AssetResolver = Resolve; }
    private const long LibraryBytes = 128L * 1024 * 1024;
    private readonly SemaphoreSlim imports = new(1, 1);
    private readonly Dictionary<string, int> leases = new(StringComparer.Ordinal);
    internal string DirectoryPath => ProfilePaths.FilePath("Mods", "ShortcutMedia");
    private string StagingPath => ProfilePaths.FilePath("Mods", "ShortcutImport");

    internal static bool ValidAssetId(string? id) => id is not null && Regex.IsMatch(id, "^[a-f0-9]{64}$", RegexOptions.CultureInvariant);

    public ShortcutAsset? Resolve(string id)
    {
        lock (shortcuts.Gate)
        {
            if (!ValidAssetId(id)) return null;
            try
            {
                var metadata = ProfilePaths.FilePath("Mods", "ShortcutMedia", id + ".json");
                if (!File.Exists(metadata) || new FileInfo(metadata).Length is 0 or > 8192) return null;
                var asset = JsonSerializer.Deserialize<ShortcutAsset>(File.ReadAllBytes(metadata), HomeShortcutStore.Json);
                if (asset is null || asset.Id != id || asset.Kind is not ("image" or "animation") || asset.Width is < 1 or > 512 || asset.Height is < 1 or > 512 ||
                    !double.IsFinite(asset.Duration) || asset.Duration is < 0 or > 10 || asset.Bytes is <= 0 or > 5L * 1024 * 1024 || asset.CoverFile != id + ".png" ||
                    asset.Kind == "animation" && (asset.ClipFile != id + ".webm" || asset.Width > 256 || asset.Height > 256 || asset.Duration <= 0) ||
                    asset.Kind == "image" && (asset.ClipFile is not null || asset.Duration != 0)) return null;
                var cover = ProfilePaths.FilePath("Mods", "ShortcutMedia", asset.CoverFile);
                if (!File.Exists(cover) || new FileInfo(cover).Length is <= 0 || new FileInfo(cover).Length > (asset.Kind == "image" ? 2L * 1024 * 1024 : 512L * 1024)) return null;
                var total = new FileInfo(cover).Length;
                if (asset.ClipFile is { } file)
                {
                    var clip = ProfilePaths.FilePath("Mods", "ShortcutMedia", file);
                    if (!File.Exists(clip) || new FileInfo(clip).Length is <= 0 or > 4L * 1024 * 1024) return null;
                    total += new FileInfo(clip).Length;
                }
                return total == asset.Bytes ? asset : null;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
            { System.Diagnostics.Trace.TraceWarning("Shortcut media unavailable: {0}", error.Message); return null; }
        }
    }

    public object Describe(ShortcutAsset asset) => new
    {
        asset.Id, asset.Kind, asset.Width, asset.Height, asset.Duration, asset.Bytes,
        coverUrl = new Uri(ProfilePaths.FilePath("Mods", "ShortcutMedia", asset.CoverFile)).AbsoluteUri,
        clipUrl = asset.ClipFile is { } file ? new Uri(ProfilePaths.FilePath("Mods", "ShortcutMedia", file)).AbsoluteUri : null
    };

    public IReadOnlyList<ShortcutAsset> List()
    {
        lock (shortcuts.Gate)
        {
            if (!Directory.Exists(DirectoryPath)) return [];
            return new DirectoryInfo(DirectoryPath).GetFiles("*.json").Take(65)
                .Select(file => Resolve(Path.GetFileNameWithoutExtension(file.Name))).OfType<ShortcutAsset>().ToArray();
        }
    }

    public ShortcutMediaImport Acquire(string id)
    {
        lock (shortcuts.Gate)
        {
            var asset = Resolve(id) ?? throw new IOException("This cover is missing or damaged.");
            return LeaseAsset(asset);
        }
    }

    public void RemoveUnused(string id)
    {
        string? trash = null;
        lock (shortcuts.Gate)
        {
            var asset = Resolve(id) ?? throw new IOException("This cover is missing or damaged.");
            if (shortcuts.IsReferenced(id) || ExtraReference?.Invoke(id)==true || leases.GetValueOrDefault(id) != 0) throw new InvalidOperationException("This cover is used by a shortcut or open editor. Reset its artwork and close editors before removing it.");
            // Retire the complete set under the same gate as durable link saves.
            // Failed moves are rolled back before another save/deletion can run.
            trash = Path.Combine(StagingPath, "remove-" + Guid.NewGuid().ToString("N"));
            ProfilePaths.AssertNoLinks(trash); Directory.CreateDirectory(trash);
            var names = asset.ClipFile is { } clip ? new[] { asset.CoverFile, clip, id + ".json" } : new[] { asset.CoverFile, id + ".json" };
            var moved = new List<(string Source, string Target)>();
            try
            {
                foreach (var name in names)
                {
                    var source = ProfilePaths.FilePath("Mods", "ShortcutMedia", name);
                    var target = Path.Combine(trash, name); File.Move(source, target); moved.Add((source, target));
                }
            }
            catch
            {
                foreach (var item in moved.AsEnumerable().Reverse()) File.Move(item.Target, item.Source);
                throw;
            }
        }
        // Once metadata has retired, keeping a temporary set after an OS cleanup
        // error cannot expose a selectable half-deleted asset to the homepage.
        try { ProfilePaths.AssertNoLinks(trash!); Directory.Delete(trash!, true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { System.Diagnostics.Trace.TraceWarning("Removed cover cleanup: {0}", error.Message); }
    }

    public async Task<ShortcutMediaImport> ImportAsync(string pickedSource, ShortcutImportOptions options,
        IProgress<string> progress, CancellationToken cancellation)
    {
        await imports.WaitAsync(cancellation).ConfigureAwait(false);
        string? folder = null;
        try
        {
            var extension = Path.GetExtension(pickedSource).ToLowerInvariant();
            if (extension is not (".png" or ".jpg" or ".jpeg" or ".gif" or ".mp4" or ".webm")) throw new ArgumentException("Choose PNG/JPG, GIF, MP4 or WebM.");
            var limit = extension is ".mp4" or ".webm" ? 200L * 1024 * 1024 : 25L * 1024 * 1024;
            var source = Path.GetFullPath(pickedSource);
            if (new Uri(source).IsUnc) throw new ArgumentException("Choose a regular local file.");
            ProfilePaths.AssertNoLinks(source);
            folder = Path.Combine(StagingPath, Guid.NewGuid().ToString("N"));
            ProfilePaths.AssertNoLinks(folder); Directory.CreateDirectory(folder);
            var copy = Path.Combine(folder, "source" + extension);
            await using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true))
            {
                if (input.Length is <= 0 || input.Length > limit) throw new ArgumentException($"Choose a file up to {limit / (1024 * 1024)} MB.");
                await using var output = new FileStream(copy, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true);
                await input.CopyToAsync(output, cancellation).ConfigureAwait(false);
            }
            var cover = Path.Combine(folder, "cover.png");
            var animation = extension is ".gif" or ".mp4" or ".webm";
            int width, height; double duration = 0;
            string? clip = null;
            if (animation)
            {
                clip = Path.Combine(folder, "clip.webm");
                progress.Report("Preparing a muted cover, at most 10 seconds, 256 pixels and 24 fps.");
                var result = await ModsVideoConverter.ConvertShortcutAsync(copy, clip, cover, options, progress, cancellation).ConfigureAwait(false);
                width = result.Width; height = result.Height; duration = result.Duration;
            }
            else
            {
                progress.Report("Preparing picture cover…");
                (width, height) = await Task.Run(() => NormalizeImage(copy, cover, cancellation), cancellation).ConfigureAwait(false);
            }
            cancellation.ThrowIfCancellationRequested();
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            foreach (var file in clip is null ? new[] { cover } : new[] { cover, clip })
            {
                using var input = File.OpenRead(file);
                var buffer = new byte[65536]; int count;
                while ((count = input.Read(buffer)) > 0) { cancellation.ThrowIfCancellationRequested(); hash.AppendData(buffer, 0, count); }
            }
            var id = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
            var bytes = new FileInfo(cover).Length + (clip is null ? 0 : new FileInfo(clip).Length);
            var asset = new ShortcutAsset(id, animation ? "animation" : "image", width, height, duration, bytes, id + ".png", clip is null ? null : id + ".webm");
            lock (shortcuts.Gate)
            {
                cancellation.ThrowIfCancellationRequested();
                if (Resolve(id) is { } existing) return LeaseAsset(existing);
                Directory.CreateDirectory(DirectoryPath); ProfilePaths.AssertNoLinks(DirectoryPath);
                var files = new DirectoryInfo(DirectoryPath).GetFiles();
                var metadataBytes = JsonSerializer.SerializeToUtf8Bytes(asset, HomeShortcutStore.Json);
                if (files.Count(file => file.Extension == ".json") >= 64 || files.Sum(file => file.Length) + bytes + metadataBytes.Length > LibraryBytes)
                    throw new IOException("The cover library has reached 64 sets or 128 MB. Remove unused covers before importing another.");
                var targets = new List<string>();
                try
                {
                    var target = ProfilePaths.FilePath("Mods", "ShortcutMedia", asset.CoverFile); File.Move(cover, target); targets.Add(target);
                    if (clip is not null) { target = ProfilePaths.FilePath("Mods", "ShortcutMedia", asset.ClipFile!); File.Move(clip, target); targets.Add(target); }
                    HomeShortcutStore.AtomicWrite(ProfilePaths.FilePath("Mods", "ShortcutMedia", id + ".json"), metadataBytes);
                    return LeaseAsset(asset);
                }
                catch { foreach (var target in targets) if (File.Exists(target)) File.Delete(target); throw; }
            }
        }
        finally
        {
            if (folder is not null)
            {
                try { ProfilePaths.AssertNoLinks(folder); if (Directory.Exists(folder)) Directory.Delete(folder, true); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { System.Diagnostics.Trace.TraceWarning("Cover staging cleanup: {0}", error.Message); }
            }
            imports.Release();
        }
    }

    private ShortcutMediaImport LeaseAsset(ShortcutAsset asset)
    {
        leases[asset.Id] = leases.GetValueOrDefault(asset.Id) + 1;
        return new(asset, new AssetLease(() => { lock (shortcuts.Gate) { var count = leases.GetValueOrDefault(asset.Id); if (count <= 1) leases.Remove(asset.Id); else leases[asset.Id] = count - 1; } }));
    }
    private sealed class AssetLease(Action release) : IDisposable
    { private Action? callback = release; public void Dispose() => Interlocked.Exchange(ref callback, null)?.Invoke(); }

    private static (int Width, int Height) NormalizeImage(string source, string target, CancellationToken cancellation)
    {
        using var input = File.OpenRead(source);
        var decoder = BitmapDecoder.Create(input, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.None);
        if (decoder is not (PngBitmapDecoder or JpegBitmapDecoder)) throw new ArgumentException("Choose a valid PNG or JPEG picture.");
        if (decoder.Frames.Count != 1) throw new ArgumentException("Choose a still PNG or JPEG picture.");
        var frame = decoder.Frames[0];
        if (frame.PixelWidth <= 0 || frame.PixelHeight <= 0 || (long)frame.PixelWidth * frame.PixelHeight > 16_000_000) throw new ArgumentException("The picture exceeds the 16 megapixel decoded limit.");
        cancellation.ThrowIfCancellationRequested();
        var scale = Math.Min(1, 512d / Math.Max(frame.PixelWidth, frame.PixelHeight));
        BitmapSource bitmap = scale < 1 ? new TransformedBitmap(frame, new ScaleTransform(scale, scale)) : frame;
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var output = new FileStream(target, FileMode.CreateNew); encoder.Save(output); output.Flush(true);
        if (output.Length is <= 0 or > 2L * 1024 * 1024) throw new IOException("The normalized picture exceeds 2 MB. Choose a simpler picture.");
        cancellation.ThrowIfCancellationRequested(); return (bitmap.PixelWidth, bitmap.PixelHeight);
    }
}
