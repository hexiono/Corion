using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using CefSharp;
using CefSharp.Wpf.HwndHost;
using Microsoft.Win32;

namespace Corion.Shell;

/// <summary>
/// "Open in Brave" for video Corion doesn't play: DRM (Widevine; QA COR-007; Netflix, Spotify, Disney+ ...)
/// and video whose codec this engine lacks. Corion's CEF is built with H.264/AAC
/// (github.com/hexiono/corion-cef), so MP4 plays; on a build with the official CEF it still fails here. On a DRM
/// site, or a page whose MP4 video just failed, a slim bar under the toolbar offers to open the same address in the browser picked
/// in Settings (VideoBrowser; auto = Brave, else Edge). YouTube is never offered: it plays in Corion.
/// Nothing opens by itself. Private tabs open the other browser's private window. "Not now" hides the bar
/// for that site until Corion restarts.
/// The bar shares the Find row (no layout rows added) and steps aside while Find is open.
/// </summary>
public partial class MainWindow
{
    private static readonly (string Domain, string Name)[] DrmSites =
    [
        ("netflix.com", "Netflix"), ("open.spotify.com", "Spotify"), ("disneyplus.com", "Disney+"),
        ("primevideo.com", "Prime Video"), ("music.amazon.com", "Amazon Music"), ("max.com", "Max"),
        ("hbomax.com", "HBO Max"), ("hulu.com", "Hulu"), ("paramountplus.com", "Paramount+"),
        ("tv.apple.com", "Apple TV+"), ("music.apple.com", "Apple Music"), ("crunchyroll.com", "Crunchyroll"),
        ("peacocktv.com", "Peacock"), ("skyshowtime.com", "SkyShowtime"), ("dazn.com", "DAZN"),
        ("listen.tidal.com", "Tidal"), ("deezer.com", "Deezer"),
    ];

    private readonly HashSet<string> drmDismissed = new(StringComparer.OrdinalIgnoreCase);
    private Border? drmBar;
    private TextBlock? drmText;
    private Button? drmOpen;
    private string? drmAddress;
    private bool drmPrivate;

    internal static bool IsYouTube(string host) =>
        host.Equals("youtube.com", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".youtube.com", StringComparison.OrdinalIgnoreCase) ||
        host.Equals("youtu.be", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".youtube-nocookie.com", StringComparison.OrdinalIgnoreCase);

    /// <summary>Watches the page's own video and audio; an MP4 one that fails to play is reported once.</summary>
    /// <remarks>Only a codec failure counts ("no supported streams"): a missing or broken .mp4 link fails with a plain
    /// "Format error" and must not offer another browser (3 Dec 2026). A failed &lt;source&gt; sets no error, so its address is
    /// tried once in a muted, detached probe to read the reason.</remarks>
    private const string MediaObserverScript = "(() => { if (window.__corionMedia) return; window.__corionMedia = true; let sent = false; const tried = new Set(); " +
        "const mp4 = text => /\\.(mp4|m4v|m4a|mov|aac)(\\?|#|$)|mp4|avc1|h264|mp4a|aac/i.test(text || ''); " +
        "const codec = error => !!error && (error.code === 3 || error.code === 4 && /NO_SUPPORTED_STREAMS|no supported streams|DECODER_ERROR_NOT_SUPPORTED/i.test(error.message || '')); " +
        "const report = () => { if (sent) return; sent = true; CefSharp.PostMessage({ type: 'corion.media.unsupported' }); }; " +
        "const probe = src => { if (!src || tried.has(src) || tried.size > 8) return; tried.add(src); const test = document.createElement('video'); test.muted = true; test.preload = 'metadata'; " +
        "test.onerror = () => { if (codec(test.error)) report(); test.removeAttribute('src'); test.load(); }; test.onloadedmetadata = () => { test.removeAttribute('src'); test.load(); }; test.src = src; }; " +
        "const check = media => { if (sent || !(media instanceof HTMLMediaElement)) return; " +
        "const typed = !(document.contentType || '').startsWith('video/') && !(document.contentType || '').startsWith('audio/'); " +
        "if (media.error) { if (codec(media.error) && (!typed || mp4(media.currentSrc || media.src))) report(); return; } " +
        // Every <source> failed (no error is set): an MP4 type this engine rules out is enough; otherwise an MP4 source is probed
        // (this engine says "maybe" to video/mp4, since AV1/VP9 in MP4 play).
        "if (media.networkState !== 3) return; const sources = [...media.querySelectorAll('source')]; " +
        "if (sources.some(s => mp4(s.type) && media.canPlayType(s.type) === '')) return report(); " +
        "const other = sources.find(s => mp4(s.type) || mp4(s.src)); if (other) probe(other.src); }; " +
        "addEventListener('error', e => { const t = e.target; setTimeout(() => check(t instanceof HTMLSourceElement ? t.parentElement : t), 0); }, true); " +
        "document.querySelectorAll('video, audio').forEach(check); })();";

