using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Corion.Shell;

namespace Corion.CrossPlatform;

/// <summary>
/// The Corion browser shell: a tab strip, a toolbar with back/forward/reload
/// and an address bar, and a host area where each tab's AvaloniaCefBrowser
/// lives. Switching tabs just toggles browser visibility, so every tab keeps
/// its own navigation history.
/// </summary>
public sealed class MainWindow : Window
{
    private static readonly IBrush ActiveTabBrush = new SolidColorBrush(Color.Parse("#FFFFFFFF"));
    private static readonly IBrush InactiveTabBrush = new SolidColorBrush(Color.Parse("#FFDCDCDC"));

    private readonly List<BrowserTab> _tabs = new();
    private readonly List<TabStripItem> _stripItems = new();
    private readonly StackPanel _tabStripPanel = new() { Orientation = Orientation.Horizontal, Spacing = 2 };
    private readonly Grid _browserHost = new();
    private readonly TextBox _addressBar = new() { Watermark = "Enter an address", MinWidth = 200 };
    private readonly Button _backButton = new() { Content = "←" };
    private readonly Button _forwardButton = new() { Content = "→" };
    private readonly Button _reloadButton = new() { Content = "↻" };

    private BrowserTab? _activeTab;

    public MainWindow(string initialAddress = "about:blank")
    {
        Title = "Corion";
        Width = 1200;
        Height = 800;

        ToolTip.SetTip(_backButton, "Back");
        ToolTip.SetTip(_forwardButton, "Forward");
        ToolTip.SetTip(_reloadButton, "Reload");

        _backButton.Click += (_, _) => _activeTab?.GoBack();
        _forwardButton.Click += (_, _) => _activeTab?.GoForward();
        _reloadButton.Click += (_, _) => _activeTab?.Reload();
        _addressBar.KeyDown += OnAddressBarKeyDown;

        var tabStripRow = BuildTabStripRow();
        var toolbar = BuildToolbar();
        DockPanel.SetDock(tabStripRow, Dock.Top);
        DockPanel.SetDock(toolbar, Dock.Top);

        Content = new DockPanel
        {
            Children = { tabStripRow, toolbar, _browserHost }
        };

        Closed += OnClosed;
        KeyDown += OnWindowKeyDown;

        AddTab(initialAddress);
    }

    private Control BuildTabStripRow()
    {
        var addButton = new Button { Content = "+", Width = 28 };
        ToolTip.SetTip(addButton, "New tab");
        addButton.Click += (_, _) => AddTab("about:blank");

        var scroll = new ScrollViewer
        {
            Content = _tabStripPanel,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        };

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        grid.Children.Add(scroll);
        Grid.SetColumn(addButton, 1);
        grid.Children.Add(addButton);
        return grid;
    }

    private Control BuildToolbar()
    {
        var addressContainer = new Border
        {
            Child = _addressBar,
            Margin = new Thickness(4, 2, 4, 2)
        };

        var panel = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,Auto,*") };
        panel.Children.Add(_backButton);
        Grid.SetColumn(_forwardButton, 1);
        panel.Children.Add(_forwardButton);
        Grid.SetColumn(_reloadButton, 2);
        panel.Children.Add(_reloadButton);
        Grid.SetColumn(addressContainer, 3);
        panel.Children.Add(addressContainer);
        return panel;
    }

