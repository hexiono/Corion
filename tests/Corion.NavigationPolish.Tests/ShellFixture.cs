using System.Runtime.CompilerServices;
using System.ComponentModel;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using CefSharp.Wpf.HwndHost;

namespace Corion.Shell
{
    // Only the external browser, storage and transport boundaries are doubled.
    // Row construction and submission are the actual production partials.
    public partial class MainWindow : FrameworkElement
    {
        private readonly ObservableCollection<BrowserTab> tabs = [];
        private BrowserTab? activeTab = null;
        private readonly FixtureSettings settings = new();
        private readonly FixtureServices services = new();
        private readonly ConditionalWeakTable<TabWebBrowser, TrailNavigationState> trailNavigation = new();
        private readonly TextBox AddressBar = new();
        private readonly TextBlock AddressPlaceholder = new(), AddressSuggestionsHeading = new();
        private readonly ListBox AddressSuggestions = new();
        private readonly Popup AddressSuggestionsPopup = new();
        private readonly Border AddressSurface = new();
        private readonly ItemsControl TabHeaders = new(), VerticalTabHeaders = new();
        private readonly Popup TabSearchPopup = new();
        private readonly TextBox TabSearchQuery = new();
        private readonly ListBox TabSearchResults = new();
        private readonly Button TabSearchButton = new();
        private readonly TextBlock TabSearchCount = new(), TabSearchEmpty = new();
        private Popup? activeToolbarPopup = null;
        private FrameworkElement? activeFlyoutAnchor = null;
        private bool closed = false, clearingBrowsingData = false, toolbarFlyoutOpen = false, findOpen = false;
        private bool isFullscreen = false;
        // Production combines ShellMotion with the saved reduce-motion setting (MainWindow.Finishing.cs).
        internal bool MotionEnabled => ShellMotion.Enabled;
        private bool HasOpenToolbarFlyout => false;
        private string Title { get; set; } = string.Empty;
        public bool IsActive { get; } = true;
        internal string? LastNavigation { get; private set; }
        internal List<string> SavedSearches { get; } = [];

