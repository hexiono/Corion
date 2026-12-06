using System.Windows;
using CefSharp.Wpf.HwndHost;

namespace Corion.Shell;

public partial class MainWindow
{
    internal void RestoreStudyToolFocus(System.Windows.IInputElement? opener)
    {
        if (closed || !IsVisible) return;
#if DEBUG
        if (testRendering) return; // checks never take the keyboard
#endif
        Activate();
        if (opener is UIElement { IsVisible:true, IsEnabled:true } element && Window.GetWindow(element) == this &&
            (element is not ChromiumWebBrowser web || !web.IsDisposed)) { element.Focus(); return; }
        if (activeTab is { IsDormant:false, BrowserClosing:false } tab && !tab.Browser.IsDisposed) tab.Browser.Focus();
        else AddressBar.Focus();
    }
    private void ReceiveStudyToolsMessage(BrowserTab tab, ChromiumWebBrowser browser, IDictionary<string, object> message)
    {
        if (!message.TryGetValue("documentId", out var doc) || doc is not string document ||
            !message.TryGetValue("requestId", out var id) || id is not string request || request.Length is 0 or > 64 ||
            !message.TryGetValue("key", out var value) || value is not string key) return;
        QueueUi(() =>
        {
            if (!IsCurrentBrowser(tab, browser) || tab.SettingsDocumentId != document || !IsSettingsPage(browser.Address) || activeTab != tab) return;
            try
            {
                if (tab.IsPrivate || clearingBrowsingData) throw new InvalidOperationException("Open normal Settings to manage profile tools.");
                switch (key)
                {
                    case "permissions": OpenSitePermissionIndex(); break;
                    case "drafts": OpenFormDrafts(); break;
                    case "rules": OpenDownloadRules(); break;
                    case "watches": OpenWatchInbox(); break;
                    case "export": OpenResearchExport(); break;
                    case "appearance": OpenAppearanceEditor(); break;
                    case "palette": OpenCommandPalette(); break;
                    case "library": OpenUnifiedLibrary(); break;
                    case "workspaces": OpenWorkspaces(); break;
                    case "reading": OpenReadingLibrary(); break;
                    case "setup": OpenBrowserSetup(); break;
                    case "backup": OpenProfileBackup(); break;
                    case "health": OpenPerformancePanel(); break;
                    case "seenlook": NewTags.MarkSeen(settings, "look"); SendSettingsSnapshot(tab, request, notice: "Saved"); return;
                    case "seenhunting": NewTags.MarkSeen(settings, "hunting"); SendSettingsSnapshot(tab, request, notice: "Saved"); return;
                    case "peek": OpenSidePeek(show: true); SendSettingsSnapshot(tab, request, notice: "Saved"); return;
                    case "hunting": OpenAiHunting(); SendSettingsSnapshot(tab, request, notice: "Saved"); return;
                    case "whatsnew": SendSettingsSnapshot(tab, request, notice: "Saved"); ShowReleaseLog(); return;
                    case "huntinglevel": OpenAiHunting("#level"); SendSettingsSnapshot(tab, request, notice: "Saved"); return;
                    case "automaticupdates": OpenBrowserUpdates(); break;
                    default: return;
                }
                SendSettingsSnapshot(tab, request, notice: "Tool opened in a native window.");
            }
            catch (Exception error) { SendSettingsSnapshot(tab, request, error.Message); }
        });
    }
    private void OpenPermissionsFromAddress(object sender, RoutedEventArgs e) => OpenSiteControls();
    private async void OpenSitePermissionIndex()
    {
        if (IsPrivateWindow || activeTab?.IsPrivate == true) return;
        var view = new StudyToolWindow(this, "Website permission library", "Choose an exact site origin to manage camera, microphone, location and notification decisions. Existing capture stops after a reload."); view.Show();
        try
        {
            var records = await Task.Run(() => services.SitePermissions.List(null), view.Lifetime.Token);
            if (view.Retired) return;
            var origins = records.Select(r => r.TopOrigin).Distinct().Order().ToArray();
            var selected = view.Choice("Saved site", origins, origins.FirstOrDefault() ?? "");
            var address = view.Input("Or enter website address", "", 8192);
            view.Body.Children.Add(view.Button("Manage selected site", () =>
            {
                var origin = SitePermissionStore.Origin(address.Text.Trim()) ?? selected.SelectedItem as string;
                if (origin is null) throw new ArgumentException("Enter a full https:// website address.");
                OpenSitePermissions(origin); return Task.CompletedTask;
            }));
            view.Status.Text = origins.Length + " sites with explicit saved rules. Others ask by default.";
        }
        catch (Exception error) { if (!view.Retired) view.Status.Text = error.Message; }
    }
}
