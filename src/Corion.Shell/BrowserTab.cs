using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CefSharp.Wpf.HwndHost;

namespace Corion.Shell;

public sealed class BrowserTab : INotifyPropertyChanged
{
    internal HashSet<Guid> DownloadSources { get; } = [];
    /// <summary>The page address where an MP4 (H.264/AAC) video failed to play; Corion offers another browser there.</summary>
    internal string? UnsupportedMediaAddress { get; set; }
    internal BrowserTab(ChromiumWebBrowser browser, TabSession session)
    {
        Browser = browser;
        Session = session;
        Container.Child = browser;
        NativeBrowserClosures.Add(BrowserClosed.Task);
    }
    public ChromiumWebBrowser Browser { get; private set; }
    internal TabSession Session { get; }
    public bool IsPrivate => Session.IsPrivate;
    public Border Container { get; } = new()
    {
        Background = new SolidColorBrush(Color.FromRgb(16, 16, 16)),
        Visibility = Visibility.Collapsed,
        ClipToBounds = true
    };
    /// <summary>Container background kept aside while the tab is not shown (see SetTabPresented).</summary>
    internal Brush? ParkedBackground { get; set; }
    internal string? PendingAddress { get; set; }
    internal string? FailedAddress { get; set; }
    internal string? ErrorDocumentId { get; set; }
    internal ReaderArticle? ReaderArticle { get; set; }
    internal string? ReaderToken { get; set; }
    internal bool ReaderExtractionPending { get; set; }
    internal long ReaderRequestEpoch { get; set; }
    internal int ZoomPercent { get; set; } = 100;
    internal string? PrivateZoomSite { get; set; }
    private TabGroup? group;
    internal TabGroup? Group { get => group; set => Set(ref group, value); }
    public Brush GroupAccent => group?.Accent ?? Brushes.Transparent;
    internal EventHandler? AddressChangedHandler { get; set; }
    internal EventHandler? TitleChangedHandler { get; set; }
    internal Action? DetachBrowserEvents { get; set; }
    internal bool BrowserClosing { get; set; }
    internal string? ExtensionManagerDocumentId { get; set; }
    internal TaskCompletionSource BrowserClosed { get; private set; } = NewCompletion();
    internal List<Task> NativeBrowserClosures { get; } = [];
    internal Task AllBrowsersClosed => Task.WhenAll(NativeBrowserClosures);
    internal DateTime LastActivatedUtc { get; set; } = DateTime.UtcNow;
    /// <summary>Last measured page memory (JS heap) in bytes; memory only, never saved.</summary>
    internal long? JsHeapBytes { get => jsHeapBytes; set => Set(ref jsHeapBytes, value); }
    private long? jsHeapBytes;
    public string MemoryLabel => IsDormant ? "Asleep, using no memory" :
        jsHeapBytes is long bytes ? $"Page memory {Math.Max(1, (bytes + 524288) / 1048576)} MB" : string.Empty;
    public string SoundLabel => IsMuted ? "Muted" : IsAudioPlaying && !IsDormant ? "Playing sound" : string.Empty;
    private int waking;
    /// <summary>Counts up each time the tab wakes; the tab header plays its spark on every change.</summary>
    public int WakeCount { get => waking; internal set => Set(ref waking, value); }
    // Monotonic even when two activations share a clock tick or UTC changes.
    internal long ActivationEpoch { get; set; }
    internal double ScrollX { get; set; }
    internal double ScrollY { get; set; }
    internal bool RestoreScroll { get; set; }
    // Native CEF readiness; optional observers must never gate navigation.
    internal bool InitializationComplete { get; set; }
    internal BravePageFilter? PageFilter { get; set; }
    internal TabActivityGuard? Activity { get; set; }
    internal string? SettingsDocumentId { get; set; }
    internal string? HistoryUnlockedDocumentId { get; set; }
    internal long HistoryLockGeneration { get; set; }
    internal bool IsHistorySection { get; set; }
    internal long HistorySectionEpoch { get; set; }
    internal long HistoryAccessRevision { get; set; }
    internal string? LoginUsername { get; set; }
    internal string? LoginUsernameOrigin { get; set; }
    internal DateTime LoginUsernameAt { get; set; }
    internal DateTime LastLoginOffer { get; set; }
    private string address = string.Empty;
    internal string Address { get => address; set => Set(ref address, value); }
    internal string? HistorySuppressedAddress { get; set; }
    internal string? TaskbarDocumentAddress { get; set; }
    private string title = "New tab";
    public string Title { get => title; internal set => Set(ref title, value); }
    private string? nickname;
    public string? Nickname { get => nickname; internal set => Set(ref nickname, value); }
    public string DisplayTitle => Nickname ?? Title;
    private ImageSource favicon = FaviconService.CorionIcon;
    private ImageSource? previewImage;
    private Brush? tabArtwork;
    public Brush? TabArtwork { get => tabArtwork; internal set => Set(ref tabArtwork,value); }
    internal long PreviewEpoch { get; set; }
    public ImageSource? PreviewImage { get => previewImage; internal set => Set(ref previewImage, value); }
    public string PreviewSite => Uri.TryCreate(Address, UriKind.Absolute, out var uri)
        ? uri.IsFile ? FaviconService.IsInternalAddress(Address) ? "Corion" : "Local file"
            : string.IsNullOrEmpty(uri.Host) ? uri.Scheme : uri.IdnHost
        : "New tab";
    public string PreviewHint => IsPrivate ? "Private tab — thumbnails are hidden"
        : IsBurning ? "Purging this tab…" : IsDormant ? "Sleeping tab"
        : IsLoading ? "Loading page…" : "Page preview unavailable";
    public ImageSource Favicon { get => favicon; internal set => Set(ref favicon, value); }
    private bool selected, multiSelected, pinned, vertical, keepAwake, muted, dormant, burning, transferring, audioPlaying;
    private bool loading;
    public bool IsLoading { get => loading; internal set => Set(ref loading, value); }
    private string? burnError;
    public bool IsSelected { get => selected; internal set => Set(ref selected, value); }
    public bool IsMultiSelected { get => multiSelected; internal set => Set(ref multiSelected, value); }
    public bool IsPinned { get => pinned; internal set => Set(ref pinned, value); }
    public bool IsVertical { get => vertical; internal set => Set(ref vertical, value); }
    public bool KeepAwake { get => keepAwake; internal set => Set(ref keepAwake, value); }
    internal bool IsFloatingMedia { get; set; }
    public bool IsMuted { get => muted; internal set => Set(ref muted, value); }
    public bool IsAudioPlaying { get => audioPlaying; internal set => Set(ref audioPlaying, value); }
    public bool IsDormant { get => dormant; internal set => Set(ref dormant, value); }
    public bool IsBurning { get => burning; internal set => Set(ref burning, value); }
    public bool IsTransferring { get => transferring; internal set => Set(ref transferring, value); }
    public string? BurnError { get => burnError; internal set => Set(ref burnError, value); }
    public string HoverDetails
    {
        get
        {
            var domain = Uri.TryCreate(Address, UriKind.Absolute, out var uri)
                ? uri.IsFile ? FaviconService.IsInternalAddress(Address) ? "Corion" : "Local file" :
                    string.IsNullOrEmpty(uri.Host) ? uri.Scheme : uri.IdnHost
                : "New tab";
            var state = new List<string>();
            if (IsAudioPlaying && !IsDormant) state.Add("Audio playing");
            if (IsMuted) state.Add("Muted");
            if (IsDormant) state.Add("Sleeping");
            if (IsPrivate) state.Add("Private tab");
            return (Nickname is null ? Title : Nickname + "\n" + Title) + "\n" + domain +
                (state.Count == 0 ? string.Empty : "\n" + string.Join(" · ", state));
        }
    }
    internal void ReplaceBrowser(ChromiumWebBrowser browser)
    {
        Browser = browser;
        InitializationComplete = false;
        BrowserClosing = false;
        BrowserClosed = NewCompletion();
        NativeBrowserClosures.RemoveAll(task => task.IsCompletedSuccessfully);
        NativeBrowserClosures.Add(BrowserClosed.Task);
        Container.Child = browser;
        OnChanged(nameof(Browser));
    }
    private static TaskCompletionSource NewCompletion() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        OnChanged(name);
    }
    private void OnChanged(string? name)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        if (name == nameof(Group)) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(GroupAccent)));
        if (name is nameof(Title) or nameof(Nickname))
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DisplayTitle)));
        if (name is nameof(Title) or nameof(Nickname) or nameof(Address) or nameof(IsMuted) or nameof(IsAudioPlaying) or nameof(IsDormant))
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HoverDetails)));
        if (name == nameof(Address))
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PreviewSite)));
        if (name is nameof(JsHeapBytes) or nameof(IsDormant)) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(MemoryLabel)));
        if (name is nameof(IsMuted) or nameof(IsAudioPlaying) or nameof(IsDormant)) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SoundLabel)));
        if (name is nameof(IsBurning) or nameof(IsDormant) or nameof(IsLoading))
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PreviewHint)));
    }
    public event PropertyChangedEventHandler? PropertyChanged;
}
