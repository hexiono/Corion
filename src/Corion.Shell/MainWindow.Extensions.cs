using System.Text.Json;
using System.IO;
using System.Windows.Media;
using System.Windows;
using System.Windows.Controls;
using CefSharp;
using CefSharp.Wpf.HwndHost;

namespace Corion.Shell;

public partial class MainWindow
{
    private readonly HashSet<BrowserTab> pendingExtensionImports = [];
    private readonly HashSet<BrowserTab> activeExtensionImports = [];

    private int extensionPinsRevision;

    private async void OpenExtensions(object sender, RoutedEventArgs e)
    {
        if (!BeginToolbarFlyout(ExtensionsButton)) return;
        var content = new StackPanel(); content.Children.Add(FlyoutText("Extensions", true));
        var status = FlyoutText(activeTab?.IsPrivate == true ? "Extensions are off in private tabs" : "Reading installed extensions…");
        content.Children.Add(status);
        var rows = new StackPanel();
        content.Children.Add(new ScrollViewer { Content = rows, MaxHeight = 420,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        content.Children.Add(new Separator { Style = (Style)FindResource("AppMenuSeparatorStyle") });
        content.Children.Add(FlyoutButton("Manage extensions", () => ShowExtensionManager()));
        content.Children.Add(FlyoutButton("Install from folder…", () => ShowExtensionManager(installFromFolder: true)));
        content.Children.Add(FlyoutButton("Browse Chrome Web Store", OpenExtensionStore));
        var popup = CreateShellFlyout(ExtensionsButton, content, 360);
        activeToolbarPopup = popup; activeFlyoutAnchor = ExtensionsButton;
        popup.IsOpen = true; toolbarFlyoutOpen = popup.IsOpen;
        var tab = activeTab;
        if (tab is null || tab.IsPrivate || tab.IsBurning || clearingBrowsingData) return;
        try
        {
            var installed = await ExtensionSupport.ReadInstalledAsync(tab.Session);
            if (closed || !popup.IsOpen || activeToolbarPopup != popup || activeTab != tab ||
                tab.IsPrivate || tab.IsBurning || clearingBrowsingData) return;
            status.Text = installed.Count == 0 ? "No extensions installed" : "Pin up to six to the toolbar. The arrows change their order.";
            status.TextWrapping = TextWrapping.Wrap;
            FillExtensionRows(rows, installed, status);
        }
        catch (Exception failure)
        {
            if (closed || !popup.IsOpen || activeToolbarPopup != popup) return;
            status.Text = "Open the manager to view extensions.";
            CrashLog.Write("Extension catalogue unavailable", failure);
        }
    }

    private InstalledExtension[] OrderedExtensions(IReadOnlyList<InstalledExtension> installed)
    {
        // Pinned ones first, each part in the user's own order; anything never moved keeps Chromium's order at the end.
        var order = settings.Current.ExtensionOrder;
        var pins = settings.Current.PinnedExtensions;
        int Place(InstalledExtension item) { var at = Array.IndexOf(order, item.Id); return at < 0 ? int.MaxValue : at; }
        return installed.OrderBy(item => pins.Contains(item.Id) ? 0 : 1).ThenBy(Place).ToArray();
    }

    private void FillExtensionRows(StackPanel rows, IReadOnlyList<InstalledExtension> installed, TextBlock status, string? focus = null)
    {
        rows.Children.Clear();
        var ordered = OrderedExtensions(installed);
        var pins = settings.Current.PinnedExtensions;
        var pinnedCount = ordered.Count(item => pins.Contains(item.Id));
        for (var index = 0; index < ordered.Length; index++)
        {
            if (pinnedCount > 0 && index == 0) rows.Children.Add(ExtensionSection("On the toolbar", pinnedCount + " of 6"));
            if (index == pinnedCount && pinnedCount > 0) rows.Children.Add(ExtensionSection("Not pinned", ""));
            var first = index == 0 || index == pinnedCount;
            var last = index == pinnedCount - 1 || index == ordered.Length - 1;
            rows.Children.Add(CreateExtensionRow(ordered[index], rows, installed, status, first, last, focus));
        }
        RenderExtensionPins(installed);
    }

    private FrameworkElement ExtensionSection(string title, string note)
    {
        var line = new Grid { Margin = new Thickness(2, 8, 2, 4) };
        var name = FlyoutText(title); name.Margin = new Thickness(0); name.FontSize = 11.5; name.FontWeight = FontWeights.SemiBold;
        var count = FlyoutText(note); count.Margin = new Thickness(0); count.FontSize = 11.5; count.HorizontalAlignment = HorizontalAlignment.Right;
        line.Children.Add(name); line.Children.Add(count); return line;
    }

    private bool SaveExtensions(string key, IEnumerable<string> ids, TextBlock status, string done)
    {
        try { settings.Update(key, ids.Cast<object>().ToArray()); status.Text = done; return true; }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        { status.Text = failure.Message; return false; }
    }

    private FrameworkElement CreateExtensionRow(InstalledExtension extension, StackPanel rows, IReadOnlyList<InstalledExtension> installed,
        TextBlock status, bool first, bool last, string? focus)
    {
        var pinned = settings.Current.PinnedExtensions.Contains(extension.Id);
        var row = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(8, 6, 6, 6), Margin = new Thickness(0, 0, 0, 4), BorderThickness = new Thickness(1) };
        row.SetResourceReference(Border.BorderBrushProperty, "ChromeDivider");
        var grid = new Grid();
        foreach (var width in new[] { new GridLength(30), new GridLength(1, GridUnitType.Star), GridLength.Auto }) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var icon = ExtensionIcon(extension); icon.HorizontalAlignment = HorizontalAlignment.Left; grid.Children.Add(icon);
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
        var label = FlyoutText(extension.Name); label.Margin = new Thickness(0); label.FontSize = 13; label.TextWrapping = TextWrapping.NoWrap; label.TextTrimming = TextTrimming.CharacterEllipsis;
        label.SetResourceReference(TextBlock.ForegroundProperty, "ChromeText");
        var state = FlyoutText((extension.IsDisabled ? "Off" : "On") + " · version " + extension.Version); state.Margin = new Thickness(0, 1, 0, 0); state.FontSize = 11; state.TextWrapping = TextWrapping.NoWrap;
        words.Children.Add(label); words.Children.Add(state);
        words.ToolTip = extension.Name + (extension.Permissions.Length == 0 ? string.Empty : "\nCan use: " + extension.Permissions);
        Grid.SetColumn(words, 1); grid.Children.Add(words);

        Button Tool(string geometry, string name, bool enabled, Action action, bool fill = false)
        {
            var glyph = new System.Windows.Shapes.Path { Data = Geometry.Parse(geometry), Width = 11, Height = 12, Stretch = Stretch.Uniform, StrokeThickness = 1.6,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round };
            glyph.SetResourceReference(System.Windows.Shapes.Path.StrokeProperty, "ChromeText");
            if (fill) glyph.SetResourceReference(System.Windows.Shapes.Path.FillProperty, "ChromeText");
            var button = new Button { Style = (Style)FindResource("ToolbarButton"), Width = 28, Height = 28, Content = glyph, ToolTip = name, IsEnabled = enabled, Opacity = enabled ? 1 : .3 };
            System.Windows.Automation.AutomationProperties.SetName(button, name + ": " + extension.Name);
            button.Click += (_, _) => action();
            if (focus == extension.Id + name) button.Loaded += (_, _) => button.Focus();
            return button;
        }
        void Move(int by)
        {
            var list = OrderedExtensions(installed).Select(item => item.Id).ToList();
            var at = list.IndexOf(extension.Id); var to = at + by;
            if (at < 0 || to < 0 || to >= list.Count) return;
            (list[at], list[to]) = (list[to], list[at]);
            if (SaveExtensions("extensionOrder", list, status, by < 0 ? extension.Name + " moved up" : extension.Name + " moved down"))
                FillExtensionRows(rows, installed, status, extension.Id + (by < 0 ? "Move up" : "Move down"));
        }
        var tools = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        tools.Children.Add(Tool("M1,7 L6,2 L11,7 M6,2 L6,13", "Move up", !first, () => Move(-1)));
        tools.Children.Add(Tool("M1,8 L6,13 L11,8 M6,13 L6,2", "Move down", !last, () => Move(1)));
        const string pin = "M4,1 L10,1 L9.3,5.4 L12,8.4 L2,8.4 L4.7,5.4 Z M7,8.4 L7,14";
        tools.Children.Add(Tool(pin, pinned ? "Unpin" : "Pin", pinned || !extension.IsDisabled, () =>
        {
            var pins = settings.Current.PinnedExtensions.Where(id => id != extension.Id).ToList();
            // A removed extension leaves its pin behind; it must not hold one of the six places.
            if (!pinned && pins.Count >= 6) pins.RemoveAll(id => installed.All(item => item.Id != id));
            if (!pinned && pins.Count >= 6) { status.Text = "The toolbar holds six. Unpin one first."; return; }
            if (!pinned) pins.Add(extension.Id);
            if (SaveExtensions("pinnedExtensions", pins, status, pinned ? extension.Name + " taken off the toolbar" : extension.Name + " pinned to the toolbar"))
                FillExtensionRows(rows, installed, status, extension.Id + (pinned ? "Pin" : "Unpin"));
        }, fill: pinned));
        Grid.SetColumn(tools, 2); grid.Children.Add(tools);

        var actions = new WrapPanel { Margin = new Thickness(0, 5, 0, 0) };
        void Act(string text, Action action)
        {
            var button = FlyoutButton(text, action); button.HorizontalAlignment = HorizontalAlignment.Left; button.Padding = new Thickness(8, 0, 8, 0); button.Height = 26; button.FontSize = 11.5; button.MinWidth = 0; button.Margin = new Thickness(0, 0, 2, 0);
            actions.Children.Add(button);
        }
        if (!extension.IsDisabled && extension.PopupAddress is not null) Act("Open", () => OpenInstalledExtensionAsync(extension.Id, false));
        if (!extension.IsDisabled && extension.OptionsAddress is not null) Act("Options", () => OpenInstalledExtensionAsync(extension.Id, true));
        Act("Details", () => ShowExtensionManager(extensionId: extension.Id));
        Grid.SetRow(actions, 1); Grid.SetColumn(actions, 1); Grid.SetColumnSpan(actions, 2); grid.Children.Add(actions);
        row.Child = grid; return row;
    }

    private FrameworkElement ExtensionIcon(InstalledExtension extension)
    {
        if (extension.Icon is { } image) return new Image { Source = image, Width = 20, Height = 20, VerticalAlignment = VerticalAlignment.Center };
        var glyph = new System.Windows.Shapes.Path { Data = (Geometry)FindResource("ExtensionsGlyph"),
            Width = 16, Height = 16, Stretch = Stretch.Uniform, StrokeThickness = 1.5,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        glyph.SetResourceReference(System.Windows.Shapes.Path.StrokeProperty, "ChromeText"); return glyph;
    }

    private async void OpenInstalledExtensionAsync(string id, bool options)
    {
        var tab = activeTab;
        if (closed || tab is null || tab.IsPrivate || tab.IsBurning || clearingBrowsingData || !ExtensionSupport.IsExtensionId(id)) return;
        CloseAllPopups();
        try
        {
            var installed = await ExtensionSupport.ReadInstalledAsync(tab.Session);
            if (closed || activeTab != tab || tab.IsPrivate || tab.IsBurning || clearingBrowsingData) return;
            var extension = installed.FirstOrDefault(item => item.Id == id && !item.IsDisabled);
            var address = options ? extension?.OptionsAddress : extension?.PopupAddress ?? extension?.OptionsAddress;
            if (address is not null && ExtensionSupport.IsExtensionPage(address)) OpenExtensionOptions(address);
            else ShowExtensionManager(extensionId: id);
        }
        catch (Exception failure) { CrashLog.Write("Extension action unavailable", failure); if (!closed) ShowExtensionManager(extensionId: id); }
    }

    private async void RefreshExtensionPins()
    {
        var revision = ++extensionPinsRevision;
        PinnedExtensionToolstrip.Children.Clear();
        var tab = activeTab;
        if (closed || tab is null || tab.IsPrivate || tab.IsBurning || !tab.InitializationComplete ||
            clearingBrowsingData || settings.Current.PinnedExtensions.Length == 0) return;
        try
        {
            var installed = await ExtensionSupport.ReadInstalledAsync(tab.Session);
            if (closed || revision != extensionPinsRevision || activeTab != tab || tab.IsPrivate || tab.IsBurning || clearingBrowsingData) return;
            RenderExtensionPins(installed);
        }
        catch (Exception) { /* A later selection/open refreshes the engine-owned catalogue. */ }
    }

    private void RenderExtensionPins(IReadOnlyList<InstalledExtension> installed)
    {
        PinnedExtensionToolstrip.Children.Clear();
        if (activeTab?.IsPrivate != false || clearingBrowsingData) return;
        foreach (var extension in OrderedExtensions(installed).Where(item => !item.IsDisabled && settings.Current.PinnedExtensions.Contains(item.Id)))
        {
            var button = new Button { Style = (Style)FindResource("ToolbarButton"), Width = 28,
                Content = ExtensionIcon(extension), ToolTip = extension.Name };
            System.Windows.Automation.AutomationProperties.SetName(button, "Open " + extension.Name);
            button.Click += (_, _) => OpenInstalledExtensionAsync(extension.Id, false);
            PinnedExtensionToolstrip.Children.Add(button);
        }
        RefreshExtensionPinSpace();
    }

    private void RefreshExtensionPinSpace()
    {
        // Keep the address field usable on small windows; every pin remains in the menu.
        var available = ActualWidth >= 1200 ? 6 : ActualWidth >= 950 ? 3 : 0;
        for (var index = 0; index < PinnedExtensionToolstrip.Children.Count; index++)
            PinnedExtensionToolstrip.Children[index].Visibility = index < available ? Visibility.Visible : Visibility.Collapsed;
    }

    internal void ShowExtensionManager(bool installFromFolder = false, string? extensionId = null)
    {
        if (closed || clearingBrowsingData || ProfileRules.Refuses("extensions")) return;
        if (extensionId is not null && !ExtensionSupport.IsExtensionId(extensionId)) return;
        CloseAllPopups();
        if (IsPrivateWindow)
        {
            application.OpenExtensionManager(installFromFolder, extensionId);
            return;
        }
        if (isFullscreen) ChangeFullscreen(false);
        var address = ExtensionSupport.ManagerAddress + (extensionId is null ? string.Empty : "?id=" + extensionId);
        var tab = tabs.FirstOrDefault(candidate => !candidate.IsPrivate && !candidate.IsBurning &&
            candidate.BurnError is null && ExtensionSupport.IsManagerPage(candidate.Address));
        if (tab is null) tab = AddTab(address);
        else
        {
            SelectTab(tab);
            if (tab.Address != address) Navigate(tab, address);
        }
        if (tab is null) return;
        if (installFromFolder)
        {
            if (activeExtensionImports.Contains(tab)) return;
            pendingExtensionImports.Add(tab);
            if (tab.InitializationComplete && !tab.Browser.IsLoading &&
                ExtensionSupport.IsManagerPage(tab.Browser.Address))
                ExtensionManagerPageLoaded(tab, tab.Browser, tab.Browser.Address);
        }
    }

    private void OpenExtensionOptions(string address)
    {
        if (!ExtensionSupport.IsExtensionPage(address) || closed || clearingBrowsingData) return;
        if (IsPrivateWindow) return;
        CloseAllPopups();
        AddTab(address);
    }

    private void OpenExtensionStore()
    {
        if (closed || clearingBrowsingData || ProfileRules.Refuses("extensions")) return;
        CloseAllPopups();
        if (IsPrivateWindow) application.OpenExtensionStore();
        else AddTab(ExtensionSupport.StoreAddress);
    }

    private void ExtensionManagerPageLoaded(BrowserTab tab, ChromiumWebBrowser browser, string address)
    {
        if (!ExtensionSupport.IsManagerPage(address)) { pendingExtensionImports.Remove(tab); tab.ExtensionManagerDocumentId = null; return; }
        if (tab.IsPrivate || !IsCurrentBrowser(tab, browser) || tab.IsBurning || clearingBrowsingData ||
            !ExtensionSupport.IsManagerPage(browser.Address) || !browser.CorionCanRunScripts()) return;
        tab.ExtensionManagerDocumentId = Guid.NewGuid().ToString("N");
        ApplyExtensionManagerAppearance(tab);
        if (pendingExtensionImports.Remove(tab) && activeExtensionImports.Add(tab))
            _ = LoadExtensionFolderAsync(tab, browser);
    }

    private void ApplyExtensionManagerAppearance(BrowserTab tab)
    {
        if (tab.IsPrivate || tab.BrowserClosing || !tab.Browser.IsBrowserInitialized ||
            tab.ExtensionManagerDocumentId is not { } documentId || !ExtensionSupport.IsManagerPage(tab.Browser.Address) ||
            !tab.Browser.CorionCanRunScripts()) return;
        var preset = settings.Current.ThemePreset;
        var background = preset == "black" ? "#000000" : preset == "stone" ? "#191715" : preset == "light" ? "#F6F7F9" : "#101010";
        var panel = preset == "black" ? "#101010" : preset == "stone" ? "#282421" : preset == "light" ? "#FFFFFF" : "#181818";
        var border = settings.Current.UiContrast == "high" ? "#808080" : "#333333";
        tab.Browser.ExecuteScriptAsync("(() => { if (location.protocol !== 'chrome:' || location.hostname !== 'extensions') return; " +
            "let style = document.getElementById('corion-extension-theme'); if (!style) { style = document.createElement('style'); " +
            "style.id = 'corion-extension-theme'; document.head.append(style); } style.textContent = " +
            JsonSerializer.Serialize("html, body { color-scheme: dark; background: " + background + "; color: #F5F5F5; } " +
                "html { --cr-primary-text-color: #F5F5F5; --cr-secondary-text-color: #B6B6B6; --cr-card-background-color: " + panel +
                "; --cr-toolbar-background-color: " + background + "; --cr-separator-color: " + border +
                "; --color-sys-base: " + background + "; --color-sys-surface: " + panel +
                "; --color-sys-on-surface: #F5F5F5; --color-sys-on-surface-subtle: #B6B6B6; }") + "; " +
            "window.corionExtensionManagerDocumentId = " + JsonSerializer.Serialize(documentId) + "; " +
            "if (!window.corionExtensionOptionsBound) { window.corionExtensionOptionsBound = true; " +
            "document.addEventListener('click', event => { const path = event.composedPath(); " +
            "const link = path.find(node => node?.id === 'extensionsOptions'); " +
            "if (!link || link.hasAttribute('disabled') || !window.CefSharp?.PostMessage) return; " +
            "const id = path.find(node => node?.localName === 'extensions-detail-view')?.data?.id || new URL(location.href).searchParams.get('id'); " +
            "if (!/^[a-p]{32}$/.test(id || '')) return; event.preventDefault(); event.stopImmediatePropagation(); " +
            "window.CefSharp.PostMessage({type: 'corion.extensions.options', documentId: window.corionExtensionManagerDocumentId, id}); " +
            "}, true); } })();");
    }

    private void ReceiveExtensionOptions(BrowserTab tab, ChromiumWebBrowser browser, string frameAddress,
        IDictionary<string, object> message)
    {
        if (tab.IsPrivate || !ExtensionSupport.IsManagerPage(frameAddress) ||
            !message.TryGetValue("id", out var value) || value is not string id || !ExtensionSupport.IsExtensionId(id) ||
            !message.TryGetValue("documentId", out var token) || token is not string documentId || documentId.Length != 32) return;
        QueueUi(async () =>
        {
            bool IsCurrentManager() => !closed && !clearingBrowsingData && !tab.IsBurning &&
                IsCurrentBrowser(tab, browser) && tab.ExtensionManagerDocumentId == documentId &&
                browser.Address == frameAddress && ExtensionSupport.IsManagerPage(browser.Address);
            if (!IsCurrentManager()) return;
            try
            {
                var installed = await ExtensionSupport.ReadInstalledAsync(tab.Session);
                if (!IsCurrentManager()) return;
                var extension = installed.FirstOrDefault(candidate => candidate.Id == id && !candidate.IsDisabled);
                if (extension?.OptionsAddress is not { } address)
                    throw new InvalidOperationException("This extension's options are unavailable. Check its folder or reload it in the manager.");
                OpenExtensionOptions(address);
            }
            catch (Exception failure)
            {
                if (!IsCurrentManager()) return;
                CrashLog.Write("Extension options could not be opened", failure);
                CorionMessageBox.Show(this, failure.Message, "Corion extensions", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        });
    }

    private async Task LoadExtensionFolderAsync(BrowserTab tab, ChromiumWebBrowser browser)
    {
        var address = browser.Address;
        var documentVersion = (browser as TabWebBrowser)?.Presentation.Version;
        bool IsSameManager() => !closed && !clearingBrowsingData && !tab.IsBurning && !tab.IsPrivate &&
            IsCurrentBrowser(tab, browser) && browser.Address == address &&
            (browser as TabWebBrowser)?.Presentation.Version == documentVersion &&
            ExtensionSupport.IsManagerPage(browser.Address);
        try
        {
            await ExtensionSupport.EnableDeveloperModeAsync(tab.Session);
            if (!IsSameManager()) return;
            // Chromium owns the picker, manifest validation and installation.
            // No arbitrary website or extension frame receives this WebUI API.
            var script = "(async () => { if (location.protocol !== 'chrome:' || location.hostname !== 'extensions' || " +
                "typeof chrome?.developerPrivate?.loadUnpacked !== 'function') throw new Error('Open the manager and choose Load unpacked.'); " +
                "try { const error = await chrome.developerPrivate.loadUnpacked({failQuietly: true, populateError: true}); " +
                "if (error) throw new Error(String(error.error || 'Chromium rejected this extension.')); return 'completed'; " +
                "} catch (error) { if (/cancel|File selection was canceled/i.test(String(error?.message || error))) return 'cancelled'; throw error; } })()";
            var response = await browser.CorionEvaluatePromiseAsync("return " + script + ";")
                .WaitObservedAsync(TimeSpan.FromMinutes(5));
            if (!IsSameManager()) return;
            if (!response.Success) throw new InvalidOperationException(response.Message ?? "Chromium could not load this extension.");
            // Engine events refresh the manager itself. The menu reads fresh
            // profile records on its next opening; there is no guessed counter.
        }
        catch (Exception failure)
        {
            if (!IsSameManager()) return;
            CrashLog.Write("Extension folder installation did not complete", failure);
            CorionMessageBox.Show(this, failure.Message + "\n\nYou can also use Developer mode → Load unpacked in the Extensions page.",
                "Corion extensions", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        finally
        {
            activeExtensionImports.Remove(tab);
        }
    }
}
