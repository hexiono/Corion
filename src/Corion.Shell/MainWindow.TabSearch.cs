using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Corion.Shell;

public partial class MainWindow
{
    private BrowserTab? keyboardFocusTarget;
    private IInputElement? tabSearchReturnFocus;

    private void InitializeTabSearch()
    {
        tabs.CollectionChanged += TabSearchMembershipChanged;
        TabSearchPopup.Closed += ClearTabSearch;
    }

    private void TabSearchMembershipChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems is not null)
            foreach (BrowserTab tab in e.OldItems) tab.PropertyChanged -= TabSearchTabChanged;
        if (e.NewItems is not null)
            foreach (BrowserTab tab in e.NewItems) tab.PropertyChanged += TabSearchTabChanged;
        RefreshTabSearchResults();
    }

    private void TabSearchTabChanged(object? sender, PropertyChangedEventArgs e)
    {
        void Update()
        {
            if (sender == activeTab && e.PropertyName == nameof(BrowserTab.Title) && activeTab is not null)
                Title = WindowTitle(activeTab);
            RefreshTabSearchResults();
        }
        if (Dispatcher.CheckAccess()) Update();
        else QueueUi(Update);
    }

    private bool IsNavigableTab(BrowserTab tab) => tabs.Contains(tab) && !tab.IsBurning &&
        tab.BurnError is null && (!tab.BrowserClosing || tab.IsDormant);

    private void ToggleTabSearchClick(object sender, RoutedEventArgs e) => ToggleTabSearch();

    private void ToggleTabSearch()
    {
        if (closed || clearingBrowsingData) return;
        if (isFullscreen) ChangeFullscreen(false);
        keyboardFocusTarget = null;
        var previousFocus = Keyboard.FocusedElement;
        ToggleToolbarPopup(TabSearchPopup, TabSearchButton, () => TabSearchQuery.Clear());
        if (!TabSearchPopup.IsOpen) return;
        tabSearchReturnFocus = previousFocus;
        RefreshTabSearchResults();
        QueueUi(() =>
        {
            if (!TabSearchPopup.IsOpen) return;
            TabSearchQuery.Focus();
            Keyboard.Focus(TabSearchQuery);
        }, DispatcherPriority.Input);
    }

    private void TabSearchQueryChanged(object sender, TextChangedEventArgs e)
    {
        if (TabSearchPopup?.IsOpen != true) return;
        TabSearchResults.SelectedItem = null;
        RefreshTabSearchResults();
    }

    private void RefreshTabSearchResults()
    {
        if (closed || TabSearchPopup?.IsOpen != true) return;
        var selected = (TabSearchResults.SelectedItem as OpenTabResult)?.Tab;
        var eligible = tabs.Where(IsNavigableTab).ToArray();
        var results = eligible.Select((tab, index) => DescribeTab(tab, index + 1))
            .Select(result => new { Result = result, Score = TabSearch.Score(result.Title,
                result.DisplayAddress, result.State, TabSearchQuery.Text) })
            .Where(entry => entry.Score >= 0)
            .OrderByDescending(entry => entry.Score)
            .Select(entry => entry.Result).ToArray();
        TabSearchResults.ItemsSource = results;
        TabSearchResults.SelectedItem = results.FirstOrDefault(result => result.Tab == selected)
            ?? (string.IsNullOrWhiteSpace(TabSearchQuery.Text)
                ? results.FirstOrDefault(result => result.Tab == activeTab) : null)
            ?? results.FirstOrDefault();
        TabSearchCount.Text = results.Length == 1 ? "1 tab" : $"{results.Length} tabs";
        TabSearchEmpty.Visibility = results.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (TabSearchResults.SelectedItem is not null)
            TabSearchResults.ScrollIntoView(TabSearchResults.SelectedItem);
    }

    private OpenTabResult DescribeTab(BrowserTab tab, int number)
    {
        var address = IsStartPage(tab.Address) ? "corion://start" :
            IsSettingsPage(tab.Address) ? "corion://settings" :
            ExtensionSupport.IsManagerPage(tab.Address) ? "corion://extensions" : DescribeSearchAddress(tab.Address);
        var title = IsPrivateStartPage(tab.Address) ? "Private Tab" : IsNormalStartPage(tab.Address) ? "New tab" : IsSettingsPage(tab.Address) ? "Settings" :
            ExtensionSupport.IsManagerPage(tab.Address) ? "Extensions" :
            string.IsNullOrWhiteSpace(tab.DisplayTitle) ? address : tab.DisplayTitle;
        var states = new List<string>();
        if (tab == activeTab) states.Add("Active");
        if (tab.IsPrivate) states.Add("Private");
        if (tab.IsPinned) states.Add("Pinned");
        if (tab.IsDormant) states.Add("Sleeping");
        if (tab.IsMuted) states.Add("Muted");
        return new OpenTabResult(tab, number.ToString(CultureInfo.InvariantCulture), title,
            address, string.Join(" · ", states), TabSearchIcon(tab));
    }

    private ImageSource TabSearchIcon(BrowserTab tab)
    {
        // Opening the dropdown is entirely local. A private tab can only read
        // its own memory scope; it never borrows a normal-profile cache entry.
        if (FaviconService.IsInternalAddress(tab.Address)) return FaviconService.CorionIcon;
        if (!ReferenceEquals(tab.Favicon, FaviconService.GlobeIcon) &&
            !ReferenceEquals(tab.Favicon, FaviconService.CorionIcon)) return tab.Favicon;
        var cached = services.Favicons.GetCached(tab.Address, tab.IsPrivate, tab.Session.SessionId);
        return ReferenceEquals(cached, FaviconService.GlobeIcon)
            ? SuggestionIcons.BundledWebsiteIcon(tab.Address) ?? cached : cached;
    }

    private static string DescribeSearchAddress(string address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri)) return "New tab";
        if (uri.IsFile) return "Local file";
        if (uri.Scheme is "http" or "https")
            return uri.IsDefaultPort ? uri.IdnHost : $"{uri.IdnHost}:{uri.Port}";
        return uri.Scheme == "about" ? "New tab" : uri.Scheme + ":";
    }

    private void TabSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Handled) return;
        if (Keyboard.Modifiers == ModifierKeys.None && e.Key is Key.Up or Key.Down)
        {
            var index = TabNavigation.GetRelativeIndex(TabSearchResults.Items.Count,
                TabSearchResults.SelectedIndex, e.Key == Key.Down ? 1 : -1);
            TabSearchResults.SelectedIndex = index;
            if (index >= 0) TabSearchResults.ScrollIntoView(TabSearchResults.Items[index]);
            e.Handled = true;
            return;
        }
        if (Keyboard.Modifiers == ModifierKeys.None && e.Key == Key.Enter)
        {
            ActivateSelectedSearchTab();
            e.Handled = true;
            return;
        }
        var shortcut = ResolveWpfShortcut(e);
        if (shortcut.Action == ShellAction.None) return;
        e.Handled = true;
        if (!e.IsRepeat || shortcut.AllowsRepeat) HandleShellShortcut(shortcut);
    }

    private void ActivateSearchTabClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || e.OriginalSource is not DependencyObject source ||
            ItemsControl.ContainerFromElement(TabSearchResults, source) is not ListBoxItem item ||
            item.DataContext is not OpenTabResult result) return;
        ActivateSearchTab(result.Tab);
        e.Handled = true;
    }

    private void ActivateSelectedSearchTab()
    {
        if (TabSearchResults.SelectedItem is OpenTabResult result) ActivateSearchTab(result.Tab);
    }

    private void ActivateSearchTab(BrowserTab tab)
    {
        // Results are snapshots. The tab might have closed or begun burning
        // between the list update and this input dispatch.
        if (!IsNavigableTab(tab)) { RefreshTabSearchResults(); return; }
        SelectTab(tab);
        RequestSelectedPageFocus();
    }

    private void SwitchTabByKeyboard(int direction, int number = 0)
    {
        if (closed || clearingBrowsingData) return;
        var eligible = tabs.Where(IsNavigableTab).ToArray();
        var index = number == 0
            ? TabNavigation.GetRelativeIndex(eligible.Length, Array.IndexOf(eligible, activeTab), direction)
            : TabNavigation.GetNumberedIndex(eligible.Length, number);
        if (index < 0) return;
        SelectTab(eligible[index]);
        RequestSelectedPageFocus();
    }

    private void RequestSelectedPageFocus()
    {
        keyboardFocusTarget = activeTab;
        QueueUi(TryFocusRequestedTab, DispatcherPriority.Input);
    }

    private void TryFocusRequestedTab()
    {
        if (!IsActive) { keyboardFocusTarget = null; return; }
        if (keyboardFocusTarget is not { } tab || activeTab != tab || !IsNavigableTab(tab) ||
            HasOpenToolbarFlyout || findOpen ||
            !IsCurrentBrowser(tab, tab.Browser) || !IsTabPresented(tab) ||
            !tab.Browser.IsBrowserInitialized) return;
        keyboardFocusTarget = null;
        tab.Browser.Focus();
    }

    private void DismissTabSearchWithFocus()
    {
        var previousFocus = tabSearchReturnFocus;
        CloseAllPopups();
        if (previousFocus is UIElement { IsVisible: true, IsEnabled: true } element)
            element.Focus();
        else RequestSelectedPageFocus();
    }

    private void ClearTabSearch(object? sender, EventArgs e)
    {
        // Private titles, hostnames and query text are never written to disk.
        TabSearchResults.ItemsSource = null;
        TabSearchQuery.Clear();
        tabSearchReturnFocus = null;
    }

    private void DisposeTabSearch()
    {
        keyboardFocusTarget = null;
        tabs.CollectionChanged -= TabSearchMembershipChanged;
        foreach (var tab in tabs) tab.PropertyChanged -= TabSearchTabChanged;
        TabSearchPopup.Closed -= ClearTabSearch;
        ClearTabSearch(this, EventArgs.Empty);
    }

    private sealed record OpenTabResult(BrowserTab Tab, string Number, string Title,
        string DisplayAddress, string State, ImageSource Icon)
    {
        public string Detail => string.IsNullOrEmpty(State) ? DisplayAddress : DisplayAddress + " · " + State;
        public string AccessibleName => Title + ", " + Detail;
    }
}