    private void OnAddressBarKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || _activeTab is null)
            return;
        _activeTab.Navigate(NormalizeAddress(_addressBar.Text));
        e.Handled = true;
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            switch (e.Key)
            {
                case Key.L:
                    _addressBar.Focus();
                    _addressBar.SelectAll();
                    e.Handled = true;
                    break;
                case Key.T:
                    AddTab("about:blank");
                    e.Handled = true;
                    break;
                case Key.W:
                    if (_activeTab is not null)
                        CloseTab(_activeTab);
                    e.Handled = true;
                    break;
            }
        }
        else if (e.KeyModifiers.HasFlag(KeyModifiers.Alt))
        {
            if (e.Key == Key.Left)
            {
                _activeTab?.GoBack();
                e.Handled = true;
            }
            else if (e.Key == Key.Right)
            {
                _activeTab?.GoForward();
                e.Handled = true;
            }
        }
    }

    private void AddTab(string address)
    {
        var tab = new BrowserTab(address);
        tab.Changed += OnTabChanged;
        _tabs.Add(tab);

        var item = new TabStripItem(tab, () => SelectTab(tab), () => CloseTab(tab));
        _stripItems.Add(item);
        _tabStripPanel.Children.Add(item.Root);

        tab.Browser.IsVisible = false;
        _browserHost.Children.Add(tab.Browser);

        SelectTab(tab);
    }

    private void CloseTab(BrowserTab tab)
    {
        var index = _tabs.IndexOf(tab);
        if (index < 0)
            return;

        var wasActive = tab == _activeTab;
        _tabs.RemoveAt(index);
        tab.Changed -= OnTabChanged;

        var item = _stripItems.First(i => i.Tab == tab);
        _stripItems.Remove(item);
        _tabStripPanel.Children.Remove(item.Root);

        _browserHost.Children.Remove(tab.Browser);
        tab.Dispose();

        if (_tabs.Count == 0)
        {
            AddTab("about:blank");
            return;
        }

        if (wasActive)
            SelectTab(_tabs[Math.Min(index, _tabs.Count - 1)]);
    }

    private void SelectTab(BrowserTab tab)
    {
        _activeTab = tab;
        foreach (var t in _tabs)
            t.Browser.IsVisible = t == tab;
        foreach (var item in _stripItems)
            item.SetActive(item.Tab == tab);

        UpdateToolbar();
        if (!_addressBar.IsFocused)
            _addressBar.Text = tab.Address;
        Title = $"{tab.Title} - Corion";
    }

    private void OnTabChanged(BrowserTab tab)
    {
        _stripItems.FirstOrDefault(i => i.Tab == tab)?.SetTitle(tab.Title);
        if (tab != _activeTab)
            return;

        UpdateToolbar();
        if (!_addressBar.IsFocused)
            _addressBar.Text = tab.Address;
        Title = $"{tab.Title} - Corion";
    }

    private void UpdateToolbar()
    {
        _backButton.IsEnabled = _activeTab?.CanGoBack == true;
        _forwardButton.IsEnabled = _activeTab?.CanGoForward == true;
        _reloadButton.IsEnabled = _activeTab is not null;
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        foreach (var tab in _tabs)
            tab.Dispose();
        _tabs.Clear();
    }

    private static string NormalizeAddress(string? input)
    {
        var text = input?.Trim() ?? string.Empty;
        return text.Length == 0 ? "about:blank" : NavigationRouter.Resolve(text) ?? "about:blank";
    }

    /// <summary>One tab strip entry: a select button (title) plus a close button.</summary>
    private sealed class TabStripItem
    {
        public TabStripItem(BrowserTab tab, Action onSelect, Action onClose)
        {
            Tab = tab;
            TitleText = new TextBlock
            {
                Text = tab.Title,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 0, 0)
            };

            var selectButton = new Button { Content = TitleText, Padding = new Thickness(0) };
            selectButton.Click += (_, _) => onSelect();

            var closeButton = new Button { Content = "×", Width = 22, Padding = new Thickness(0) };
            ToolTip.SetTip(closeButton, "Close tab");
            closeButton.Click += (_, _) => onClose();

            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            grid.Children.Add(selectButton);
            Grid.SetColumn(closeButton, 1);
            grid.Children.Add(closeButton);

            Root = new Border
            {
                Child = grid,
                Background = InactiveTabBrush,
                CornerRadius = new CornerRadius(4, 4, 0, 0),
                Margin = new Thickness(2, 2, 0, 0),
                Padding = new Thickness(2, 0, 2, 0)
            };
            SetActive(false);
        }

        public BrowserTab Tab { get; }
        public Border Root { get; }
        private TextBlock TitleText { get; }

        public void SetTitle(string title) => TitleText.Text = title;

        public void SetActive(bool active) => Root.Background = active ? ActiveTabBrush : InactiveTabBrush;
    }
}