        internal MainWindow() { searchHistory = new SearchHistoryStore(SavedSearches); }
        private BrowserTab SetTab(bool isPrivate = false)
        {
            activeTab = new BrowserTab { IsPrivate = isPrivate };
            tabs.Clear(); tabs.Add(activeTab);
            return activeTab;
        }
        internal IReadOnlyList<AddressSuggestion> AddressRows(string query, SearchCompletion? completion = null, bool isPrivate = false)
        {
            SetTab(isPrivate);
            completionInput = query; completionEndpoint = settings.Current.SearchEndpoint;
            onlineCompletions = completion is null ? [] : [completion];
            return BuildAddressSuggestionRows(query, settings.Current.SearchEndpoint);
        }
        internal void ClickAddress(AddressSuggestion row) =>
            OpenRecentSearch(new Border { DataContext = row }, new RoutedEventArgs());
        internal string? PendingSearchIntent
        {
            get => trailNavigation.GetValue((TabWebBrowser)activeTab!.Browser, static _ => new TrailNavigationState()).IntentSearch;
            set => trailNavigation.GetValue((TabWebBrowser)activeTab!.Browser, static _ => new TrailNavigationState()).IntentSearch = value;
        }
        internal bool EnterAddress(AddressSuggestion row)
        {
            AddressSuggestions.ItemsSource = new[] { row }; AddressSuggestions.SelectedItem = row;
            AddressSuggestionsPopup.IsOpen = true;
            using var source = new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters("Corion navigation fixture")
            { Width = 1, Height = 1, WindowStyle = 0 });
            return HandleAddressSuggestionKey(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
                source, Environment.TickCount, System.Windows.Input.Key.Enter) { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent });
        }

        internal (string Id, string Kind, string Text)[] HomeRows(string query, SearchCompletion? completion = null)
        {
            var tab = SetTab();
            HandleHomepageSuggestionMessage(tab, tab.Browser, "corion.home.suggestions.request", HomeMessage(query));
            var request = homepageSuggestionRequests[tab];
            if (completion is not null) request.Rows = BuildHomepageSuggestionRows(tab, request, [completion]);
            return request.Rows.Select(row => (row.Id, row.Kind, row.Text)).ToArray();
        }
        internal void SubmitHome(string selectedId, string requestId = "fixture")
        {
            var tab = activeTab!; var request = homepageSuggestionRequests[tab];
            var message = HomeMessage(request.Query); message["selectedId"] = selectedId; message["requestId"] = requestId;
            HandleHomepageSuggestionMessage(tab, tab.Browser, "corion.home.suggestions.submit", message);
        }
        private static Dictionary<string, object> HomeMessage(string query) => new()
        { ["documentId"] = "document", ["requestId"] = "fixture", ["query"] = query };
        private bool GuardModsIntent(Action _) => true;
        private string? ResolveNavigation(string text) => NavigationRouter.Resolve(text, settings.Current.SearchEndpoint);
        private void Navigate(BrowserTab _, string address) => LastNavigation = address;
        private static bool IsErrorPage(string _) => false;
        private static bool IsBootstrapAddress(string _) => false;
        private static bool IsStartPage(string _) => false;
        private static bool IsPrivateStartPage(string _) => false;
        private static bool IsNormalStartPage(string _) => false;
        private static bool IsResearchPage(string _) => false;
        private static bool IsSettingsPage(string _) => false;
        private static bool IsReaderPage(string _) => false;
        private bool IsCurrentBrowser(BrowserTab tab, ChromiumWebBrowser browser) => tab.Browser == browser;
        private bool IsShortcutIconDocument(BrowserTab tab, ChromiumWebBrowser browser, string documentId) =>
            IsCurrentBrowser(tab, browser) && documentId == "document";
        private bool IsSplitTab(BrowserTab _) => false;
        private void SelectTab(BrowserTab tab) => activeTab = tab;
        private static string WindowTitle(BrowserTab tab) => tab.DisplayTitle;
        private void ChangeFullscreen(bool value) => isFullscreen = value;
        private void ToggleToolbarPopup(Popup popup, FrameworkElement button, Action prepare) { prepare(); popup.IsOpen = !popup.IsOpen; }
        private static ShellShortcut ResolveWpfShortcut(System.Windows.Input.KeyEventArgs _) => default;
        private static void HandleShellShortcut(ShellShortcut _) { }
        private static bool CopyBrowserToolText(string _) => true;
        private static string? EncodeShortcutIcon(ImageSource _) => null;
        private static void ExecuteDashboardScript(BrowserTab _, string script, string documentId) { }
        private static void OpenSettingsTab(string _) { }
        private static void SendSettingsSnapshot(BrowserTab _, bool includeHistory) { }
        private static void RefreshBookmarksBar() { }
        private void QueueUi(Action callback, DispatcherPriority priority = DispatcherPriority.Normal) => callback();
        private static void ToolbarPopupClosed(object? sender, EventArgs args) { }
        private static void ToolbarPopupOpened(object? sender, EventArgs args) { }
        private void CloseAllPopups() => CloseAddressSuggestions();
        internal void ReadFixtureState() => _ = (keyboardFocusTarget, activeToolbarPopup, activeFlyoutAnchor, toolbarFlyoutOpen, findOpen);
        internal object DescribeSearchResult(BrowserTab tab) => DescribeTab(tab, 1);
        internal ImageSource SearchIcon(BrowserTab tab) => TabSearchIcon(tab);
        internal FaviconService IconCache => services.Favicons;
    }
    internal sealed record SearchCompletion(string Query, string Description = "");
    internal sealed class SearchSuggestionService
    {
        internal static bool CanRequest(string query, string endpoint) => false;
        internal Task<IReadOnlyList<SearchCompletion>> GetAsync(string query, string endpoint, CancellationToken cancellation) =>
            Task.FromResult<IReadOnlyList<SearchCompletion>>([]);
        internal void Clear() { }
    }
    internal sealed record SearchHistoryEntry(string Id, string Query, DateTimeOffset SearchedAt, string SessionId);
    internal sealed class SearchHistoryStore(List<string> saved)
    {
        internal event Action? Changed { add { } remove { } }
        internal IReadOnlyList<SearchHistoryEntry> Suggest(string _) => [];
        internal SearchHistoryEntry? Record(string text, string session, bool isPrivate)
        {
            if (isPrivate) return null;
            saved.Add(text); return new("fixture", text, DateTimeOffset.UtcNow, session);
        }
        internal void Remove(string _) { }
    }
    internal sealed class FixtureSettings
    {
        internal object? LoadError => null;
        internal FixturePreferences Current { get; } = new();
    }
    internal sealed class FixturePreferences
    {
        internal string SearchEndpoint { get; set; } = NavigationRouter.DefaultSearchTemplate;
        internal bool SearchSuggestionsEnabled => true;
    }
    internal sealed class FixtureServices { internal FaviconService Favicons { get; } = new(); }
    internal sealed class FaviconService
    {
        internal event Action? Changed { add { } remove { } }
        internal ImageSource CachedIcon { get; set; } = FaviconService.GlobeIcon;
        internal (string Address, bool Private, string? Scope)? LastLookup { get; private set; }
        internal ImageSource GetCached(string address, bool isPrivate = false, string? privateScope = null)
        { LastLookup = (address, isPrivate, privateScope); return CachedIcon; }
        internal static ImageSource GlobeIcon { get; } = new DrawingImage();
        internal static ImageSource CorionIcon { get; } = new DrawingImage();
        internal static bool IsInternalAddress(string address) => address.StartsWith("corion:", StringComparison.Ordinal);
    }
    internal static class ExtensionSupport { internal static bool IsManagerPage(string _) => false; }
    internal sealed class TrailNavigationState
    { internal object Gate { get; } = new(); internal string? IntentSearch { get; set; } }
    public sealed class BrowserTab : INotifyPropertyChanged
    {
        public ChromiumWebBrowser Browser { get; } = new TabWebBrowser();
        internal FixtureSession Session { get; } = new();
        internal Border Container { get; } = new();
        public bool IsPrivate { get; init; }
        private bool selected, burning, transferring;
        public bool IsSelected { get => selected; set { selected = value; PropertyChanged?.Invoke(this, new(nameof(IsSelected))); } }
        public bool IsBurning { get => burning; set { burning = value; PropertyChanged?.Invoke(this, new(nameof(IsBurning))); } }
        public bool IsTransferring { get => transferring; set { transferring = value; PropertyChanged?.Invoke(this, new(nameof(IsTransferring))); } }
        public bool IsDormant => false;
        public bool IsPinned { get; init; }
        public bool IsVertical { get; init; }
        public bool IsLoading => false;
        public bool IsMultiSelected => false;
        public bool IsMuted => false;
        public string Title { get; init; } = "Course Notes";
        public bool BrowserClosing => false;
        public string DisplayTitle => Title;
        public ImageSource Favicon { get; set; } = FaviconService.GlobeIcon;
        public Brush GroupAccent => Brushes.Transparent;
        public Brush? TabArtwork => null;
        public event PropertyChangedEventHandler? PropertyChanged;
        internal bool IsHistorySection => false;
        public string? BurnError => null;
        internal string? SettingsDocumentId => null;
        internal string Address { get; set; } = "https://fixture.test/";
        internal string? FailedAddress => null;
    }
    internal sealed class FixtureSession { internal string SessionId => "fixture"; }
    internal sealed class TabWebBrowser : ChromiumWebBrowser
    {
        internal bool IsWorkspacePresented { get; private set; } = true;
        internal void SetWorkspacePresented(bool presented) => IsWorkspacePresented = presented;
    }
}
namespace CefSharp
{
    public interface IWebBrowser { }
    public interface IBrowser { }
    public enum CefFocusSource { FocusSourceNavigation }
}
namespace CefSharp.Wpf.HwndHost
{
    public class ChromiumWebBrowser : FrameworkElement, CefSharp.IWebBrowser { public bool IsBrowserInitialized => true; }
}
namespace CefSharp.Handler
{
    public class FocusHandler
    {
        protected virtual bool OnSetFocus(CefSharp.IWebBrowser browserControl, CefSharp.IBrowser browser, CefSharp.CefFocusSource source) => false;
        protected virtual void OnGotFocus(CefSharp.IWebBrowser browserControl, CefSharp.IBrowser browser) { }
    }
}
