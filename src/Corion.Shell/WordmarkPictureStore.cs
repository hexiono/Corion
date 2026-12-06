using System.IO;
using System.Windows.Media.Imaging;
namespace Corion.Shell;
// The picture shown inside the CORION letters on the start page.
internal static class WordmarkPictureStore
{
    internal static string Import(string source,CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var extension=Path.GetExtension(source).ToLowerInvariant();
        if(extension is not (".png" or ".jpg" or ".jpeg" or ".gif"))throw new ArgumentException("Choose a local PNG, JPG or GIF for the CORION letters.");
        ProfilePaths.AssertNoLinks(source);
        var info=new FileInfo(source);
        if(!info.Exists || info.Length is <=0 or >20*1024*1024)throw new ArgumentException("Wordmark pictures must be smaller than 20 MB.");
        if(extension!=".gif")return ToolbarIconStore.ImportImage(source,ModsMediaStore.DirectoryPath,20*1024*1024,1920,1920,false,512L*1024*1024);
        using(var input=File.OpenRead(source))
        {
            var decoder=BitmapDecoder.Create(input,BitmapCreateOptions.DelayCreation,BitmapCacheOption.None);
            if(decoder.Frames.Count is <1 or >300 || decoder.Frames.Any(f=>f.PixelWidth is <1 or >1920 || f.PixelHeight is <1 or >1920))
                throw new ArgumentException("Wordmark GIFs support up to 300 frames at 1920 pixels per side.");
        }
        return ModsMediaStore.Import(source,false,cancellation);
    }
}
