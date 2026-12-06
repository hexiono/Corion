using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using CefSharp;
using CefSharp.Handler;

namespace Corion.Shell;

public partial class MainWindow
{
    private readonly SearchHistoryStore searchHistory;
    private volatile bool addressEditing;
    private bool updatingAddressText;
    private bool addressMouseGestureActive;
    private DispatcherOperation? addressSuggestionsRefresh;
    private DispatcherOperation? historySettingsRefresh;
    private int searchHistoryRevision;
    private int suggestedHistoryRevision = -1;
    private string? suggestedFilter;
    private IReadOnlyList<AddressSuggestion> suggestedEntries = [];
    private string? suggestedSearchEndpoint;
    private string? searchHistoryError;
    private readonly SearchSuggestionService searchSuggestions = new();
    private CancellationTokenSource? completionRequest;
    private string? completionInput, completionEndpoint;
    private IReadOnlyList<SearchCompletion> onlineCompletions = [];
    private bool OnlineSearchSuggestionsEnabled => settings.LoadError is null && settings.Current.SearchSuggestionsEnabled;

    private void InitializeAddressBar()
    {
        searchHistory.Changed += SearchHistoryChanged;
        services.Favicons.Changed += SuggestionIconsChanged;
        AddressSuggestionsPopup.Closed += ToolbarPopupClosed;
        AddressSuggestionsPopup.Closed += AddressSuggestionsClosed;
        AddressSuggestionsPopup.Opened += ToolbarPopupOpened;
    }

    private void SuggestionIconsChanged() => QueueUi(() =>
    {
        if (closed) return;
        suggestedHistoryRevision = -1;
        if (AddressSuggestionsPopup.IsOpen) QueueAddressSuggestionsRefresh();
        RefreshBookmarksBar();
    });

