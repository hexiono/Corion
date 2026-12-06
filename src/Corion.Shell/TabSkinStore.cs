using System.IO;

namespace Corion.Shell;

internal static class TabSkinStore
{
    internal static string DirectoryPath => ProfilePaths.FilePath("Mods", "TabSkins");
    internal static string ImportImage(string source) => ToolbarIconStore.ImportImage(source, DirectoryPath, 5L*1024*1024, 512, 128, false);
    internal static Uri? ResolveImage(string name) => ToolbarIconStore.ResolveIn(DirectoryPath, name, "png");
    internal static Uri? ResolveVideo(string name) => ToolbarIconStore.ResolveIn(DirectoryPath, name, "mp4");
    internal static async Task<TabSkinOptions> ImportVideoAsync(string source, IProgress<string> progress, CancellationToken cancellation)
    {
        var info = new FileInfo(source);
        if (!info.Exists || info.Length is <= 0 or > 20L*1024*1024 || info.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
            !Path.GetExtension(source).Equals(".mp4", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Choose a regular local MP4 up to 20 MiB and 10 seconds.");
        ModsMediaStore.RejectLinkedAncestors(info.DirectoryName!);
        var staging = ProfilePaths.FilePath("Mods", "TabImport", Guid.NewGuid().ToString("N"));
        ProfilePaths.AssertNoLinks(staging); Directory.CreateDirectory(staging);
        var video = Path.Combine(staging, "clip.mp4"); var poster = Path.Combine(staging, "poster.png");
        try
        {
            await ModsVideoConverter.ConvertTabSkinAsync(source, video, poster, progress, cancellation);
            cancellation.ThrowIfCancellationRequested();
            var videoName = ToolbarIconStore.Save(DirectoryPath, await File.ReadAllBytesAsync(video, cancellation), ".mp4", 64L*1024*1024);
            var imageName = ToolbarIconStore.Save(DirectoryPath, await File.ReadAllBytesAsync(poster, cancellation), ".png", 64L*1024*1024);
            return new(imageName, videoName);
        }
        finally
        {
            foreach (var path in new[]{video, poster}) if (File.Exists(path)) File.Delete(path);
            Directory.Delete(staging);
        }
    }
}
