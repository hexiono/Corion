using System.Windows;

namespace Corion.Shell;

public sealed partial record MediaWidgetLayout
{
    internal Rect Resolve(Rect ownerClientPixels)
    {
        if (ownerClientPixels.IsEmpty || ownerClientPixels.Width <= 0 || ownerClientPixels.Height <= 0) return Rect.Empty;
        var value = Normalize();
        return new(ownerClientPixels.X + value.X * ownerClientPixels.Width, ownerClientPixels.Y + value.Y * ownerClientPixels.Height,
            value.Width * ownerClientPixels.Width, value.Height * ownerClientPixels.Height);
    }

    internal static MediaWidgetLayout Capture(Rect ownerClientPixels, Rect windowPixels)
    {
        if (ownerClientPixels.IsEmpty || windowPixels.IsEmpty || ownerClientPixels.Width <= 0 || ownerClientPixels.Height <= 0) return new();
        return new MediaWidgetLayout((windowPixels.X - ownerClientPixels.X) / ownerClientPixels.Width,
            (windowPixels.Y - ownerClientPixels.Y) / ownerClientPixels.Height,
            windowPixels.Width / ownerClientPixels.Width, windowPixels.Height / ownerClientPixels.Height).Normalize();
    }
}
