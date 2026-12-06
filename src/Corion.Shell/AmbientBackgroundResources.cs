using System.IO;
using System.Text.RegularExpressions;
using CefSharp;
using CefSharp.Handler;

namespace Corion.Shell;

/// <summary>Only the installed normal homepage can fetch bounded imported GIF bytes.</summary>
internal static class AmbientBackgroundResources
{
    internal const string Scheme = "corion-bg", Host = "gif";
    internal const long MaximumBytes = 25L * 1024 * 1024;
    internal static string StartAddress => new Uri(Path.Combine(AppContext.BaseDirectory, "Pages", "start.html")).AbsoluteUri;
    internal static bool IsAssetName(string? name) => name is not null && Regex.IsMatch(name, "^[a-f0-9]{64}\\.gif$", RegexOptions.CultureInvariant);
    internal static string? GifUrl(string? name) => IsAssetName(name) ? Scheme + "://" + Host + "/" + name : null;

    internal static bool TrustedFrame(string? frameAddress, string? topAddress, bool isMain, string startAddress)
    {
        static bool Same(string? actual, string expected) => Uri.TryCreate(actual, UriKind.Absolute, out var a) && Uri.TryCreate(expected, UriKind.Absolute, out var b) &&
            a.IsFile && b.IsFile && a.Query.Length == 0 && string.Equals(a.GetLeftPart(UriPartial.Path), b.GetLeftPart(UriPartial.Path), StringComparison.OrdinalIgnoreCase);
        return isMain && Same(frameAddress, startAddress) && Same(topAddress, startAddress);
    }

    internal static string? AssetFromRequest(string? address, string method)
    {
        if (method != "GET" || !Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme != Scheme || uri.Host != Host ||
            uri.UserInfo.Length != 0 || !uri.IsDefaultPort || uri.Query.Length != 0 || uri.Fragment.Length != 0) return null;
        var name = uri.AbsolutePath[1..]; return IsAssetName(name) && uri.AbsolutePath == "/" + name ? name : null;
    }

    internal sealed class NormalContextHandler : RequestContextHandler
    {
        protected override void OnRequestContextInitialized(IRequestContext requestContext) => Initialize(requestContext);

        /// <summary>Normal profile setup on CEF's UI thread, once the profile is ready.</summary>
        internal static void Initialize(IRequestContext requestContext)
        {
            if (!requestContext.RegisterSchemeHandlerFactory(Scheme, Host, new GifFactory()))
                CrashLog.Write("Homepage GIF resource scheme could not register");
            // Chromium's own "Recent download history" bubble popped up at the window's top-left after every
            // finished download, next to Corion's own Downloads panel. Set here: before the profile is
            // initialized, Chromium does not keep preferences.
            const string downloadBubble = "download_bubble.partial_view_enabled";
            string? error = "not settable";
            if (!requestContext.CanSetPreference(downloadBubble) || !requestContext.SetPreference(downloadBubble, false, out error))
                CrashLog.Write("Chromium download bubble could not be turned off", details: error);
        }
    }

    private sealed class GifFactory : ISchemeHandlerFactory
    {
        public IResourceHandler? Create(IBrowser browser, IFrame frame, string schemeName, IRequest request)
        {
            if (browser is null || frame is null || browser.IsDisposed || frame.IsDisposed || !frame.IsValid ||
                !TrustedFrame(frame.Url, frame.Url, frame.IsMain, StartAddress) || AssetFromRequest(request.Url, request.Method) is not { } name) return null;
            FileStream? stream = null;
            try
            {
                if (ModsMediaStore.Resolve(name) is not { IsFile: true } uri) return null;
                stream = new FileStream(uri.LocalPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (stream.Length is <= 0 or > MaximumBytes) { stream.Dispose(); return null; }
                var header = new byte[6]; var read = stream.Read(header, 0, header.Length); stream.Position = 0;
                if (read != 6 || header[0] != 'G' || header[1] != 'I' || header[2] != 'F' || header[3] != '8' || header[4] is not (55 or 57) || header[5] != 'a')
                { stream.Dispose(); return null; }
                var handler = new ResourceHandler("image/gif", stream, autoDisposeStream: true);
                handler.Headers["Access-Control-Allow-Origin"] = "null";
                handler.Headers["Cache-Control"] = "no-store";
                handler.Headers["X-Content-Type-Options"] = "nosniff";
                return handler;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { stream?.Dispose(); return null; }
        }
    }
}