    private void SearchHistoryChanged()
    {
        if (closed) return;
        searchHistoryRevision++;
        // Updating the store should refresh visible history, while respecting
        // an explicit Escape/outside dismissal until the next editing action.
        if (AddressSuggestionsPopup.IsOpen || addressSuggestionsRefresh is { Status: DispatcherOperationStatus.Pending })
            QueueAddressSuggestionsRefresh();
        if (historySettingsRefresh is { Status: DispatcherOperationStatus.Pending }) return;
        historySettingsRefresh = Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            historySettingsRefresh = null;
            if (closed) return;
            foreach (var tab in tabs.ToArray())
                if (tab.IsHistorySection && tab.SettingsDocumentId is not null)
                    SendSettingsSnapshot(tab, includeHistory: true);
        }));
    }

    /// <summary>The corion:// name of a built-in page, or null for any other address.</summary>
    private string? InternalPageName(string address) =>
        IsResearchPage(address) ? "corion://research" :
        IsSettingsPage(address) ? "corion://settings" :
        IsReaderPage(address) ? "corion://reader" :
        IsHuntingPage(address) ? "corion://hunting" :
        SameLocalPage(address, EnginesPageAddress) ? "corion://engines" :
        SameLocalPage(address, FactCheckPageAddress) ? "corion://factcheck" :
        ExtensionSupport.IsManagerPage(address) ? "corion://extensions" : null;

    private void UpdateAddressText(bool force = false)
    {
        var label = "Search with " + NavigationRouter.SearchProviderName(settings.Current.SearchEndpoint) + " or enter address";
        AddressPlaceholder.Text = label;
        System.Windows.Automation.AutomationProperties.SetName(AddressBar, label);
        if (addressEditing && !force) return;
        var address = activeTab?.Address ?? string.Empty;
        var text = IsErrorPage(address) ? activeTab?.FailedAddress ?? "Page unavailable" :
            IsBootstrapAddress(address) || IsStartPage(address) ? string.Empty :
            InternalPageName(address) ?? address;
        // Minimal URL: just the site name until the address bar is clicked (then the full address comes back).
        addressFullText = text; addressShowsMinimal = false;
        if (settings.Current.MinimalUrl && !AddressBar.IsKeyboardFocusWithin) { var shortText = MinimalAddress(text); addressShowsMinimal = shortText != text; text = shortText; }
        updatingAddressText = true;
        try { AddressBar.Text = text; }
        finally { updatingAddressText = false; }
    }

    private void TakeAddressFocus(bool selectAll)
    {
        keyboardFocusTarget = null;
        if (activeToolbarPopup != AddressSuggestionsPopup) CloseAllPopups();
        // Install the navigation focus guard before returning native focus;
        // CEF can report focus while WPF is restoring its logical focus.
        addressEditing = true;
        // CEF owns a child HWND. Return Win32 focus as well as WPF's logical
        // focus, even if the TextBox still reports IsKeyboardFocusWithin.
        if (HwndSource.FromVisual(AddressBar) is HwndSource source) SetNativeFocus(source.Handle);
        AddressBar.Focus();
        Keyboard.Focus(AddressBar);
        if (selectAll) AddressBar.SelectAll();
        QueueAddressSuggestionsRefresh();
    }

    private void AddressBarFocused(object sender, KeyboardFocusChangedEventArgs e)
    {
        addressEditing = true;
        QueueAddressSuggestionsRefresh();
    }

    private void AddressBarUnfocused(object sender, KeyboardFocusChangedEventArgs e)
    {
        addressEditing = false;
        addressMouseGestureActive = false;
        CloseAddressSuggestions();
        UpdateAddressNoteChip();
    }

    // UiOptions.NoteChip: "!yt cats" shows a YouTube chip at the left of the address text while typing.
    private void UpdateAddressNoteChip()
    {
        if (UiOptions.NoteChip && addressEditing && SearchNotes.TryMatch(AddressBar.Text, out var note, out _))
        {
            AddressNoteName.Text = note.Name;
            AddressNoteIcon.Source = SuggestionIcons.ForQuery(note.Home, services.Favicons);
            AddressNoteChip.Visibility = Visibility.Visible;
            AddressNoteChip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            AddressBar.Margin = new Thickness(AddressNoteChip.DesiredSize.Width + 6, 0, 0, 0);
        }
        else if (AddressNoteChip.Visibility == Visibility.Visible)
        {
            AddressNoteChip.Visibility = Visibility.Collapsed;
            AddressBar.Margin = new Thickness(0);
        }
    }

    private void AddressBarTextChanged(object sender, TextChangedEventArgs e)
    {
        UpdateAddressNoteChip();
        if (updatingAddressText || !addressEditing) return;
        AddressSuggestions.SelectedIndex = -1;
        QueueAddressSuggestionsRefresh();
    }

    private bool HasNativeAddressFocus => AddressBar.IsKeyboardFocusWithin &&
        HwndSource.FromVisual(AddressBar) is HwndSource source && GetNativeFocus() == source.Handle;

    private void QueueAddressSuggestionsRefresh()
    {
        if (closed || !addressEditing || addressMouseGestureActive ||
            addressSuggestionsRefresh is { Status: DispatcherOperationStatus.Pending }) return;
        // Use the latest text/selection once focus and this input dispatch have
        // settled, coalescing GotFocus, SelectAll and TextChanged work.
        addressSuggestionsRefresh = Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            addressSuggestionsRefresh = null;
            if (!closed) RefreshAddressSuggestions();
        }));
    }

    private void RefreshAddressSuggestions()
    {
        if (AddressSuggestionsPopup is null || closed) return;
        if (!addressEditing || !HasNativeAddressFocus || !IsActive || activeTab is null ||
            activeTab.IsBurning || clearingBrowsingData)
        { CloseAddressSuggestions(); return; }
        // Defer only this address-field gesture. A pressed mouse button in
        // another window must not suppress keyboard-opened history here.
        if (addressMouseGestureActive) return;
        var filter = AddressBar.SelectionLength > 0 && AddressBar.SelectionLength == AddressBar.Text.Length
            ? string.Empty : AddressBar.Text.Trim();
        var filterChanged = !string.Equals(suggestedFilter, filter, StringComparison.OrdinalIgnoreCase);
        var endpoint = settings.Current.SearchEndpoint;
        var contextChanged = filterChanged || suggestedSearchEndpoint != endpoint;
        if (activeTab.IsPrivate)
        {
            suggestedEntries = [];
            suggestedHistoryRevision = -1;
            suggestedFilter = filter;
            suggestedSearchEndpoint = endpoint;
            CancelSearchCompletions();
        }
        else if (contextChanged || suggestedHistoryRevision != searchHistoryRevision)
        {
            suggestedEntries = searchHistory.Suggest(filter).Select(entry =>
                AddressSuggestion.Create(entry, filter, endpoint, SuggestionIcons.ForQuery(entry.Query, services.Favicons))).ToArray();
            suggestedFilter = filter;
            suggestedSearchEndpoint = endpoint;
            suggestedHistoryRevision = searchHistoryRevision;
        }
        var results = BuildAddressSuggestionRows(filter, endpoint);
        if (results.Count == 0) { CloseAddressSuggestions(); return; }
        var alreadyOpen = AddressSuggestionsPopup.IsOpen;
        var selected = !contextChanged && alreadyOpen ? AddressSuggestions.SelectedItem as AddressSuggestion : null;
        // Late provider rows must not evict a choice the user already highlighted.
        // A removed history item, however, must disappear immediately.
        if (selected is not null && !results.Any(entry => entry.Id == selected.Id) &&
            (!activeTab.IsPrivate || selected.IsCalculator) &&
            (!selected.IsHistory || suggestedEntries.Any(entry => entry.Id == selected.Id)))
            results = results.Take(7).Append(selected).ToArray();
        if (!alreadyOpen) CloseAllPopups();
        var displayed = AddressSuggestions.ItemsSource as IReadOnlyList<AddressSuggestion>;
        if (displayed is null || !displayed.SequenceEqual(results))
        {
            AddressSuggestions.ItemsSource = results;
            AddressSuggestions.SelectedItem = results.FirstOrDefault(entry => entry.Id == selected?.Id);
        }
        if (contextChanged || !alreadyOpen) AddressSuggestions.SelectedIndex = -1;
        AddressSuggestionsHeading.Text = filter.Length == 0 ? "Recent searches" : "Suggestions";
        // With group headings on the rows the top heading would say the same thing twice.
        AddressSuggestionsHeading.Visibility = results.Any(row => row.GroupStart) ? Visibility.Collapsed : Visibility.Visible;
        if (!alreadyOpen)
        {
            activeToolbarPopup = AddressSuggestionsPopup;
            activeFlyoutAnchor = AddressSurface;
            AddressSuggestionsPopup.IsOpen = true;
            toolbarFlyoutOpen = true;
        }
        if (!activeTab.IsPrivate && !AddressCalculator.TryCalculate(filter, out _)) SynchronizeSearchCompletions(filter, endpoint);
        else CancelSearchCompletions();
    }

    private IReadOnlyList<AddressSuggestion> BuildAddressSuggestionRows(string filter, string endpoint)
    {
        if (filter.Length == 0) return suggestedEntries;
        var rows = new List<AddressSuggestion>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // 5.0 The new age: rows come in groups with a small heading each. Up to 10 rows (was 8)
        // because open tabs and bookmarks joined the list.
        void Add(AddressSuggestion entry, string group)
        {
            if (rows.Count < 10 && seen.Add(entry.IsCalculator ? entry.Id : entry.Query)) rows.Add(entry with { Group = group });
        }
        if (AddressCalculator.TryCalculate(filter, out var calculation))
            Add(AddressSuggestion.Calculation(filter, calculation, SuggestionIcons.ForQuery(filter, services.Favicons)), "Calculator");
        // A Corion !note ("!yt cats") gets the first row: it says which site the search goes to.
        if (SearchNotes.TryMatch(filter, out var note, out var noteQuery))
            Add(AddressSuggestion.Note(note, noteQuery, filter, SuggestionIcons.ForQuery(note.Home, services.Favicons)), "!notes");
        // Private tabs allow local calculations without exposing history/provider rows.
        if (activeTab?.IsPrivate == true)
        {
            if (rows.Count > 0) Add(AddressSuggestion.Search(filter, filter, endpoint, SuggestionIcons.ForQuery(filter, services.Favicons)), "Search");
            return Grouped(rows);
        }
        // Tabs already open: switch instead of loading the page twice.
        if (filter.Length >= 2)
            foreach (var tab in tabs.Where(tab => tab != activeTab && !tab.IsBurning && !tab.IsPrivate &&
                         (tab.DisplayTitle.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                          WithoutScheme(tab.Address).Contains(filter, StringComparison.OrdinalIgnoreCase)) &&
                         !FaviconService.IsInternalAddress(tab.Address)).Take(3).ToArray())
                Add(AddressSuggestion.OpenTab(tab, filter, tab.Favicon ?? SuggestionIcons.ForQuery(tab.Address, services.Favicons)), "Open tabs");
        if (filter.Length >= 2 && CanSearchProfileLibrary)
            foreach (var mark in services.Bookmarks.ToArray().Where(mark =>
                         (mark.Title?.Contains(filter, StringComparison.OrdinalIgnoreCase) ?? false) ||
                         WithoutScheme(mark.Address).Contains(filter, StringComparison.OrdinalIgnoreCase)).Take(3))
                Add(AddressSuggestion.Bookmark(mark, filter, SuggestionIcons.ForQuery(mark.Address, services.Favicons)), "Bookmarks");
        // A local website choice is visibly distinct from the explicit query
        // row, and takes the first keyboard position for matching site names.
        foreach (var site in WebsiteSuggestions.Match(filter))
            Add(AddressSuggestion.Website(site, filter, SuggestionIcons.ForQuery(site.Address, services.Favicons)), "Websites");
        // Pages visited before, from Corion's own visit list (cleared with browsing data).
        foreach (var visit in services.Taskbar.MatchVisits(filter, 3))
            Add(AddressSuggestion.Visited(visit.Url, visit.Title, filter, SuggestionIcons.ForQuery(visit.Url, services.Favicons)), "Visited");
        if (ResolveNavigation(filter) is not null)
            Add(AddressSuggestion.Search(filter, filter, endpoint, SuggestionIcons.ForQuery(filter, services.Favicons)), "Search");
        var completions = OnlineSearchSuggestionsEnabled && completionInput == filter && completionEndpoint == endpoint
            ? onlineCompletions : [];
        foreach (var completion in completions.Take(4))
            Add(AddressSuggestion.Search(completion.Query, filter, endpoint,
                SuggestionIcons.ForQuery(completion.Query, services.Favicons), completion.Description, forceSearch: true), "Search");
        // With few or no online rows (suggestions off, offline, custom provider), let matching history fill the list.
        foreach (var entry in suggestedEntries.Take(completions.Count >= 4 ? 2 : 6)) Add(entry, "Recent searches");
        foreach (var completion in completions.Skip(4))
            Add(AddressSuggestion.Search(completion.Query, filter, endpoint,
                SuggestionIcons.ForQuery(completion.Query, services.Favicons), completion.Description, forceSearch: true), "Search");
        return Grouped(rows);
    }

    // "ht" or "https" must not match every open tab and bookmark.
    private static string WithoutScheme(string address) =>
        address.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? address[8..] :
        address.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ? address[7..] : address;

    /// <summary>Keeps each group together (in the order its first row came) and marks group starts.</summary>
    private static IReadOnlyList<AddressSuggestion> Grouped(List<AddressSuggestion> rows)
    {
        var order = rows.Select(row => row.Group).Distinct().ToList();
        var sorted = rows.Select((row, index) => (row, index)).OrderBy(item => order.IndexOf(item.row.Group)).ThenBy(item => item.index).Select(item => item.row).ToList();
        return sorted.Select((row, index) => row with { GroupStart = order.Count > 1 && (index == 0 || sorted[index - 1].Group != row.Group) }).ToArray();
    }

    private void SynchronizeSearchCompletions(string filter, string endpoint)
    {
        if (!OnlineSearchSuggestionsEnabled || !SearchSuggestionService.CanRequest(filter, endpoint))
        { CancelSearchCompletions(); return; }
        if (completionRequest is not null && completionInput == filter && completionEndpoint == endpoint) return;
        CancelSearchCompletions();
        completionInput = filter; completionEndpoint = endpoint;
        var request = completionRequest = new CancellationTokenSource();
        _ = FetchSearchCompletionsAsync(filter, endpoint, activeTab!, request);
    }

    private async Task FetchSearchCompletionsAsync(string filter, string endpoint, BrowserTab tab, CancellationTokenSource request)
    {
        var cancellation = request.Token;
        try
        {
            await Task.Delay(200, cancellation);
            var results = await searchSuggestions.GetAsync(filter, endpoint, cancellation);
            if (cancellation.IsCancellationRequested || !ReferenceEquals(completionRequest, request) || closed ||
                activeTab != tab || tab.IsPrivate || tab.IsBurning || clearingBrowsingData || !IsActive ||
                !addressEditing || !HasNativeAddressFocus || !AddressSuggestionsPopup.IsOpen ||
                !OnlineSearchSuggestionsEnabled || settings.Current.SearchEndpoint != endpoint) return;
            onlineCompletions = results;
            RefreshAddressSuggestions();
        }
        catch (OperationCanceledException) { }
    }

    private void CancelSearchCompletions(bool clearCache = false)
    {
        var request = completionRequest;
        completionRequest = null;
        completionInput = completionEndpoint = null;
        onlineCompletions = [];
        request?.Cancel();
        request?.Dispose();
        if (clearCache) searchSuggestions.Clear();
    }

    private void CompleteAddressClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || IsAddressAction(e.OriginalSource as DependencyObject)) return;
        FinishAddressMouseGesture();
    }

    private void FinishAddressMouseGesture()
    {
        if (!addressMouseGestureActive) return;
        addressMouseGestureActive = false;
        if (addressEditing && HasNativeAddressFocus) QueueAddressSuggestionsRefresh();
    }

    private void CancelAddressSuggestionsRefresh()
    {
        addressSuggestionsRefresh?.Abort();
        addressSuggestionsRefresh = null;
    }

    private void AddressSuggestionsClosed(object? sender, EventArgs e)
    {
        CancelSearchCompletions();
        CancelAddressSuggestionsRefresh();
        AddressSuggestions.ItemsSource = null;
    }

    private void CloseAddressSuggestions()
    {
        CancelSearchCompletions();
        if (AddressSuggestionsPopup is null) return;
        CancelAddressSuggestionsRefresh();
        AddressSuggestionsPopup.IsOpen = false;
        AddressSuggestions.ItemsSource = null;
    }

    private bool HandleAddressSuggestionKey(KeyEventArgs e)
    {
        // Esc puts the page's address back after typing, like other browsers (QA COR-019).
        if (e.Key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None)
        {
            CancelAddressSuggestionsRefresh();
            CloseAddressSuggestions();
            UpdateAddressText(force: true);
            AddressBar.SelectAll();
            e.Handled = true;
            return true;
        }
        if (e.Key == Key.Enter)
        {
            // Do not submit a suggestion selected for the previous text when
            // Enter follows TextChanged before its deferred refresh runs.
            if (addressSuggestionsRefresh is { Status: DispatcherOperationStatus.Pending })
            {
                CancelAddressSuggestionsRefresh();
                RefreshAddressSuggestions();
            }
            if (AddressSuggestionsPopup.IsOpen && AddressSuggestions.SelectedItem is AddressSuggestion selection)
            {
                PickSuggestion(selection);
                e.Handled = true;
                return true;
            }
            return false;
        }
        if (Keyboard.Modifiers != ModifierKeys.None || e.Key is not (Key.Down or Key.Up)) return false;
        // A navigation key can arrive before the coalesced text refresh.
        CancelAddressSuggestionsRefresh();
        RefreshAddressSuggestions();
        if (!AddressSuggestionsPopup.IsOpen || AddressSuggestions.Items.Count == 0) return false;
        var count = AddressSuggestions.Items.Count;
        var index = AddressSuggestions.SelectedIndex;
        AddressSuggestions.SelectedIndex = e.Key == Key.Down ? (index + 1) % count :
            index <= 0 ? count - 1 : index - 1;
        AddressSuggestions.ScrollIntoView(AddressSuggestions.SelectedItem);
        e.Handled = true;
        return true;
    }

    private void SubmitAddressText(string text, AddressSuggestion? suggestion = null)
    {
        if(!GuardModsIntent(()=>SubmitAddressText(text, suggestion)))return;
        if (activeTab is not { } tab || clearingBrowsingData || tab.IsBurning || tab.BurnError is not null) return;
        var target = suggestion is null ? ResolveNavigation(text) : suggestion.ResolveDestination(settings.Current.SearchEndpoint);
        if (target is null) return;
        addressEditing = false;
        CloseAllPopups();
        RememberSubmittedSearch(tab, suggestion?.DestinationAddress ?? text, forceSearch: suggestion?.ForceSearch == true);
        Navigate(tab, target);
        UpdateAddressText(force: true);
        tab.Browser.Focus();
    }

    private void RememberSubmittedSearch(BrowserTab tab, string text, bool forceSearch = false)
    {
        if (tab.Browser is TabWebBrowser intentView)
        {
            var intent = trailNavigation.GetValue(intentView, static _ => new TrailNavigationState());
            lock (intent.Gate) intent.IntentSearch = null;
        }
        if (!forceSearch && !NavigationRouter.IsSearch(text, settings.Current.SearchEndpoint)) return;
        try
        {
            searchHistoryError = null;
            var savedSearch = searchHistory.Record(text, tab.Session.SessionId, tab.IsPrivate);
            if (savedSearch is not null && tab.Browser is TabWebBrowser view)
            {
                var intent = trailNavigation.GetValue(view, static _ => new TrailNavigationState());
                lock (intent.Gate) intent.IntentSearch = savedSearch.Id;
            }
        }
        catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException or
            System.Text.Json.JsonException or System.IO.InvalidDataException or ArgumentException)
        {
            searchHistoryError = "Search history could not be saved. " + error.Message;
            System.Diagnostics.Trace.TraceWarning("Search history could not be saved: {0}", error);
        }
    }

    private void OpenRecentSearch(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: AddressSuggestion entry }) PickSuggestion(entry);
    }

    private void PickSuggestion(AddressSuggestion entry)
    {
        if (entry.IsCalculator) CopyCalculation(entry);
        else if (entry.Tab is { } open && tabs.Contains(open) && !open.IsBurning)
        {
            addressEditing = false;
            CloseAllPopups();
            UpdateAddressText(force: true);
            SelectTab(open);
        }
        else SubmitAddressText(entry.Query, entry);
    }

    private void CopyCalculationResult(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is FrameworkElement { DataContext: AddressSuggestion { IsCalculator: true } entry }) CopyCalculation(entry);
    }

    private void CopyCalculation(AddressSuggestion entry)
    {
        if (entry.CopyValue is null) return;
        if (CopyBrowserToolText(entry.CopyValue)) AddressSuggestionsHeading.Text = "Result copied";
    }

    private void RemoveRecentSearch(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: AddressSuggestion { IsHistory: true } entry }) return;
        e.Handled = true;
        try { searchHistory.Remove(entry.Id); }
        catch (Exception error)
        { CorionMessageBox.Show("This search could not be removed. " + error.Message, "Corion", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private void OpenSearchHistory(object sender, RoutedEventArgs e) => OpenSettingsTab("history");

    private static bool IsAddressAction(DependencyObject? target)
    {
        while (target is not null)
        {
            // Embedded controls such as Shield own their click; focusing the
            // address TextBox here would consume the button's mouse gesture.
            if (target is System.Windows.Controls.Primitives.ButtonBase) return true;
            target = target is Visual ? VisualTreeHelper.GetParent(target) : LogicalTreeHelper.GetParent(target);
        }
        return false;
    }

    [DllImport("user32.dll", EntryPoint = "SetFocus")]
    private static extern nint SetNativeFocus(nint window);

    [DllImport("user32.dll", EntryPoint = "GetFocus")]
    private static extern nint GetNativeFocus();

    private sealed class AddressFocusHandler(MainWindow window) : FocusHandler
    {
        protected override bool OnSetFocus(IWebBrowser browserControl, IBrowser browser, CefFocusSource source) =>
            !browser.IsPopup && source == CefFocusSource.FocusSourceNavigation && (window.addressEditing || window.findOpen || window.toolbarFlyoutOpen);

        // Tab past the last link (or Shift+Tab before the first) hands focus back to
        // Corion. Without this, keyboard users were stuck inside the page (QA COR-010).
        protected override void OnTakeFocus(IWebBrowser browserControl, IBrowser browser, bool next)
        {
            if (!browser.IsPopup) TakeFocus(browserControl, next);
        }

        private void TakeFocus(IWebBrowser browserControl, bool next) => window.QueueUi(() =>
        {
            if (window.activeTab?.Browser != browserControl) return;
            if (next) window.FocusAddressBar();
            else window.FocusToolbar();
        });

        protected override void OnGotFocus(IWebBrowser browserControl, IBrowser browser) => window.QueueUi(() =>
        {
            var focusedTab = window.tabs.FirstOrDefault(candidate => candidate.Browser == browserControl &&
                IsTabPresented(candidate) && window.IsCurrentBrowser(candidate, candidate.Browser));
            if (focusedTab is not null && focusedTab != window.activeTab && window.IsSplitTab(focusedTab)) window.SelectTab(focusedTab);
            if (window.activeTab is not { } tab || tab.Browser != browserControl || !window.IsCurrentBrowser(tab, tab.Browser)) return;
            if (HwndSource.FromVisual(window.AddressBar) is HwndSource source && GetNativeFocus() == source.Handle) return;
            window.addressEditing = false;
            window.addressMouseGestureActive = false;
            window.CloseAddressSuggestions();
        });
    }
}