    private void InstallMediaObserver(BrowserTab tab, ChromiumWebBrowser browser, string loadedAddress)
    {
        if (closed || !IsCurrentBrowser(tab, browser) || browser.Address != loadedAddress || !browser.CorionCanRunScripts() ||
            !Uri.TryCreate(loadedAddress, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http") || IsYouTube(uri.Host)) return;
        if (tab.UnsupportedMediaAddress is { } failed && failed != loadedAddress) tab.UnsupportedMediaAddress = null;
        browser.ExecuteScriptAsync(MediaObserverScript);
    }

    private void ReceiveUnsupportedMedia(BrowserTab tab, ChromiumWebBrowser browser, string frameAddress) => QueueUi(() =>
    {
        if (closed || !IsCurrentBrowser(tab, browser) || browser.Address != frameAddress ||
            !Uri.TryCreate(frameAddress, UriKind.Absolute, out var uri) || IsYouTube(uri.Host)) return;
        tab.UnsupportedMediaAddress = frameAddress;
        if (tab == activeTab) RefreshDrmHandoff();
    });

    internal static string? DrmSiteName(string? address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http")) return null;
        foreach (var (domain, name) in DrmSites)
            if (uri.Host.Equals(domain, StringComparison.OrdinalIgnoreCase) || uri.Host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase))
                return name;
        return null;
    }

    /// <summary>An installed browser's exe from Windows' App Paths list, else from its usual folders; null if not installed.</summary>
    private static string? FindApp(string exe, params string[] usual)
    {
        foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            try
            {
                using var key = hive.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\App Paths\" + exe);
                if (key?.GetValue(null) is string registered && File.Exists(registered.Trim('"'))) return registered.Trim('"');
            }
            catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        }
        return usual.Select(Environment.ExpandEnvironmentVariables).FirstOrDefault(File.Exists);
    }

    internal static string? FindBrave() => FindApp("brave.exe",
        @"%ProgramFiles%\BraveSoftware\Brave-Browser\Application\brave.exe", @"%ProgramFiles(x86)%\BraveSoftware\Brave-Browser\Application\brave.exe",
        @"%LocalAppData%\BraveSoftware\Brave-Browser\Application\brave.exe");

    /// <summary>The browser chosen in Settings, falling back to Brave, then Edge (always on Windows; exe may be null = use its link).</summary>
    private (string Name, string? Exe, string PrivateFlag) VideoBrowser()
    {
        (string, string?, string)? Pick(string id) => id switch
        {
            "brave" => FindBrave() is { } brave ? ("Brave", brave, "--incognito") : null,
            "chrome" => FindApp("chrome.exe", @"%ProgramFiles%\Google\Chrome\Application\chrome.exe", @"%LocalAppData%\Google\Chrome\Application\chrome.exe") is { } chrome ? ("Chrome", chrome, "--incognito") : null,
            "firefox" => FindApp("firefox.exe", @"%ProgramFiles%\Mozilla Firefox\firefox.exe") is { } firefox ? ("Firefox", firefox, "-private-window") : null,
            "edge" => ("Edge", FindApp("msedge.exe", @"%ProgramFiles(x86)%\Microsoft\Edge\Application\msedge.exe", @"%ProgramFiles%\Microsoft\Edge\Application\msedge.exe"), "--inprivate"),
            _ => null,
        };
        return Pick(settings.Current.VideoBrowser) ?? Pick("brave") ?? Pick("edge")!.Value;
    }

