using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Corion.Shell;

/// <summary>Local icons only; suggestion icons never make favicon network requests.</summary>
internal static class SuggestionIcons
{
    private sealed record Site(string Address, string[] Hosts, string[] Names, string Asset)
    {
        internal Lazy<ImageSource> Icon { get; } = new(() => LoadBundledIcon(Asset));
    }

    private static readonly Site[] Sites =
    [
        new("https://www.youtube.com/", ["youtube.com", "youtu.be"], ["youtube", "you tube", "yotube", "yt"], "youtube.ico"),
        new("https://mail.google.com/", ["mail.google.com", "gmail.com"], ["gmail", "google mail"], "gmail.ico"),
        new("https://github.com/", ["github.com"], ["github", "git hub"], "github.png"),
        new("https://discord.com/", ["discord.com", "discord.gg"], ["discord"], "discord.ico"),
        new("https://www.reddit.com/", ["reddit.com", "redd.it"], ["reddit"], "reddit.png"),
        new("https://www.roblox.com/", ["roblox.com"], ["roblox"], "roblox.ico"),
        new("https://open.spotify.com/", ["spotify.com"], ["spotify"], "spotify.ico")
    ];

    private static readonly ImageSource SearchIcon = CreateSearchIcon();

    internal static ImageSource? BundledWebsiteIcon(string address) =>
        Sites.FirstOrDefault(candidate => MatchesHost(address, candidate))?.Icon.Value;

    public static ImageSource ForQuery(string query, FaviconService favicons)
    {
        var address = SiteAddress(query);
        if (address is null) return SearchIcon;
        var site = Sites.FirstOrDefault(candidate => MatchesHost(address, candidate));
        if (site is not null) return site.Icon.Value;
        return favicons.GetCached(address);
    }

    // Icon hints never replace the suggestion's navigation/search destination.
    public static string? SiteAddress(string query)
    {
        var name = query.Trim();
        var namedSite = Sites.FirstOrDefault(site => site.Names.Any(alias =>
            name.Equals(alias, StringComparison.OrdinalIgnoreCase) ||
            name.Equals(alias + " login", StringComparison.OrdinalIgnoreCase) ||
            name.Equals(alias + " sign in", StringComparison.OrdinalIgnoreCase) ||
            name.Equals(alias + " signin", StringComparison.OrdinalIgnoreCase)));
        if (namedSite is not null) return namedSite.Address;
        if (NavigationRouter.IsSearch(name)) return null;
        var address = NavigationRouter.Resolve(name);
        return Uri.TryCreate(address, UriKind.Absolute, out var uri) &&
            uri.Scheme is "https" or "http" ? uri.AbsoluteUri : null;
    }

    private static bool MatchesHost(string address, Site site) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && site.Hosts.Any(host =>
            uri.IdnHost.Equals(host, StringComparison.OrdinalIgnoreCase) ||
            uri.IdnHost.EndsWith("." + host, StringComparison.OrdinalIgnoreCase));

    private static ImageSource LoadBundledIcon(string asset)
    {
        try
        {
            var resource = Application.GetResourceStream(new Uri("pack://application:,,,/assets/site-icons/" + asset));
            if (resource is null) return FaviconService.GlobeIcon;
            using var stream = resource.Stream;
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            var frame = decoder.Frames.OrderBy(frame => Math.Abs(frame.PixelWidth - 32)).First();
            frame.Freeze();
            return frame;
        }
        catch (Exception error) when (error is IOException or NotSupportedException or InvalidOperationException or
            ArgumentException or FormatException or System.Runtime.InteropServices.COMException)
        { return FaviconService.GlobeIcon; }
    }

    private static ImageSource CreateSearchIcon()
    {
        var pen = new Pen(new SolidColorBrush(Color.FromRgb(170, 170, 170)), 1.5)
        { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        var drawing = new DrawingGroup();
        drawing.Children.Add(new GeometryDrawing(null, pen, new EllipseGeometry(new Point(6.5, 6.5), 4.5, 4.5)));
        drawing.Children.Add(new GeometryDrawing(null, pen, Geometry.Parse("M10,10 L14,14")));
        var image = new DrawingImage(drawing);
        image.Freeze();
        return image;
    }
}
