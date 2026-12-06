using System.IO;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CefSharp.Wpf.HwndHost;

namespace Corion.Shell;

public partial class MainWindow
{
    private readonly Dictionary<(BrowserTab Tab, string Request), CancellationTokenSource> shortcutIconRequests = [];

    private bool IsShortcutIconDocument(BrowserTab tab, ChromiumWebBrowser browser, string documentId) =>
        !closed && !clearingBrowsingData && !tab.IsBurning && IsCurrentBrowser(tab, browser) &&
        IsNormalStartPage(browser.Address) && browser is TabWebBrowser view &&
        !view.Presentation.IsWaiting && view.Presentation.DocumentId == documentId;

    private void ReceiveShortcutIconMessage(BrowserTab tab, ChromiumWebBrowser browser,
        IDictionary<string, object> message, bool cancel)
    {
        // Copy bounded values before the CEF callback releases its frame wrapper.
        if (!message.TryGetValue("documentId", out var documentValue) || documentValue is not string documentId ||
            documentId.Length is 0 or > 80 ||
            !message.TryGetValue("requestId", out var requestValue) || requestValue is not string requestId ||
            requestId.Length is 0 or > 80) return;
        string? address = null;
        if (!cancel)
        {
            if (!message.TryGetValue("address", out var addressValue) || addressValue is not string input ||
                input.Length is 0 or > 2048 || !Uri.TryCreate(input, UriKind.Absolute, out var uri) ||
                uri.Scheme is not ("https" or "http") || uri.Host.Length == 0 || uri.UserInfo.Length != 0) return;
            // Icon discovery needs only the origin, not a login path/query/fragment.
            address = uri.GetLeftPart(UriPartial.Authority) + "/";
        }
        QueueUi(() =>
        {
            if (!IsShortcutIconDocument(tab, browser, documentId)) return;
            var key = (tab, requestId);
            if (cancel)
            {
                if (shortcutIconRequests.Remove(key, out var previous)) { previous.Cancel(); previous.Dispose(); }
                return;
            }
            if (activeTab != tab || !IsActive || shortcutIconRequests.ContainsKey(key)) return;
            // A saved link may finish while another link is being edited. Bound
            // simultaneous work without making the form wait for network I/O.
            if (shortcutIconRequests.Keys.Count(item => item.Tab == tab) >= 4)
            { SendShortcutIcon(tab, documentId, requestId, address!, null); return; }
            var pending = new CancellationTokenSource();
            shortcutIconRequests.Add(key, pending);
            _ = ResolveShortcutIconAsync(tab, browser, documentId, requestId, address!, pending);
        });
    }

    private async Task ResolveShortcutIconAsync(BrowserTab tab, ChromiumWebBrowser browser,
        string documentId, string requestId, string address, CancellationTokenSource pending)
    {
        var key = (tab, requestId);
        var token = pending.Token;
        try
        {
            ImageSource image = SuggestionIcons.BundledWebsiteIcon(address) ??
                services.Favicons.GetCached(address, tab.IsPrivate, tab.Session.SessionId);
            if (ReferenceEquals(image, FaviconService.GlobeIcon))
                image = await services.Favicons.ResolveAsync(address,
                    new[] { "favicon.ico", "favicon.png", "apple-touch-icon.png" }
                        .Select(path => new Uri(new Uri(address), path).AbsoluteUri),
                    tab.IsPrivate, tab.Session.SessionId, token);
            if (token.IsCancellationRequested || !IsShortcutIconDocument(tab, browser, documentId) ||
                !shortcutIconRequests.TryGetValue(key, out var current) || !ReferenceEquals(current, pending)) return;
            SendShortcutIcon(tab, documentId, requestId, address, EncodeShortcutIcon(image));
        }
        catch (Exception error) when (error is OperationCanceledException or ObjectDisposedException or IOException or
            NotSupportedException or ArgumentException or InvalidOperationException or
            System.Runtime.InteropServices.COMException)
        {
            if (!token.IsCancellationRequested && IsShortcutIconDocument(tab, browser, documentId))
                SendShortcutIcon(tab, documentId, requestId, address, null);
        }
        finally
        {
            if (shortcutIconRequests.TryGetValue(key, out var current) && ReferenceEquals(current, pending))
                shortcutIconRequests.Remove(key);
            pending.Dispose();
        }
    }

    private void SendShortcutIcon(BrowserTab tab, string documentId, string requestId, string address, string? icon)
    {
        var payload = JsonSerializer.Serialize(new { documentId, requestId, origin = new Uri(address).GetLeftPart(UriPartial.Authority), icon });
        ExecuteDashboardScript(tab, "window.corionDashboard?.receiveShortcutIcon(" + payload + ");", documentId);
    }

    private static string? EncodeShortcutIcon(ImageSource image)
    {
        if (image is not BitmapSource bitmap) return null;
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var buffer = new MemoryStream();
        encoder.Save(buffer);
        if (buffer.Length is 0 or > 24000) return null;
        return "data:image/png;base64," + Convert.ToBase64String(buffer.ToArray());
    }

    private void CancelShortcutIconRequests(BrowserTab? tab = null)
    {
        foreach (var key in shortcutIconRequests.Keys.Where(key => tab is null || key.Tab == tab).ToArray())
        {
            var pending = shortcutIconRequests[key];
            shortcutIconRequests.Remove(key);
            pending.Cancel(); pending.Dispose();
        }
    }
}
