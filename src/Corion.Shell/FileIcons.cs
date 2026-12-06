using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Corion.Shell;

/// <summary>The icon Windows shows for a kind of file. Asked by extension, so the file itself is never opened.</summary>
internal static class FileIcons
{
    private static readonly Dictionary<string, ImageSource?> known = new(StringComparer.OrdinalIgnoreCase);

    internal static ImageSource? For(string fileName)
    {
        string extension;
        try { extension = Path.GetExtension(fileName); } catch (ArgumentException) { extension = ""; }
        if (known.TryGetValue(extension, out var icon)) return icon;
        ImageSource? image = null;
        var info = new Info();
        if (SHGetFileInfo("x" + extension, 0x80, ref info, (uint)Marshal.SizeOf<Info>(), 0x100 | 0x10) != 0 && info.Icon != 0)
        {
            try { image = Imaging.CreateBitmapSourceFromHIcon(info.Icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions()); image.Freeze(); }
            catch (COMException) { image = null; }
            finally { DestroyIcon(info.Icon); }
        }
        return known[extension] = image;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Info { public nint Icon; public int Index; public uint Attributes; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string Type; }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern nint SHGetFileInfo(string path, uint attributes, ref Info info, uint size, uint flags);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(nint icon);
}

/// <summary>Progress painted as a row of dabs. The next dab flickers while the size is unknown.</summary>
internal sealed class DabBar : System.Windows.Controls.ProgressBar
{
    internal DabBar() { Template = null; Height = 12; ValueChanged += (_, _) => InvalidateVisual(); }
    protected override void OnRender(DrawingContext drawing)
    {
        const int count = 26;
        var step = ActualWidth / count; if (step <= 0) return;
        var done = IsIndeterminate ? 0 : Value / 100 * count;
        for (var k = 0; k < count; k++)
        {
            var tall = 8 + (k * 7 % 5) * .7; var wide = step * .56;
            drawing.PushTransform(new RotateTransform(12 + k * 5 % 9 - 4, k * step + wide / 2, ActualHeight / 2));
            var box = new Rect(k * step, (ActualHeight - tall) / 2, wide, tall);
            drawing.DrawRoundedRectangle(Background, null, box, 2.2, 2.2);
            var part = IsIndeterminate ? (k + Environment.TickCount / 180) % 7 == 0 ? 1 : 0 : Math.Clamp(done - k, 0, 1);
            if (part > 0) { drawing.PushOpacity(part); drawing.DrawRoundedRectangle(Foreground, null, box, 2.2, 2.2); drawing.Pop(); }
            drawing.Pop();
        }
    }
}
