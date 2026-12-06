using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CefSharp;
using CefSharp.Wpf.HwndHost;

namespace Corion.Shell;

public partial class MainWindow
{
    private readonly LoginVault loginVault;
    private bool loginEditorOpen;

    private void InitializeLogins() => loginVault.Changed += LoginsChanged;

    private void LoginsChanged()
    {
        if (closed) return;
        foreach (var tab in tabs.ToArray()) SendSettingsSnapshot(tab, includeLogins: true);
    }

    private bool CanUseLogins(BrowserTab tab, ChromiumWebBrowser browser) =>
        !closed && !clearingBrowsingData && !tab.IsPrivate && !tab.IsBurning && tab.BurnError is null &&
        IsCurrentBrowser(tab, browser) && LoginVault.Origin(browser.Address) is not null;

    private void InstallLoginObserver(BrowserTab tab, ChromiumWebBrowser browser, string loadedAddress)
    {
        if (!CanUseLogins(tab, browser) || !settings.Current.AskToSaveLogins ||
            LoginVault.Origin(browser.Address) != LoginVault.Origin(loadedAddress) || !browser.CorionCanRunScripts()) return;
        browser.ExecuteScriptAsync(LoginPageScripts.Observe);
    }

    private void ReceiveLoginSubmission(BrowserTab tab, ChromiumWebBrowser browser, string frameAddress,
        IDictionary<string, object> message)
    {
        if (tab.IsPrivate || !settings.Current.AskToSaveLogins || LoginVault.Origin(frameAddress) is not { } origin ||
            !message.TryGetValue("username", out var accountValue) || accountValue is not string username || username.Length > 512 ||
            !message.TryGetValue("password", out var secretValue) || secretValue is not string password || password.Length > 4096) return;
        QueueUi(() =>
        {
            if (!CanUseLogins(tab, browser) || !settings.Current.AskToSaveLogins || activeTab != tab ||
                LoginVault.Origin(browser.Address) != origin) return;
            if (!string.IsNullOrWhiteSpace(username))
            {
                tab.LoginUsername = username;
                tab.LoginUsernameOrigin = origin;
                tab.LoginUsernameAt = DateTime.UtcNow;
            }
            if (password.Length == 0 || loginEditorOpen || DateTime.UtcNow - tab.LastLoginOffer < TimeSpan.FromSeconds(10)) return;
            if (username.Length == 0 && tab.LoginUsernameOrigin == origin && DateTime.UtcNow - tab.LoginUsernameAt < TimeSpan.FromMinutes(5))
                username = tab.LoginUsername ?? string.Empty;
            tab.LastLoginOffer = DateTime.UtcNow;
            ShowLoginEditor(origin, username, password, lockSite: true);
        });
    }

    private void ShowLoginEditor(string origin = "", string username = "", string password = "", bool lockSite = false,
        bool lockUsername = false)
    {
        if (closed || loginEditorOpen || clearingBrowsingData) return;
        CloseAllPopups();
        loginEditorOpen = true;
        try
        {
            var editor = new LoginEditorWindow(origin, username, password, lockSite,
                (site, account, secret) => loginVault.Save(site, account, secret)) { Owner = this };
            editor.UsernameBox.IsReadOnly = lockUsername;
            if (lockUsername) { editor.Title = "Update password — Corion"; editor.Heading.Text = "Update saved password"; }
            editor.ShowDialog();
        }
        finally { loginEditorOpen = false; }
    }

    private void AddLoginManually() => ShowLoginEditor();

    private void EditSavedLogin(string id)
    {
        var entry = loginVault.Summaries.FirstOrDefault(item => item.Id == id) ??
            throw new ArgumentException("This saved login no longer exists.");
        var password = loginVault.ReadPassword(entry.Id);
        ShowLoginEditor(entry.Origin, entry.Username, password, lockSite: true, lockUsername: true);
    }

    private async void SaveCurrentLogin()
    {
        if (activeTab is not { } tab || !CanUseLogins(tab, tab.Browser) || loginEditorOpen) return;
        var browser = tab.Browser;
        var origin = LoginVault.Origin(browser.Address)!;
        var username = tab.LoginUsernameOrigin == origin && DateTime.UtcNow - tab.LoginUsernameAt < TimeSpan.FromMinutes(5)
            ? tab.LoginUsername ?? string.Empty : string.Empty;
        var password = string.Empty;
        try
        {
            var result = await browser.CorionEvaluateAsync(LoginPageScripts.Read, timeout: TimeSpan.FromSeconds(2));
            if (!CanUseLogins(tab, browser) || activeTab != tab || LoginVault.Origin(browser.Address) != origin) return;
            if (result.Success && result.Result is string json)
            {
                using var value = JsonDocument.Parse(json);
                if (value.RootElement.GetProperty("origin").GetString() != origin) return;
                if (value.RootElement.GetProperty("username").GetString() is { Length: > 0 and <= 512 } account) username = account;
                if (value.RootElement.GetProperty("password").GetString() is { Length: <= 4096 } secret) password = secret;
            }
            ShowLoginEditor(origin, username, password, lockSite: true);
        }
        catch { ShowLoginError("Corion could not read this login form. Use Settings → Search History → Saved Logins to add it manually."); }
    }