    private void RefreshDrmHandoff()
    {
        if (closed) return;
        var address = activeTab is { BrowserClosing: false, IsBurning: false } tab && !tab.Browser.IsDisposed ? tab.Browser.Address : null;
        var name = DrmSiteName(address);
        var host = Uri.TryCreate(address, UriKind.Absolute, out var uri) ? uri.Host : "";
        var mp4 = name is null && address is not null && activeTab!.UnsupportedMediaAddress == address && !IsYouTube(host);
        var show = (name is not null || mp4) && !drmDismissed.Contains(host) && FindBar.Visibility != Visibility.Visible;
        if (!show)
        {
            if (drmBar is { Visibility: Visibility.Visible })
            {
                drmBar.Visibility = Visibility.Collapsed;
                if (FindBar.Visibility != Visibility.Visible) FindRow.Height = new GridLength(0);
            }
            return;
        }
        EnsureDrmBar();
        drmAddress = address; drmPrivate = activeTab!.IsPrivate;
        drmText!.Text = mp4 ? UiText.T("This video's format doesn't play in Corion.")
            : UiText.T("{0} uses protected video (DRM), which Corion doesn't play.").Replace("{0}", name);
        drmOpen!.Content = UiText.T("Open in {0}").Replace("{0}", VideoBrowser().Name);
        AutomationProperties.SetName(drmOpen, (string)drmOpen.Content);
        drmBar!.Visibility = Visibility.Visible;
        FindRow.Height = new GridLength(40);
    }

    private void EnsureDrmBar()
    {
        if (drmBar is not null) return;
        drmText = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(14, 0, 12, 0) };
        drmText.SetResourceReference(TextBlock.ForegroundProperty, "ChromeText");
        drmOpen = new Button { Padding = new Thickness(14, 0, 14, 0), MinHeight = 28, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        if (TryFindResource("FlyoutPrimaryButton") is Style primary) drmOpen.Style = primary;
        drmOpen.Click += (_, _) => OpenInDrmBrowser();
        var later = new Button { Content = UiText.T("Not now"), Padding = new Thickness(12, 0, 12, 0), MinHeight = 28, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        if (TryFindResource("FlyoutRowButton") is Style row) later.Style = row;
        AutomationProperties.SetName(later, UiText.T("Not now"));
        later.Click += (_, _) =>
        {
            if (Uri.TryCreate(drmAddress, UriKind.Absolute, out var uri)) drmDismissed.Add(uri.Host);
            RefreshDrmHandoff();
        };
        var layout = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(later, Dock.Right); DockPanel.SetDock(drmOpen, Dock.Right);
        layout.Children.Add(later); layout.Children.Add(drmOpen); layout.Children.Add(drmText);
        drmBar = new Border { Child = layout, Visibility = Visibility.Collapsed, BorderThickness = new Thickness(0, 0, 0, 1) };
        drmBar.SetResourceReference(Border.BackgroundProperty, "ChromePanel");
        drmBar.SetResourceReference(Border.BorderBrushProperty, "ChromeDivider");
        AutomationProperties.SetName(drmBar, UiText.T("Unsupported video notice"));
        System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(drmBar, true);
        Grid.SetRow(drmBar, Grid.GetRow(FindBar));
        Grid.SetColumnSpan(drmBar, Math.Max(1, Grid.GetColumnSpan(FindBar)));
        Grid.SetColumn(drmBar, Grid.GetColumn(FindBar));
        ((Panel)FindBar.Parent).Children.Add(drmBar);
        // Find opening takes the row; when it closes, the bar comes back if still wanted.
        FindBar.IsVisibleChanged += (_, _) => Dispatcher.BeginInvoke(new Action(RefreshDrmHandoff));
    }

    /// <summary>Opens an http(s) address in the video browser from Settings and returns its name.</summary>
    internal string OpenInVideoBrowser(string address, bool isPrivate)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http")) throw new ArgumentException("Only web addresses can be opened.");
        var (name, exe, privateFlag) = VideoBrowser();
        if (exe is not null)
        {
            var start = new ProcessStartInfo(exe) { UseShellExecute = false };
            if (isPrivate) start.ArgumentList.Add(privateFlag);
            start.ArgumentList.Add(uri.AbsoluteUri);
            Process.Start(start);
        }
        else Process.Start(new ProcessStartInfo("microsoft-edge:" + uri.AbsoluteUri) { UseShellExecute = true });
        return name;
    }

    private void OpenInDrmBrowser()
    {
        if (drmAddress is not { } address) return;
        try { OpenInVideoBrowser(address, drmPrivate); }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            CorionMessageBox.Show(this, UiText.T("The other browser could not be opened.") + "\n" + error.Message, "Corion", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
