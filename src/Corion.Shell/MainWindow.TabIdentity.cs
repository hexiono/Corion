using System.ComponentModel;
using CefSharp;
using CefSharp.Handler;
using CefSharp.Wpf.HwndHost;

namespace Corion.Shell;

public partial class MainWindow
{
    private Action InitializeTabIdentity(BrowserTab tab, ChromiumWebBrowser browser)
    {
        var activity = tab.Activity;
        var previousDisplayHandler = browser.DisplayHandler;
        var privateScope = tab.IsPrivate ? tab.Session.SessionId : string.Empty;
        var detached = 0;
        CancellationTokenSource? iconRequest = null;
        bool CanUseIdentity() => Volatile.Read(ref detached) == 0 && IsCurrentBrowser(tab, browser);

        void CancelIconRequest()
        {
            var pending = iconRequest;
            iconRequest = null;
            pending?.Cancel();
            pending?.Dispose();
        }

        void RefreshCachedIcon()
        {
            if (!CanUseIdentity()) return;
            tab.Favicon = services.Favicons.GetCached(tab.Address, tab.IsPrivate, privateScope);
        }

        void AddressChanged(object? sender, PropertyChangedEventArgs args)
        {
            if (args.PropertyName != nameof(BrowserTab.Address)) return;
            CancelIconRequest();
            RefreshCachedIcon();
            if (dismissedMusicSource == tab && (browser as TabWebBrowser)?.NativeNavigationVersion != dismissedMusicNavigation) dismissedMusicSource = null;
            RefreshMusicWatchVisibility();
        }

        void CachedIconsChanged() => QueueUi(RefreshCachedIcon);
        void AudioChanged(bool playing) => QueueUi(() =>
        {
            if (CanUseIdentity() && ReferenceEquals(tab.Activity, activity))
            {
                tab.IsAudioPlaying = playing;
                if (!playing && dismissedMusicSource == tab) dismissedMusicSource = null;
                RefreshMusicWatchVisibility();
                if (playing && IsActive) DetectMusicPlayback(this, EventArgs.Empty);
            }
        });

        async Task ResolveIconAsync(string pageAddress, string[] urls)
        {
            if (!CanUseIdentity() || browser.Address != pageAddress || tab.Address != pageAddress) return;
            CancelIconRequest();
            var pending = new CancellationTokenSource();
            iconRequest = pending;
            var token = pending.Token;
            try
            {
                var image = await services.Favicons.ResolveAsync(pageAddress, urls, tab.IsPrivate,
                    privateScope, token);
                if (!token.IsCancellationRequested && CanUseIdentity() && browser.Address == pageAddress && tab.Address == pageAddress)
                    tab.Favicon = image;
            }
            catch (Exception error) when (error is OperationCanceledException or ObjectDisposedException or InvalidOperationException)
            { }
            finally
            {
                if (ReferenceEquals(iconRequest, pending)) iconRequest = null;
                pending.Dispose();
            }
        }

        var handler = new TabIdentityDisplayHandler((pageAddress, urls) =>
        {
            if (Volatile.Read(ref detached) != 0) return;
            QueueUi(async () => await ResolveIconAsync(pageAddress, urls));
        }, fullscreen =>
        {
            if (Volatile.Read(ref detached) == 0) QueueUi(() => PageFullscreenChanged(tab, browser, fullscreen));
        });
        browser.DisplayHandler = handler;
        tab.PropertyChanged += AddressChanged;
        services.Favicons.Changed += CachedIconsChanged;
        if (activity is not null) activity.CurrentAudioChanged += AudioChanged;
        tab.IsAudioPlaying = activity?.IsAudioPlaying == true;
        // AttachBrowser runs before a new tab is inserted into the tab list.
        tab.Favicon = services.Favicons.GetCached(tab.Address, tab.IsPrivate, privateScope);

        return () =>
        {
            if (Interlocked.Exchange(ref detached, 1) != 0) return;
            CancelIconRequest();
            tab.PropertyChanged -= AddressChanged;
            services.Favicons.Changed -= CachedIconsChanged;
            if (activity is not null) activity.CurrentAudioChanged -= AudioChanged;
            if (ReferenceEquals(browser.DisplayHandler, handler)) browser.DisplayHandler = previousDisplayHandler;
            tab.IsAudioPlaying = false;
            if (tab.IsPrivate) services.Favicons.ForgetPrivateScope(privateScope);
        };
    }

    private sealed class TabIdentityDisplayHandler(Action<string, string[]> changed, Action<bool> fullscreenChanged) : DisplayHandler
    {
        protected override void OnFullscreenModeChange(IWebBrowser chromiumWebBrowser, IBrowser browser, bool fullscreen)
        {
            if (browser.IsPopup) return; // a popup window's video must not turn the tab full screen
            // Here on Chromium's thread, before Corion's window has grown: keep Chromium's window in its place (see TabWebBrowser.PinNativeView).
            if (fullscreen && chromiumWebBrowser is TabWebBrowser view) view.PinNativeView(browser, true);
            fullscreenChanged(fullscreen);
        }

        // Popup windows (Corion-UI issues 110/115) share this handler: their title bar shows the page title and the site.
        protected override void OnTitleChanged(IWebBrowser chromiumWebBrowser, TitleChangedEventArgs titleChangedArgs)
        {
            if (titleChangedArgs.Browser is { IsPopup: true } popup) PopupWindows.Show(popup, titleChangedArgs.Title);
        }

        protected override void OnAddressChanged(IWebBrowser chromiumWebBrowser, AddressChangedEventArgs addressChangedArgs)
        {
            if (addressChangedArgs.Browser is { IsPopup: true } popup) PopupWindows.Show(popup, null, addressChangedArgs.Address);
        }

        protected override void OnFaviconUrlChange(IWebBrowser chromiumWebBrowser, IBrowser browser, IList<string> urls)
        {
            if (browser.IsPopup) return; // the popup's icon is not the tab's
            // The browser is borrowed from this callback. Only the acquired frame
            // is ours; copy URL values before returning to Chromium.
            try
            {
                if (browser.IsDisposed) return;
                using var frame = browser.MainFrame;
                if (frame is null || frame.IsDisposed || !frame.IsValid) return;
                changed(frame.Url, urls.Where(url => !string.IsNullOrWhiteSpace(url) && url.Length <= 524288)
                    .Distinct(StringComparer.Ordinal).Take(3).ToArray());
            }
            catch (Exception error) when (error is ObjectDisposedException or InvalidOperationException) { }
        }
    }
}
