using System.Runtime.InteropServices;
using System.Windows;
using CefSharp;
using CefSharp.Handler;

namespace Corion.Shell;

public partial class MainWindow
{
    private static string FactCheckPageAddress => new Uri(System.IO.Path.Combine(AppContext.BaseDirectory, "Pages", "factcheck.html")).AbsoluteUri;
    private static string EnginesPageAddress => new Uri(System.IO.Path.Combine(AppContext.BaseDirectory, "Pages", "engines.html")).AbsoluteUri;

    private bool CopyBrowserToolText(string text)
    {
        try { Clipboard.SetText(text); ShowNotice("Copied", NoticeCopyGlyph); return true; }
        catch (ExternalException)
        {
            CorionMessageBox.Show(this, "The clipboard is busy. Try copying again.", "Corion",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return false;
        }
    }

    // One handler owns all Corion additions; retain Chromium's standard page/link actions.
    private sealed class PageContextMenuHandler(MainWindow owner, BrowserTab tab,
        Action<BrowserTab> inspect, Action<BrowserTab> panel) : ContextMenuHandler
    {
        private const CefMenuCommand CopyCleanLink = (CefMenuCommand)26501;
        private const CefMenuCommand InspectPage = (CefMenuCommand)26502;
        private const CefMenuCommand OpenPanel = (CefMenuCommand)26503;
        private const CefMenuCommand SharePhone = (CefMenuCommand)26504;
        private const CefMenuCommand AddStudyNote = (CefMenuCommand)26505;
        private const CefMenuCommand RescueForm = (CefMenuCommand)26506;
        private const CefMenuCommand WatchRegion = (CefMenuCommand)26507;
        private const CefMenuCommand FloatingPlayer = (CefMenuCommand)26508;
        private const CefMenuCommand FactCheck = (CefMenuCommand)26509;
        private const CefMenuCommand ScreenshotVisible = (CefMenuCommand)26510;
        private const CefMenuCommand ScreenshotFull = (CefMenuCommand)26511;
        private const CefMenuCommand CustomizeStart = (CefMenuCommand)26512;
        private const CefMenuCommand HuntThis = (CefMenuCommand)26513;
        // Chrome-runtime items that bypass Corion: its web search used Chromium's own engine (Google),
        // "View page source" and "Inspect" opened raw Chromium windows. Corion runs search and source itself
        // and has its own Inspect, so Chromium's Inspect is removed.
        private const CefMenuCommand ChromeSearchWebFor = (CefMenuCommand)50191;
        private const CefMenuCommand ChromeInspectElement = (CefMenuCommand)50162;
        private const CefMenuCommand ChromeViewSource = (CefMenuCommand)35002;

        protected override void OnBeforeContextMenu(IWebBrowser chromiumWebBrowser, IBrowser browser, IFrame frame,
            IContextMenuParams parameters, IMenuModel model)
        {
            if (browser.IsPopup) return; // popup windows keep Chromium's own menu; Corion's items act on the tab
            if (owner.IsStartPage(parameters.PageUrl))
            {
                model.Remove(CefMenuCommand.Reload);
                model.Remove(CefMenuCommand.ReloadNoCache);
                // The start page has no Customize button any more; its quick-link panel opens from here.
                if (owner.IsNormalStartPage(parameters.PageUrl) && !tab.IsPrivate && string.IsNullOrWhiteSpace(parameters.LinkUrl) && !parameters.IsEditable)
                    model.InsertItemAt(0, CustomizeStart, UiText.T("Customize start page"));
            }
            model.Remove(ChromeInspectElement);
            if (model.GetIndexOf(ChromeSearchWebFor) >= 0)
                model.SetLabel(ChromeSearchWebFor, SearchLabel(owner.settings.Current.SearchEndpoint, parameters.SelectionText));
            var address = string.IsNullOrWhiteSpace(parameters.LinkUrl) ? parameters.PageUrl : parameters.LinkUrl;
            model.AddSeparator();
            if (CleanLink.TryClean(address, out _))
                model.AddItem(CopyCleanLink, UiText.T(string.IsNullOrWhiteSpace(parameters.LinkUrl) ? "Copy clean page link" : "Copy clean link"));
            model.AddItem(InspectPage, UiText.T("Inspect in Corion"));
            if (string.IsNullOrEmpty(parameters.SelectionText) && !parameters.IsEditable)
            {
                model.AddItem(ScreenshotVisible, UiText.T("Screenshot visible area"));
                model.AddItem(ScreenshotFull, UiText.T("Screenshot full page"));
            }
            if (frame.IsMain && parameters.IsEditable && parameters.PageUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && !tab.IsPrivate)
                model.AddItem(RescueForm, "Form rescue: enable / stop saving this field");
            if (frame.IsMain && !parameters.IsEditable && parameters.SelectionText.Length is > 0 and <= PageAnnotationStore.MaximumQuote &&
                PageAnnotationStore.TryAddress(parameters.PageUrl, out _))
            {
                model.AddItem(AddStudyNote, UiText.T("Add study note"));
                if (!tab.IsPrivate) model.AddItem(WatchRegion, UiText.T("Watch this region…"));
            }
            if (!parameters.IsEditable && FactCheckRequest.IsEligible(parameters.SelectionText))
                model.AddItem(FactCheck, UiText.T("Fact check this"));
            if (owner.settings.Current.AiHunting && !tab.IsPrivate && !parameters.IsEditable && FactCheckRequest.IsEligible(parameters.SelectionText))
                model.AddItem(HuntThis, UiText.T("Hunt this with AI"));
            if (Uri.TryCreate(parameters.PageUrl, UriKind.Absolute, out var page) && page.Scheme is "http" or "https")
            {
                model.AddItem(OpenPanel, UiText.T("Open page in website panel"));
                model.AddItem(SharePhone, UiText.T("Share page to phone…"));
                model.AddItem(FloatingPlayer, UiText.T("Open floating media player…"));
            }
        }

        // UI preview: Corion draws the menu itself (app-menu style) from Chromium's model; the pick goes back through the callback.
        protected override bool RunContextMenu(IWebBrowser chromiumWebBrowser, IBrowser browser, IFrame frame,
            IContextMenuParams parameters, IMenuModel model, IRunContextMenuCallback callback)
        {
            if (browser.IsPopup) return false;
            IReadOnlyList<PageMenuEntry> entries;
            try { entries = ReadPageMenu(model); }
            catch (Exception error) { CrashLog.Write("Page menu model could not be read", error); return false; }
            if (entries.Count == 0) return false;
            var answered = 0;
            void Continue(CefMenuCommand command) { if (Interlocked.Exchange(ref answered, 1) == 0) callback.Continue(command, CefEventFlags.None); }
            void Cancel() { if (Interlocked.Exchange(ref answered, 1) == 0) callback.Cancel(); }
            try
            {
                owner.Dispatcher.BeginInvoke(() =>
                {
                    if (owner.closed || tab.BrowserClosing || tab.IsBurning) { Cancel(); return; }
                    owner.ShowPageMenu(entries, Continue, Cancel);
                });
            }
            catch (Exception error) { CrashLog.Write("Page menu could not be queued", error); Cancel(); }
            return true;
        }

        /// <summary>"Search Brave for “price”", shortened like Chromium's own label.</summary>
        private static string SearchLabel(string endpoint, string? selection)
        {
            var name = NavigationRouter.SearchProviderName(endpoint);
            var text = string.Join(' ', (selection ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            if (text.Length > 32) text = text[..32].TrimEnd() + "…";
            var label = name == "your search provider" ? "Search the web for “" + text + "”" : "Search " + name + " for “" + text + "”";
            return label.Replace("&", "&&", StringComparison.Ordinal);
        }

        protected override bool OnContextMenuCommand(IWebBrowser chromiumWebBrowser, IBrowser browser, IFrame frame,
            IContextMenuParams parameters, CefMenuCommand commandId, CefEventFlags eventFlags)
        {
            if (browser.IsPopup) return false;
            if (commandId is CefMenuCommand.Reload or CefMenuCommand.ReloadNoCache && owner.IsStartPage(parameters.PageUrl)) return true;
            if (commandId is ChromeSearchWebFor or ChromeViewSource)
            {
                var text = parameters.SelectionText ?? "";
                var pageUrl = parameters.PageUrl;
                var search = commandId == ChromeSearchWebFor;
                owner.QueueUi(() =>
                {
                    if (owner.closed || tab.BrowserClosing || tab.IsBurning) return;
                    if (search)
                    {
                        if (string.IsNullOrWhiteSpace(text)) return;
                        owner.AddTab(owner.settings.Current.SearchEndpoint.Replace("{query}", Uri.EscapeDataString(text.Trim()), StringComparison.Ordinal), isPrivate: tab.IsPrivate);
                    }
                    else if (Uri.TryCreate(pageUrl, UriKind.Absolute, out var source) && source.Scheme is "http" or "https")
                        owner.AddTab("view-source:" + source.AbsoluteUri, isPrivate: tab.IsPrivate);
                });
                return true;
            }
            if (commandId is not (CopyCleanLink or InspectPage or OpenPanel or SharePhone or AddStudyNote or RescueForm or WatchRegion or FloatingPlayer or FactCheck or ScreenshotVisible or ScreenshotFull or CustomizeStart or HuntThis)) return false;
            // Native parameter wrappers are only valid during the callback.
            var address = string.IsNullOrWhiteSpace(parameters.LinkUrl) ? parameters.PageUrl : parameters.LinkUrl;
            var observedPage = owner.services.Documents.CurrentPage(tab.Session.SessionId);
            var selectedText = parameters.SelectionText;
            var eligibleSelection = frame.IsMain && !parameters.IsEditable && selectedText.Length is > 0 and <= PageAnnotationStore.MaximumQuote &&
                PageAnnotationStore.TryAddress(parameters.PageUrl, out _);
            owner.QueueUi(() =>
            {
                if (owner.closed || tab.BrowserClosing || tab.IsBurning || !ReferenceEquals(tab.Browser, chromiumWebBrowser) ||
                    !owner.IsCurrentBrowser(tab, tab.Browser)) return;
                if (commandId == CustomizeStart) owner.ExecuteDashboardScript(tab, "window.corionDashboard?.openHomepageCustomization();");
                else if (commandId is ScreenshotVisible or ScreenshotFull) owner.TakeScreenshot(commandId == ScreenshotFull);
                else if (commandId == HuntThis)
                { if (!tab.IsPrivate && FactCheckRequest.IsEligible(selectedText)) owner.OpenAiHunting("#about=" + Uri.EscapeDataString(selectedText)); }
                else if (commandId == FactCheck)
                { if (FactCheckRequest.IsEligible(selectedText)) owner.AddTab(FactCheckRequest.Address(FactCheckPageAddress, selectedText), isPrivate: tab.IsPrivate); }
                else if (commandId == AddStudyNote)
                { if (eligibleSelection && observedPage is not null && owner.IsCurrent(observedPage)) owner.AddSelectedPageNote(tab, observedPage, selectedText); }
                else if (commandId == RescueForm)
                { if (observedPage is not null && owner.IsCurrent(observedPage)) owner.EnableSelectedFormRescue(tab); }
                else if (commandId == WatchRegion)
                { if (eligibleSelection && observedPage is not null && owner.IsCurrent(observedPage)) owner.AddSelectedWatch(tab, observedPage, selectedText); }
                else if (commandId == CopyCleanLink)
                {
                    if (CleanLink.TryClean(address, out var cleaned)) owner.CopyBrowserToolText(cleaned);
                }
                else if (commandId == SharePhone)
                { if (observedPage is not null && owner.IsCurrent(observedPage)) owner.SharePageToPhone(tab); }
                else if (commandId == InspectPage) inspect(tab);
                else if (commandId == FloatingPlayer)
                { if (observedPage is not null && owner.IsCurrent(observedPage)) owner.OpenFloatingPlayer(tab); }
                else panel(tab);
            });
            return true;
        }
    }
}
