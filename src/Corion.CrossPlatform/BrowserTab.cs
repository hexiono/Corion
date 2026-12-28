using Avalonia.Threading;
using Xilium.CefGlue.Avalonia;
using Xilium.CefGlue.Common.Events;

namespace Corion.CrossPlatform;

/// <summary>
/// One browser tab. Owns an <see cref="AvaloniaCefBrowser"/> and re-exposes its
/// state (title, address, loading, navigation history) as change notifications
/// marshalled to the UI thread, so the shell can stay in sync with each tab.
/// </summary>
public sealed class BrowserTab : IDisposable
{
    private bool _disposed;

    public BrowserTab(string address)
    {
        Address = address;
        Title = "New Tab";

        // Setting Address before the browser is created queues it as the
        // initial URL, so the tab starts navigating immediately.
        Browser = new AvaloniaCefBrowser { Address = address };

        Browser.TitleChanged += (_, title) => NotifyOnUi(() => Title = title);
        Browser.AddressChanged += (_, address) => NotifyOnUi(() => Address = address);
        Browser.LoadingStateChange += (_, e) => NotifyOnUi(() =>
        {
            IsLoading = e.IsLoading;
            CanGoBack = e.CanGoBack;
            CanGoForward = e.CanGoForward;
        });
    }

    /// <summary>The CEF browser control hosting this tab's page.</summary>
    public AvaloniaCefBrowser Browser { get; }

    public string Title { get; private set; }
    public string Address { get; private set; }
    public bool IsLoading { get; private set; }
    public bool CanGoBack { get; private set; }
    public bool CanGoForward { get; private set; }

    /// <summary>Raised on the UI thread whenever any of the state above changes.</summary>
    public event Action<BrowserTab>? Changed;

    public void Navigate(string address) => Browser.Address = address;

    public void GoBack() => Browser.GoBack();

    public void GoForward() => Browser.GoForward();

    public void Reload() => Browser.Reload(ignoreCache: false);

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        Browser.Dispose();
    }

    // CEF raises its events on CEF threads; marshal state updates to the UI thread.
    private void NotifyOnUi(Action update)
    {
        if (_disposed)
            return;
        Dispatcher.UIThread.Post(() =>
        {
            if (_disposed)
                return;
            update();
            Changed?.Invoke(this);
        });
    }
}
