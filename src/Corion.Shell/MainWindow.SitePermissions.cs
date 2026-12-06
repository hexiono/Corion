using System.Windows;
using System.Windows.Controls;
using CefSharp;
using CefSharp.Enums;
using CefSharp.Wpf.HwndHost;

namespace Corion.Shell;

public partial class MainWindow
{
    private readonly SemaphoreSlim permissionPromptGate = new(1, 1);
    private async Task<PermissionPromptAnswer> PromptPermissionAsync(string top, string requester, SitePermission[] permissions, CancellationToken token)
    {
        await permissionPromptGate.WaitAsync(token);
        try
        {
            return await Dispatcher.InvokeAsync(() =>
            {
                if (closed || token.IsCancellationRequested) return PermissionPromptAnswer.BlockOnce;
                // 5.0 The new age: Corion's own question window (site name, icons, Allow / Block / Never).
                var view = new PermissionAskWindow(this, top, requester, permissions);
                using var registration = token.Register(() => Dispatcher.BeginInvoke(new Action(() => { if (!view.Retired) view.Close(); })));
                view.ShowDialog(); var answer = view.Answer;
                return token.IsCancellationRequested && answer == PermissionPromptAnswer.AllowOnce ? PermissionPromptAnswer.BlockOnce : answer;
            });
        }
        finally { permissionPromptGate.Release(); }
    }
    private CorionPermissionHandler CreatePermissionHandler(TabWebBrowser browser, TabSession session, BrowserPurpose purpose = BrowserPurpose.Tab) =>
        new(services.SitePermissions, session.IsPrivate ? session.SessionId : null, purpose, PromptPermissionAsync, () => browser.NativeNavigationVersion);
    private void OpenSitePermissions() => OpenSitePermissions(null);
    private async void OpenSitePermissions(string? selectedOrigin)
    {
        var tab = activeTab; var origin = selectedOrigin ?? SitePermissionStore.Origin(tab?.Address);
        if (tab is null || origin is null) { OpenSitePermissionIndex(); return; }
        var browser = tab.Browser; var scope = tab.IsPrivate ? tab.Session.SessionId : null;
        IReadOnlyList<SitePermissionRule> rules;
        try { rules = await Task.Run(() => services.SitePermissions.List(scope)); }
        catch (Exception error) { CorionMessageBox.Show("Site permissions could not be read. " + error.Message, "Corion", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
        if (closed || !IsCurrentBrowser(tab, browser)) return;
        void Check() { if (!IsCurrentBrowser(tab, browser) || selectedOrigin is null && SitePermissionStore.Origin(tab.Address) != origin) throw new InvalidOperationException("The page changed. Open Site permissions again."); }
        var requesters = rules.Where(r => r.TopOrigin == origin).Select(r => r.RequestingOrigin).Append(origin).Distinct().ToArray();
        // 5.0 The new age: one card per permission, Ask / Allow / Block saved on click.
        // The tab's icon only belongs to the tab's own site (the index can open another site's permissions).
        var view = new PermissionReviewWindow(this, origin, selectedOrigin is null || SitePermissionStore.Origin(tab.Address) == origin ? tab.Favicon : null, scope is not null, rules,
            async (requesting, capability, decision) =>
            {
                Check();
                await Task.Run(() => services.SitePermissions.Set(origin, requesting, capability, decision, scope));
                await ResetChromiumPermission(tab, requesting, origin, capability);
            },
            async () =>
            {
                Check();
                await Task.Run(() => services.SitePermissions.Reset(origin, scope));
                foreach (var requester in requesters) foreach (var capability in Enum.GetValues<SitePermission>()) await ResetChromiumPermission(tab, requester, origin, capability);
            });
        view.Show();
    }
    private static Task ResetChromiumPermission(BrowserTab tab, string requesting, string top, SitePermission capability) => Cef.UIThreadTaskFactory.StartNew(() =>
    {
        if (tab.Session.Context.IsDisposed) return;
        var name = capability switch { SitePermission.Camera => "MediaStreamCamera", SitePermission.Microphone => "MediaStreamMic", SitePermission.Location => "Geolocation", _ => "Notifications" };
        if (!Enum.TryParse<ContentSettingTypes>(name, out var type)) throw new NotSupportedException("Chromium reset API does not expose " + name);
        tab.Session.Context.SetContentSetting(requesting, top, type, ContentSettingValues.Default);
    });
}
