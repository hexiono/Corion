using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Automation;
using System.Windows.Input;
using CefSharp;
using CefSharp.Handler;
using CefSharp.Wpf.HwndHost;

namespace Corion.Shell;

public partial class MainWindow
{
    private Border? websitePanelSurface;
    private Grid? websitePanelView;
    private ComboBox? websitePanelChoices;
    private TextBox? websitePanelAddress;
    private BrowserTab? websitePanelTab;
    private readonly List<WebsitePanelEntry> websitePanelEntries = [];
    private bool websitePanelStoreReadable = true;
    private Button? websitePanelRemove;
    private bool markingWebsitePanel;
    private sealed record WebsitePanelEntry(string Title, string Address)
    { public override string ToString() => Title; }

    private void InitializeBrowserTools()
    {
        InitializeInspector();
        // UI preview round 5: side pages in Brave's style. Header with title and round close, a strip of round
        // site chips (saved pages, the current one ringed), a rounded address field with round actions, then the page.
        var layout = new Grid { Margin = new Thickness(0, 2, 0, 0) };
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition());
        var header = new DockPanel { Margin = new Thickness(14, 8, 8, 6) };
        var close = PanelIconButton("M6,6 L18,18 M18,6 L6,18", "Close side page", (_, _) => CloseWebsitePanel());
        DockPanel.SetDock(close, Dock.Right); header.Children.Add(close);
        var title = new TextBlock { Text = "Side pages", VerticalAlignment = VerticalAlignment.Center, FontSize = 13, FontWeight = FontWeights.SemiBold };
        title.SetResourceReference(TextBlock.ForegroundProperty, "ChromeText"); header.Children.Add(title);
        layout.Children.Add(header);
        // The combo box stays as the selection model (save/remove use it) but is not shown; the chips drive it.
        websitePanelChoices = new ComboBox { DisplayMemberPath = "Title", Style = BrowserToolsTheme.ComboStyle, Visibility = Visibility.Collapsed };
        websitePanelChoices.SelectionChanged += (_, _) =>
        {
            if (!markingWebsitePanel && websitePanelChoices.SelectedItem is WebsitePanelEntry entry) NavigateWebsitePanel(entry.Address);
            PaintWebsitePanelChips();
        };
        layout.Children.Add(websitePanelChoices);
        websitePanelChips = new WrapPanel { Margin = new Thickness(12, 0, 12, 8) };
        Grid.SetRow(websitePanelChips, 1); layout.Children.Add(websitePanelChips);
        var navigation = new DockPanel { Margin = new Thickness(12, 0, 10, 10) };
        var remove = PanelIconButton("M5,7 L19,7 M10,7 L10,5 L14,5 L14,7 M7,7 L8,19 L16,19 L17,7", "Remove this side page", (_, _) => RemoveWebsitePanel());
        var save = PanelIconButton("M12,5 L12,19 M5,12 L19,12", "Save as a side page", (_, _) => SaveWebsitePanel());
        websitePanelRemove = remove;
        foreach (var button in new[] { remove, save }) { DockPanel.SetDock(button, Dock.Right); navigation.Children.Add(button); }
        websitePanelAddress = new TextBox { MaxLength = 2048, Padding = new Thickness(2, 0, 4, 0), VerticalContentAlignment = VerticalAlignment.Center,
            BorderThickness = new Thickness(0), Background = System.Windows.Media.Brushes.Transparent, FontSize = 12.5, ToolTip = "Website address (HTTP or HTTPS)" };
        websitePanelAddress.SetResourceReference(Control.ForegroundProperty, "ChromeText");
        websitePanelAddress.SetResourceReference(TextBoxBase.CaretBrushProperty, "ChromeText");
        AutomationProperties.SetName(websitePanelAddress, "Side page address");
        websitePanelAddress.KeyDown += (_, e) => { if (e.Key == Key.Enter) { NavigateWebsitePanel(websitePanelAddress.Text); e.Handled = true; } };
        var go = PanelIconButton("M5,12 L19,12 M13,6 L19,12 L13,18", "Go", (_, _) => NavigateWebsitePanel(websitePanelAddress?.Text));
        go.Width = go.Height = 24;
        var field = new DockPanel();
        DockPanel.SetDock(go, Dock.Right); field.Children.Add(go); field.Children.Add(websitePanelAddress);
        var fieldSurface = new Border { Child = field, Height = 32, CornerRadius = new CornerRadius(16), BorderThickness = new Thickness(1), Padding = new Thickness(12, 0, 4, 0), Margin = new Thickness(0, 0, 6, 0) };
        fieldSurface.SetResourceReference(Border.BackgroundProperty, "ChromeInput");
        fieldSurface.SetResourceReference(Border.BorderBrushProperty, "ChromeDivider");
        websitePanelAddress.GotKeyboardFocus += (_, _) => fieldSurface.SetResourceReference(Border.BorderBrushProperty, "ChromeSecondaryText");
        websitePanelAddress.LostKeyboardFocus += (_, _) => fieldSurface.SetResourceReference(Border.BorderBrushProperty, "ChromeDivider");
        navigation.Children.Add(fieldSurface); Grid.SetRow(navigation, 2); layout.Children.Add(navigation);
        websitePanelView = new Grid { Margin = new Thickness(6, 0, 6, 6) }; Grid.SetRow(websitePanelView, 3); layout.Children.Add(websitePanelView);
        websitePanelSurface = new Border { Child = layout, BorderThickness = new Thickness(1, 0, 0, 0), Visibility = Visibility.Collapsed };
        websitePanelSurface.SetResourceReference(Border.BackgroundProperty, "ChromeBackground");
        websitePanelSurface.SetResourceReference(Border.BorderBrushProperty, "ChromeDivider");
        Grid.SetColumn(websitePanelSurface, 2); BrowserToolsGrid.Children.Add(websitePanelSurface);
        LoadWebsitePanels();
        InitializeModsAudio();
        InitializeMusicFinder();
        InitializeMusicPlaybackWidget();
    }

    private WrapPanel? websitePanelChips;

    /// <summary>A 30 px round icon button in the toolbar's style (hover circle, theme colours).</summary>
    private Button PanelIconButton(string glyph, string name, RoutedEventHandler action)
    {
        var path = new System.Windows.Shapes.Path { Data = System.Windows.Media.Geometry.Parse(glyph), Width = 13, Height = 13, Stretch = System.Windows.Media.Stretch.Uniform,
            StrokeThickness = 1.7, StrokeStartLineCap = System.Windows.Media.PenLineCap.Round, StrokeEndLineCap = System.Windows.Media.PenLineCap.Round, StrokeLineJoin = System.Windows.Media.PenLineJoin.Round };
        path.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "ChromeText");
        var button = new Button { Content = path, Width = 30, Height = 30, ToolTip = name, Style = (Style)FindResource("AddressEndButton") };
        AutomationProperties.SetName(button, name);
        button.Click += action; return button;
    }

    /// <summary>Round chips for the saved side pages: site icon, name as tooltip, the open one ringed.</summary>
    private void PaintWebsitePanelChips()
    {
        if (websitePanelChips is null) return;
        websitePanelChips.Children.Clear();
        foreach (var entry in websitePanelEntries)
        {
            var selected = ReferenceEquals(websitePanelChoices?.SelectedItem, entry);
            var icon = new System.Windows.Controls.Image { Width = 18, Height = 18, Source = SuggestionIcons.ForQuery(entry.Address, services.Favicons) };
            System.Windows.Media.RenderOptions.SetBitmapScalingMode(icon, System.Windows.Media.BitmapScalingMode.HighQuality);
            var ring = new Border { Width = 38, Height = 38, CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(selected ? 1.5 : 1), Child = icon };
            ring.SetResourceReference(Border.BackgroundProperty, selected ? "ChromeSelectedTab" : "ChromeInput");
            ring.SetResourceReference(Border.BorderBrushProperty, selected ? "ChromeSecondaryText" : "ChromeDivider");
            var chip = new Button { Content = ring, Margin = new Thickness(0, 0, 8, 8), ToolTip = entry.Title, Cursor = Cursors.Hand,
                Template = (ControlTemplate)System.Windows.Markup.XamlReader.Parse("<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='Button'><ContentPresenter/></ControlTemplate>") };
            AutomationProperties.SetName(chip, "Open side page " + entry.Title);
            chip.MouseEnter += (_, _) => { if (!selected) ring.SetResourceReference(Border.BackgroundProperty, "ChromeHover"); };
            chip.MouseLeave += (_, _) => { if (!selected) ring.SetResourceReference(Border.BackgroundProperty, "ChromeInput"); };
            var target = entry;
            chip.Click += (_, _) => { if (websitePanelChoices is not null) { websitePanelChoices.SelectedItem = null; websitePanelChoices.SelectedItem = target; } };
            websitePanelChips.Children.Add(chip);
        }
        if (websitePanelRemove is null) return;
        websitePanelRemove.IsEnabled = websitePanelChoices?.SelectedItem is not null;
        websitePanelRemove.Opacity = websitePanelRemove.IsEnabled ? 1 : .4;
    }

    /// <summary>Rings the saved side page with this address, or none: Remove always acts on the ringed one.</summary>
    private void MarkWebsitePanel(string address)
    {
        if (websitePanelChoices is null) return;
        markingWebsitePanel = true;
        try { websitePanelChoices.SelectedItem = websitePanelEntries.FirstOrDefault(entry => NormalizePanelAddress(entry.Address) == address); }
        finally { markingWebsitePanel = false; }
    }

    private Button ToolsButton(string label, RoutedEventHandler action)
    {
        var button = new Button { Content = label, Padding = new Thickness(6, 4, 6, 4), Margin = new Thickness(2, 0, 0, 0),
            BorderThickness = new Thickness(0), MinHeight = 26 };
        button.SetResourceReference(Control.BackgroundProperty, "ChromeRaised");
        button.SetResourceReference(Control.ForegroundProperty, "ChromeText");
        button.Click += action; return button;
    }

    private void LoadWebsitePanels()
    {
        var hasSavedList = false;
        if (!IsPrivateWindow)
        {
            try
            {
                var path = ProfilePaths.FilePath("website-panels.json");
                if (File.Exists(path))
                {
                    if (new FileInfo(path).Length > 128 * 1024) throw new InvalidDataException("Saved website panels exceed their limit.");
                    var entries = JsonSerializer.Deserialize<WebsitePanelEntry[]>(File.ReadAllText(path)) ?? [];
                    if (entries.Length > 24 || entries.Any(entry => entry is null || entry.Title is null || entry.Title.Length is 0 or > 80 || NormalizePanelAddress(entry.Address) is null))
                        throw new InvalidDataException("Saved website panels are invalid.");
                    websitePanelEntries.AddRange(entries);
                    hasSavedList = true;
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
            { websitePanelStoreReadable = false; CrashLog.Write("Website panels could not be loaded", error); }
        }
        if (!hasSavedList) websitePanelEntries.AddRange([
            new("Calendar", "https://calendar.google.com/"), new("Dictionary", "https://en.wiktionary.org/"),
            new("Messages", "https://web.whatsapp.com/")]);
        RefreshWebsitePanelChoices();
    }
    private void RefreshWebsitePanelChoices()
    {
        if (websitePanelChoices is null) return;
        websitePanelChoices.ItemsSource = null; websitePanelChoices.ItemsSource = websitePanelEntries;
        PaintWebsitePanelChips();
    }
    private static string? NormalizePanelAddress(string? address)
    {
        if (string.IsNullOrWhiteSpace(address) || address.Length > 2048) return null;
        var candidate = address.Trim();
        if (!candidate.Contains("://", StringComparison.Ordinal)) candidate = "https://" + candidate;
        return Uri.TryCreate(candidate, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" &&
            !string.IsNullOrWhiteSpace(uri.Host) && string.IsNullOrEmpty(uri.UserInfo) ? uri.AbsoluteUri : null;
    }

    private void OpenWebsitePanel(BrowserTab tab)
    {
        if (!Dispatcher.CheckAccess()) { QueueUi(() => OpenWebsitePanel(tab)); return; }
        if (NormalizePanelAddress(tab.Address) is { } address) NavigateWebsitePanel(address, tab.IsPrivate);
        else OpenWebsitePanelManager();
    }
    private void OpenWebsitePanelManager()
    {
        if (closed || clearingBrowsingData) return;
        NavigateWebsitePanel(websitePanelEntries.FirstOrDefault()?.Address ?? "https://en.wiktionary.org/");
    }
    private void NavigateWebsitePanel(string? address, bool? isPrivate = null)
    {
        if (closed || clearingBrowsingData || websitePanelSurface is null || websitePanelView is null) return;
        var target = NormalizePanelAddress(address);
        if (target is null) { CorionMessageBox.Show(this, "Enter an HTTP or HTTPS website address.", "Website panels"); return; }
        if (isFullscreen) ChangeFullscreen(false);
        if (!ReserveSideToolSpace(false)) return;
        var privateSession = IsPrivateWindow || (isPrivate ?? websitePanelTab?.IsPrivate ?? activeTab?.IsPrivate ?? false);
        if (websitePanelTab is { } current && current.IsPrivate != privateSession) CloseWebsitePanel();
        if (websitePanelTab is null)
        {
            TabSession? createdSession = null;
            ChromiumWebBrowser? createdBrowser = null;
            try
            {
                var session = sessionFactory.Create(privateSession); createdSession = session; ownedSessions.Add(session);
                var browser = new TabWebBrowser { SupportsExtensions = !privateSession, RequestContext = session.Context,
                    Address = target, Visibility = Visibility.Visible };
                createdBrowser = browser;
                var tab = new BrowserTab(browser, session) { Address = target };
                var permissionHandler = CreatePermissionHandler(browser, session, BrowserPurpose.Panel);
                browser.PermissionHandler = permissionHandler;
                websitePanelTab = tab;
                browser.KeyboardHandler = new ShellKeyboardHandler(this);
                browser.LifeSpanHandler = new WebsitePanelLifeSpanHandler(this, tab);
                browser.RequestHandler = protection.CreateRequestHandler(privateSession ? session.SessionId : null,
                    browser.RecordNavigationStarting, static (url, _) => url != "about:blank" && NormalizePanelAddress(url) is null,
                    prepareMainDocument: address => browser.PrepareShieldDocument?.Invoke(address) ?? Task.CompletedTask);
                var activity = new TabActivityGuard(browser, services.Downloads, privateSession, downloadWindowScope);
                tab.Activity = activity;
                browser.DownloadHandler = activity.DownloadHandler;
                var pageFilter = new BravePageFilter(browser, protection, privateSession ? session.SessionId : null);
                tab.PageFilter = pageFilter;
                browser.PrepareShieldDocument = pageFilter.PrepareMainDocumentAsync;
                EventHandler initialized = (_, _) => QueueUi(async () =>
                {
                    if (websitePanelTab != tab || browser.IsDisposed || !browser.IsBrowserInitialized || tab.InitializationComplete) return;
                    tab.InitializationComplete = true;
                    try { await Task.WhenAll(activity.InitializeAsync(), pageFilter.InitializeAsync()); }
                    catch (Exception error) { CrashLog.Write("Website panel observers unavailable", error); }
                });
                browser.IsBrowserInitializedChanged += initialized;
                tab.DetachBrowserEvents = () => { browser.PrepareShieldDocument = null; browser.IsBrowserInitializedChanged -= initialized; permissionHandler.Dispose(); };
                tab.AddressChangedHandler = (_, _) =>
                {
                    if (websitePanelTab != tab || browser.IsDisposed) return;
                    tab.Address = browser.Address;
                    permissionHandler.CancelPending();
                    session.TrackAddress(tab.Address);
                    if (websitePanelAddress is not null && !websitePanelAddress.IsKeyboardFocusWithin)
                        websitePanelAddress.Text = tab.Address;
                };
                BrowserAddressDescriptor.AddValueChanged(browser, tab.AddressChangedHandler);
                websitePanelView.Children.Add(tab.Container);
                tab.Container.Visibility = Visibility.Visible;
            }
            catch (Exception error)
            {
                if (websitePanelTab is not null) CloseWebsitePanel();
                else
                {
                    createdBrowser?.Dispose();
                    if (createdSession is not null) { createdSession.Dispose(); ownedSessions.Remove(createdSession); }
                }
                CorionMessageBox.Show(this, error.Message, "Website panels"); return;
            }
        }
        else websitePanelTab.Browser.Load(target);
        websitePanelAddress!.Text = target;
        MarkWebsitePanel(target);
        websitePanelSurface.Visibility = Visibility.Visible;
        BrowserToolsGrid.ColumnDefinitions[2].Width = new GridLength(320);
        RefreshSideToolWidths();
    }
    private void SaveWebsitePanel()
    {
        if (IsPrivateWindow || websitePanelTab?.IsPrivate == true)
        { CorionMessageBox.Show(this, "Private website panels are kept only while open.", "Website panels"); return; }
        if (NormalizePanelAddress(websitePanelAddress?.Text) is not { } address) return;
        if (websitePanelEntries.Any(entry => entry.Address == address)) { MarkWebsitePanel(address); return; }
        if (websitePanelEntries.Count >= 24) { CorionMessageBox.Show(this, "A profile can save up to 24 website panels.", "Website panels"); return; }
        var title = new Uri(address).Host;
        if (title.Length > 80) title = title[..80];
        websitePanelEntries.Add(new(title, address)); PersistWebsitePanels(); RefreshWebsitePanelChoices(); MarkWebsitePanel(address);
    }
    private void RemoveWebsitePanel()
    {
        if (websitePanelChoices?.SelectedItem is not WebsitePanelEntry entry) return;
        websitePanelEntries.Remove(entry); if (!IsPrivateWindow) PersistWebsitePanels(); RefreshWebsitePanelChoices();
    }
    private void PersistWebsitePanels()
    {
        try
        {
            if (!websitePanelStoreReadable) throw new IOException("Saved website panels could not be loaded. Their file has been preserved.");
            Directory.CreateDirectory(ProfilePaths.DataDirectory);
            var path = ProfilePaths.FilePath("website-panels.json");
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try { File.WriteAllText(temporary, JsonSerializer.Serialize(websitePanelEntries)); File.Move(temporary, path, true); }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { CorionMessageBox.Show(this, "The website panel list could not be saved. " + error.Message, "Website panels"); }
    }
    private void CollapseWebsitePanel()
    {
        if (websitePanelChoices is not null) websitePanelChoices.IsDropDownOpen = false;
        if (websitePanelSurface is not null) websitePanelSurface.Visibility = Visibility.Collapsed;
        if (BrowserToolsGrid.ColumnDefinitions.Count > 2) BrowserToolsGrid.ColumnDefinitions[2].Width = new GridLength(0);
    }
    private void CloseWebsitePanel()
    {
        CollapseWebsitePanel();
        if (websitePanelTab is not { } tab) return;
        websitePanelTab = null;
        tab.DetachBrowserEvents?.Invoke(); tab.DetachBrowserEvents = null;
        tab.PageFilter?.Dispose(); tab.Activity?.Dispose();
        if (tab.AddressChangedHandler is { } addressHandler)
            BrowserAddressDescriptor.RemoveValueChanged(tab.Browser, addressHandler);
        tab.AddressChangedHandler = null;
        if (!tab.Browser.IsDisposed) tab.Browser.Dispose();
        websitePanelView?.Children.Remove(tab.Container);
        if (tab.Browser is TabWebBrowser { NativeCreationRequested: false }) tab.BrowserClosed.TrySetResult();
        closingSessions[tab.Session] = ReleaseWebsitePanelSessionAsync(tab);
    }
    private async Task ReleaseWebsitePanelSessionAsync(BrowserTab tab)
    {
        try
        {
            await tab.BrowserClosed.Task.WaitAsync(TimeSpan.FromSeconds(20));
            try { await tab.Session.FlushCookiesAsync(); } catch (Exception error) { CrashLog.Write("Panel cookie flush failed", error); }
            tab.Session.Dispose(); protection.ClearPrivateSession(tab.Session.SessionId); ownedSessions.Remove(tab.Session);
        }
        catch (Exception error) { CrashLog.Write("Panel session retained until CEF shutdown", error); }
    }
    private void DisposeBrowserTools()
    { DisposeMusicPlaybackWidget(); CloseFloatingPlayer(); DisposeMusicFinder(); CloseInspector(); CloseWebsitePanel(); DisposeModsAudio(); }

    private sealed class WebsitePanelLifeSpanHandler(MainWindow owner, BrowserTab tab) : LifeSpanHandler
    {
        protected override void OnAfterCreated(IWebBrowser chromiumWebBrowser, IBrowser browser)
        {
            try { if (chromiumWebBrowser.IsDisposed && !browser.IsDisposed) browser.CloseBrowser(true); }
            catch (ObjectDisposedException) { }
        }
        protected override bool OnBeforePopup(IWebBrowser chromiumWebBrowser, IBrowser browser, IFrame frame,
            string targetUrl, string targetFrameName, WindowOpenDisposition targetDisposition, bool userGesture,
            IPopupFeatures popupFeatures, IWindowInfo windowInfo, IBrowserSettings browserSettings,
            ref bool noJavascriptAccess, out IWebBrowser newBrowser)
        {
            newBrowser = null!;
            if (userGesture && NormalizePanelAddress(targetUrl) is { } address)
                owner.QueueUi(() => { if (owner.websitePanelTab == tab) owner.AddTab(address, isPrivate: tab.IsPrivate); });
            return true;
        }
        protected override void OnBeforeClose(IWebBrowser chromiumWebBrowser, IBrowser browser)
        { if (!browser.IsPopup) tab.BrowserClosed.TrySetResult(); }
    }
}
