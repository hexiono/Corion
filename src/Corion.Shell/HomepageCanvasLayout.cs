namespace Corion.Shell;

internal readonly record struct CanvasRect(double X, double Y, double Width, double Height);
internal readonly record struct CanvasSizeBounds(double MinWidth, double MinHeight, double MaxWidth, double MaxHeight);
internal static class HomepageCanvasLayout
{
    internal static (double X, double Y) Place(CanvasPlacement p, double width, double height, double viewportWidth, double viewportHeight) =>
        (p.X * Math.Max(0, viewportWidth - width), p.Y * Math.Max(0, viewportHeight - height));
    internal static CanvasPlacement Normalize(string id, double x, double y, double width, double height, double viewportWidth, double viewportHeight) =>
        new(id, viewportWidth > width ? Math.Clamp(x / (viewportWidth - width), 0, 1) : 0,
            viewportHeight > height ? Math.Clamp(y / (viewportHeight - height), 0, 1) : 0);
    internal static (double X, double Y) MoveGroup(CanvasRect[] selection, double dx, double dy, double width, double height)
    {
        if (selection.Length == 0) return (0, 0);
        var left = selection.Min(r => r.X); var top = selection.Min(r => r.Y);
        var right = selection.Max(r => r.X + r.Width); var bottom = selection.Max(r => r.Y + r.Height);
        return (Math.Clamp(dx, -left, Math.Max(-left, width - right)),
            Math.Clamp(dy, -top, Math.Max(-top, height - bottom)));
    }
    internal static CanvasRect Resize(CanvasRect start, string corner, double dx, double dy, CanvasSizeBounds bounds,
        double viewportWidth, double viewportHeight, bool aspectLocked)
    {
        if (corner is not ("nw" or "ne" or "sw" or "se")) throw new ArgumentException("Choose a corner.");
        var west = corner.Contains('w'); var north = corner.Contains('n');
        var anchorX = Math.Clamp(west ? start.X + start.Width : start.X, 0, Math.Max(0, viewportWidth));
        var anchorY = Math.Clamp(north ? start.Y + start.Height : start.Y, 0, Math.Max(0, viewportHeight));
        var maxWidth = Math.Max(0, Math.Min(bounds.MaxWidth, west ? anchorX : viewportWidth - anchorX));
        var maxHeight = Math.Max(0, Math.Min(bounds.MaxHeight, north ? anchorY : viewportHeight - anchorY));
        var width = start.Width + (west ? -dx : dx); var height = start.Height + (north ? -dy : dy);
        if (aspectLocked && start.Width > 0 && start.Height > 0)
        {
            var maxScale = Math.Min(maxWidth / start.Width, maxHeight / start.Height);
            var minScale = Math.Min(maxScale, Math.Max(bounds.MinWidth / start.Width, bounds.MinHeight / start.Height));
            var scale = Math.Clamp((width * start.Width + height * start.Height) / (start.Width * start.Width + start.Height * start.Height), minScale, maxScale);
            width = start.Width * scale; height = start.Height * scale;
        }
        else { width = Math.Clamp(width, Math.Min(bounds.MinWidth, maxWidth), maxWidth); height = Math.Clamp(height, Math.Min(bounds.MinHeight, maxHeight), maxHeight); }
        return new(west ? anchorX - width : anchorX, north ? anchorY - height : anchorY, width, height);
    }
    internal static (double Width, double Height) FitSize(double width, double height, double viewportWidth, double viewportHeight, bool aspectLocked)
    {
        if (!aspectLocked) return (Math.Min(width, viewportWidth), Math.Min(height, viewportHeight));
        var scale = Math.Max(0, Math.Min(1, Math.Min(viewportWidth / width, viewportHeight / height)));
        return (width * scale, height * scale);
    }
}
