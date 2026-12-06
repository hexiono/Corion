using System.IO;
using System.Collections.Concurrent;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Corion.Shell;

internal sealed record ProfilePicture(BitmapSource Image, string DataUri);

/// <summary>One sanitized, local picture per profile. Never changes its catalog or browser data.</summary>
internal sealed class ProfilePictureStore(Func<string?, string>? directoryFor = null)
{
    private const int MaximumSourceBytes = 4 * 1024 * 1024;
    private const int MaximumSavedBytes = 128 * 1024;
    private static readonly byte[] Signature = [137, 80, 78, 71, 13, 10, 26, 10];
    private readonly Func<string?, string> directoryFor = directoryFor ?? (id =>
        ProfilePaths.Matches(id) ? ProfilePaths.DataDirectory : ProfilePaths.DirectoryFor(id));
    private readonly ConcurrentDictionary<string, (long Ticks, long Length, ProfilePicture? Picture)> cache = new(StringComparer.OrdinalIgnoreCase);
    internal static event Action<string?>? Changed;

    private string PicturePath(string? id)
    {
        if (id is not null && (!Guid.TryParseExact(id, "N", out var guid) || guid == Guid.Empty || id != guid.ToString("N")))
            throw new ArgumentException("Invalid profile identifier.");
        var path = Path.Combine(directoryFor(id), "profile-picture.png");
        ProfilePaths.AssertNoLinks(path); return path;
    }

    internal ProfilePicture? Read(string? id)
    {
        try
        {
            var path = PicturePath(id); var info = new FileInfo(path);
            if (!info.Exists || info.Length is <= 0 or > MaximumSavedBytes) return null;
            if (cache.TryGetValue(path, out var saved) && saved.Ticks == info.LastWriteTimeUtc.Ticks && saved.Length == info.Length)
                return saved.Picture;
            ProfilePicture? picture = null;
            using (var stream = File.OpenRead(path))
            {
                var bytes = ReadPng(stream, MaximumSavedBytes);
                using var data = new MemoryStream(bytes);
                var decoder = new PngBitmapDecoder(data, BitmapCreateOptions.DelayCreation, BitmapCacheOption.OnLoad);
                var frame = decoder.Frames[0];
                if (frame.PixelWidth == 128 && frame.PixelHeight == 128)
                { frame.Freeze(); picture = new(frame, "data:image/png;base64," + Convert.ToBase64String(bytes)); }
            }
            cache[path] = (info.LastWriteTimeUtc.Ticks, info.Length, picture); return picture;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or FormatException)
        { return null; } // A missing/damaged photo always leaves a usable person glyph.
    }

    internal void Import(string? id, string source)
    {
        var target = PicturePath(id);
        if (!string.Equals(Path.GetExtension(source), ".png", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Choose a PNG picture, up to 4 MB.");
        ProfilePaths.AssertNoLinks(source);
        byte[] normalized;
        try
        {
            using var stream = File.OpenRead(source);
            var bytes = ReadPng(stream, MaximumSourceBytes);
            using var data = new MemoryStream(bytes);
            var decoder = new PngBitmapDecoder(data, BitmapCreateOptions.DelayCreation, BitmapCacheOption.OnLoad);
            var frame = decoder.Frames[0];
            if (frame.PixelWidth is < 16 or > 4096 || frame.PixelHeight is < 16 or > 4096 ||
                (long)frame.PixelWidth * frame.PixelHeight > 16_000_000)
                throw new ArgumentException("Choose a PNG between 16 and 4096 pixels per side, up to 16 megapixels.");
            var size = Math.Min(frame.PixelWidth, frame.PixelHeight);
            var cropped = new CroppedBitmap(frame, new Int32Rect((frame.PixelWidth - size) / 2, (frame.PixelHeight - size) / 2, size, size));
            var visual = new DrawingVisual();
            using (var drawing = visual.RenderOpen()) drawing.DrawImage(cropped, new Rect(0, 0, 128, 128));
            var bitmap = new RenderTargetBitmap(128, 128, 96, 96, PixelFormats.Pbgra32); bitmap.Render(visual);
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var output = new MemoryStream(); encoder.Save(output); normalized = output.ToArray();
            if (normalized.Length > MaximumSavedBytes) throw new ArgumentException("The PNG picture exceeds the saved size limit.");
        }
        catch (Exception error) when (error is NotSupportedException or FormatException)
        { throw new ArgumentException("This file could not be read as a PNG picture.", error); }

        var directory = Path.GetDirectoryName(target)!; Directory.CreateDirectory(directory);
        var temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { output.Write(normalized); output.Flush(flushToDisk: true); }
            ProfilePaths.AssertNoLinks(target); File.Move(temporary, target, overwrite: true); cache.TryRemove(target, out _);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
        Changed?.Invoke(id);
    }

    internal void Reset(string? id)
    {
        var target = PicturePath(id); File.Delete(target); cache.TryRemove(target, out _); Changed?.Invoke(id);
    }

    private static byte[] ReadPng(Stream input, int limit)
    {
        if (input.Length is <= 8 || input.Length > limit) throw new ArgumentException("Choose a PNG picture within the displayed size limit.");
        var bytes = new byte[(int)input.Length]; input.ReadExactly(bytes);
        if (!bytes.AsSpan(0, 8).SequenceEqual(Signature)) throw new ArgumentException("Choose a genuine PNG image.");
        return bytes;
    }
}
