using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Corion.Shell;

internal static class ToolbarIconStore
{
    private static readonly object Gate = new();
    internal static string DirectoryPath => ProfilePaths.FilePath("Mods", "ToolbarIcons");
    internal static string Import(string source) => ImportImage(source, DirectoryPath, 1L * 1024 * 1024, 64, 64, true);
    internal static string ImportImage(string source, string directory, long sourceLimit, int maxWidth, int maxHeight, bool icon, long? budget = null)
    {
        var info = new FileInfo(source);
        if (!info.Exists || info.Length is <= 0 || info.Length > sourceLimit ||
            info.Attributes.HasFlag(FileAttributes.ReparsePoint) || Path.GetExtension(source).ToLowerInvariant() is not (".png" or ".jpg" or ".jpeg"))
            throw new ArgumentException("Choose a regular local PNG or JPG within the displayed size limit.");
        ModsMediaStore.RejectLinkedAncestors(info.DirectoryName!);
        using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
        var decoder = BitmapDecoder.Create(input, BitmapCreateOptions.DelayCreation, BitmapCacheOption.OnLoad);
        var frame = decoder.Frames[0];
        if (frame.PixelWidth < (icon ? 16 : 1) || frame.PixelHeight < (icon ? 16 : 1) ||
            frame.PixelWidth > (icon ? 512 : 4096) || frame.PixelHeight > (icon ? 512 : 4096) ||
            (long)frame.PixelWidth * frame.PixelHeight > 16_000_000)
            throw new ArgumentException(icon ? "Toolbar icons must be 16–512 pixels on each side." : "The image dimensions exceed 4096 pixels / 16 megapixels.");
        var width = icon ? maxWidth : Math.Max(1, (int)Math.Min(maxWidth, frame.PixelWidth * Math.Min(1, (double)maxHeight / frame.PixelHeight)));
        var height = icon ? maxHeight : Math.Max(1, (int)Math.Min(maxHeight, frame.PixelHeight * Math.Min(1, (double)maxWidth / frame.PixelWidth)));
        var scale = Math.Min((double)width / frame.PixelWidth, (double)height / frame.PixelHeight);
        var visual = new DrawingVisual();
        using (var drawing = visual.RenderOpen()) drawing.DrawImage(frame, new Rect((width-frame.PixelWidth*scale)/2, (height-frame.PixelHeight*scale)/2, frame.PixelWidth*scale, frame.PixelHeight*scale));
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32); bitmap.Render(visual);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var output = new MemoryStream(); encoder.Save(output);
        return Save(directory, output.ToArray(), ".png", budget ?? (icon ? 8L * 1024 * 1024 : 64L * 1024 * 1024));
    }
    internal static string Save(string directory, byte[] bytes, string extension, long budget)
    {
        var name = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant() + extension;
        lock (Gate)
        {
            ProfilePaths.AssertNoLinks(directory); Directory.CreateDirectory(directory);
            var target = Path.Combine(directory, name);
            ProfilePaths.AssertNoLinks(target);
            if (File.Exists(target)) return name;
            var files = new DirectoryInfo(directory).GetFiles();
            if (files.Length >= 32 || files.Sum(f => f.Length) + bytes.Length > budget)
                throw new IOException("This artwork library has reached its 32-file or size limit. Remove unused artwork from the library before importing more.");
            using var file = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            file.Write(bytes); file.Flush(true);
            return name;
        }
    }
    internal static Uri? Resolve(string name) => ResolveIn(DirectoryPath, name, "png");
    internal static int RemoveUnused(string directory,HashSet<string> references)
    {
        lock(Gate)
        {
            ProfilePaths.AssertNoLinks(directory);
            if(!Directory.Exists(directory))return 0;
            var removed=0;
            foreach(var file in new DirectoryInfo(directory).GetFiles())
                if(ModsCustomizationOptions.Asset(file.Name,"png","mp4")&&!references.Contains(file.Name))
                {ProfilePaths.AssertNoLinks(file.FullName);File.Delete(file.FullName);removed++;}
            return removed;
        }
    }
    internal static Uri? ResolveIn(string directory, string name, string extension)
    {
        if (name.Length == 0 || !ModsCustomizationOptions.Asset(name, extension)) return null;
        var target = Path.Combine(directory, name);
        ProfilePaths.AssertNoLinks(target);
        var info=new FileInfo(target);
        return info.Exists&&info.Length>0&&info.Length<=(extension=="mp4"?3L*1024*1024:2L*1024*1024) ? new Uri(target) : null;
    }
    internal static ImageSource? Load(Uri? address,int width=64)
    {
        if (address is null) return null;
        try
        {
            using var stream = File.OpenRead(address.LocalPath);
            var image = new BitmapImage(); image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = width; image.StreamSource = stream; image.EndInit(); image.Freeze(); return image;
        }
        catch (Exception error) when (error is IOException or NotSupportedException or ArgumentException)
        { CrashLog.Write("Custom artwork unavailable", error); return null; }
    }
}