    private async void FillSavedLogin(BrowserTab tab, LoginSummary entry)
    {
        var browser = tab.Browser;
        if (activeTab != tab || !CanUseLogins(tab, browser) || LoginVault.Origin(browser.Address) != entry.Origin) return;
        CloseAllPopups();
        try
        {
            var secret = loginVault.ReadPassword(entry.Id);
            var script = "(" + LoginPageScripts.FillFunction + ")(" + JsonSerializer.Serialize(entry.Origin) + "," +
                JsonSerializer.Serialize(entry.Username) + "," + JsonSerializer.Serialize(secret) + ");";
            if (!CanUseLogins(tab, browser) || LoginVault.Origin(browser.Address) != entry.Origin) return;
            var result = await browser.CorionEvaluateAsync(script, timeout: TimeSpan.FromSeconds(2));
            if (!CanUseLogins(tab, browser) || activeTab != tab || LoginVault.Origin(browser.Address) != entry.Origin) return;
            if (!result.Success || result.Result is not true)
                ShowLoginError("No supported login fields were found. Open the site's sign-in page and try again.");
            else browser.Focus();
        }
        catch { ShowLoginError("The saved login could not be filled. Check Saved Logins in Settings."); }
    }

    private void OpenLoginMenu(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { Style = (Style)FindResource("AppMenuStyle"), MinWidth = 300, MaxWidth = 380, MaxHeight = 460 }; // UI preview: same look as the ≡ menu
        var title = LoginMenuRow("Saved logins", "KeyGlyph"); title.IsEnabled = false; title.Opacity = .9; title.FontWeight = FontWeights.SemiBold;
        menu.Items.Add(title);
        // Exit before origin matching, summaries or password access. The normal
        // vault and its management route never enter a private flyout.
        if (activeTab?.IsPrivate == true || IsPrivateWindow)
        {
            var notice = LoginMenuRow("Saved logins don't load in a private session to avoid cookies/loggers stealing your data.");
            notice.IsEnabled = false; notice.Opacity = .85; menu.Items.Add(notice);
            OpenMenu(PasswordsButton, menu); return;
        }
        if (activeTab is { } tab && CanUseLogins(tab, tab.Browser))
        {
            var origin = LoginVault.Origin(tab.Browser.Address)!;
            var entries = loginVault.Summaries.Where(item => item.Origin == origin).ToArray();
            var host = LoginMenuRow(new Uri(origin).Authority); host.IsEnabled = false; host.Opacity = .7;
            menu.Items.Add(host); menu.Items.Add(new Separator { Style = (Style)FindResource("AppMenuSeparatorStyle") });
            foreach (var entry in entries)
            {
                var item = LoginMenuRow(entry.Username, "KeyGlyph", "Fill saved account");
                item.Click += (_, _) => FillSavedLogin(tab, entry);
                menu.Items.Add(item);
            }
            if (entries.Length == 0)
            { var empty = LoginMenuRow("No saved accounts for this site"); empty.IsEnabled = false; menu.Items.Add(empty); }
            var pay = LoginMenuRow("Pay with a saved card…", "KeyGlyph", "Opens your vault first"); pay.Click += (_, _) => PayWithCard(tab); menu.Items.Add(pay);
            var save = LoginMenuRow("Save this login…", "PlusGlyph"); save.Click += (_, _) => SaveCurrentLogin(); menu.Items.Add(save);
        }
        else
        {
            var hint = LoginMenuRow(activeTab?.IsPrivate == true ? "Saved logins are off in private tabs" : "Open an HTTPS sign-in page to save or fill");
            hint.IsEnabled = false; hint.Opacity = .7; menu.Items.Add(hint);
        }
        menu.Items.Add(new Separator { Style = (Style)FindResource("AppMenuSeparatorStyle") });
        var import = LoginMenuRow("Bring logins from another browser…", "PlusGlyph"); import.Click += (_, _) => OpenLoginImport(); menu.Items.Add(import);
        var manage = LoginMenuRow("Manage saved logins", "SettingsGlyph"); manage.Click += (_, _) => OpenSettingsTab("logins"); menu.Items.Add(manage);
        var cards = LoginMenuRow("Payment cards", "SettingsGlyph"); cards.Click += (_, _) => OpenSettingsTab("payments"); menu.Items.Add(cards);
        OpenMenu(PasswordsButton, menu);
    }

    private MenuItem LoginMenuRow(string text, string? glyph = null, string? detail = null)
    {
        // UI preview: app-menu rows (icon column from the style, rounded hover) instead of the old tab-menu rows.
        var row = new Grid();
        System.Windows.Shapes.Path? icon = null;
        if (glyph is not null && TryFindResource(glyph) is Geometry geometry)
        {
            icon = new System.Windows.Shapes.Path { Data = geometry, Width = 16, Height = 16, Stretch = Stretch.Uniform,
                StrokeThickness = 1.4, VerticalAlignment = VerticalAlignment.Center };
            icon.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "ChromeSecondaryText");
        }
        var labels = new StackPanel { MaxWidth = 258 };
        labels.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 258 });
        if (detail is not null)
        {
            var secondary = new TextBlock { Text = detail, FontSize = 11, Margin = new Thickness(0, 3, 0, 0) };
            secondary.SetResourceReference(TextBlock.ForegroundProperty, "ChromeMutedText"); labels.Children.Add(secondary);
        }
        row.Children.Add(labels);
        var item = new MenuItem { Header = row, Icon = icon, Style = (Style)FindResource("AppMenuItemStyle") };
        System.Windows.Automation.AutomationProperties.SetName(item, detail is null ? text : text + ", " + detail);
        return item;
    }

    private void ShowLoginError(string message) => ShowPlayerNotice("Saved logins", message); // installer-style notice
}
