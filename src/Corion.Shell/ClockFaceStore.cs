using System.IO;
using System.Windows.Media.Imaging;
namespace Corion.Shell;
internal static class ClockFaceStore
{
    internal static string Import(string source,CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var extension=Path.GetExtension(source).ToLowerInvariant();
        if(extension is not (".png" or ".jpg" or ".jpeg" or ".gif"))throw new ArgumentException("Choose a local clock picture or GIF.");
        ProfilePaths.AssertNoLinks(source);
        var info=new FileInfo(source);
        if(!info.Exists || info.Length is <=0 or >10*1024*1024)throw new ArgumentException("Clock faces must be smaller than 10 MB.");
        if(extension!=".gif")return ToolbarIconStore.ImportImage(source,ModsMediaStore.DirectoryPath,10*1024*1024,1024,1024,false,512L*1024*1024);
        using(var input=File.OpenRead(source))
        {
            var decoder=BitmapDecoder.Create(input,BitmapCreateOptions.DelayCreation,BitmapCacheOption.None);
            if(decoder.Frames.Count is <1 or >300 || decoder.Frames.Any(f=>f.PixelWidth is <1 or >1024 || f.PixelHeight is <1 or >1024))
                throw new ArgumentException("Clock GIFs support up to 300 frames at 1024 pixels per side.");
        }
        return ModsMediaStore.Import(source,false,cancellation);
    }
}
