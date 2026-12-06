using System.Text.Json;
using System.Windows;
using CefSharp;
using CefSharp.Wpf.HwndHost;

namespace Corion.Shell;

public partial class MainWindow
{
    private sealed record DraftCapture(PageIdentity Page, DraftFieldKey Key, string Token, int Generation, long Version) { internal int Retired; }
    private readonly Dictionary<BrowserTab, DraftCapture> draftCaptures = [];
    private const string EligibleDraftField = "e instanceof HTMLTextAreaElement && e.isConnected && e.getClientRects().length>0 && !e.disabled && !e.readOnly && e.autocomplete!=='off' && e.form?.autocomplete!=='off' && !/password|card|credit|cvv|otp|token|secret|ssn/i.test(e.name+' '+e.id+' '+e.autocomplete) && document.querySelectorAll('textarea').length<=200 && [...document.querySelectorAll('textarea')].filter(x=>(x.id||x.name)===(e.id||e.name)).length===1";
    private async void EnableSelectedFormRescue(BrowserTab tab)
    {
        try
        {
        var page = CurrentPage(tab.Session.SessionId);
        if (page is null || tab.IsPrivate || !page.Address.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || !PageAnnotationStore.TryAddress(page.Address, out _)) return;
        if (draftCaptures.Remove(tab, out var previous))
        {
            Interlocked.Exchange(ref previous.Retired, 1);
            tab.Browser.ExecuteScriptAsync("window.__corionDraftStop?.();");
            var old = await Task.Run(services.FormDrafts.List); foreach (var item in old.Where(d => d.Key == previous.Key)) await Task.Run(() => services.FormDrafts.Delete(item.Id, services.FormDrafts.Generation));
            return;
        }
        if (CorionMessageBox.Show(this, "Save text only from this selected HTTPS textarea, encrypted locally for seven days? Do not enable this for passwords, payment data or sensitive personal prose. Corion cannot recognize every sensitive sentence.", "Enable form rescue", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        var browser = tab.Browser; var version = ((TabWebBrowser)browser).NativeNavigationVersion; var token = Guid.NewGuid().ToString("N");
        var result = await browser.CorionEvaluateAsync("(() => { const e=document.activeElement; if(!(e instanceof HTMLTextAreaElement)||!e.isConnected||!e.getClientRects().length||e.disabled||e.readOnly||e.autocomplete==='off'||/password|card|credit|cvv|otp|token|secret|ssn/i.test(e.name+' '+e.id+' '+e.autocomplete)) return null; const id=(e.id||e.name); if(!id||id.length>160||[...document.querySelectorAll('textarea')].filter(x=>(x.id||x.name)===id).length!==1||document.querySelectorAll('textarea').length>200) return null; return id; })();");
        if (!IsCurrent(page) || !IsCurrentBrowser(tab, browser) || version != ((TabWebBrowser)browser).NativeNavigationVersion || result.Result is not string field) return;
        var capture = new DraftCapture(page, new(page.Address, field), token, services.FormDrafts.Generation, version); draftCaptures[tab] = capture;
        browser.ExecuteScriptAsync("(() => { const e=document.activeElement; const field=" + JsonSerializer.Serialize(field) + ", token=" + JsonSerializer.Serialize(token) + "; if(!(" + EligibleDraftField + ")||(e.id||e.name)!==field)return; window.__corionDraftStop?.(); let timer; const address=location.href, oldTitle=e.getAttribute('title'); const send=()=>{if(!(" + EligibleDraftField + ")||(e.id||e.name)!==field||location.href!==address||e.value.length<30||e.value.length>20000)return; CefSharp.PostMessage({type:'corion.draft.capture',token,text:e.value});}; const input=()=>{clearTimeout(timer);timer=setTimeout(send,1000);}; e.addEventListener('input',input); e.setAttribute('data-corion-draft','saving');e.setAttribute('title','Corion form rescue enabled. Use the page menu to stop saving this field.'); window.__corionDraftStop=()=>{clearTimeout(timer);e.removeEventListener('input',input);e.removeAttribute('data-corion-draft');if(oldTitle===null)e.removeAttribute('title');else e.setAttribute('title',oldTitle);}; addEventListener('pagehide',window.__corionDraftStop,{once:true});input(); })();");
            }
        catch (Exception error) { CrashLog.Write("Form rescue", error); if (!closed) CorionMessageBox.Show(this, error.Message, "Form rescue"); }
    }
    private void ReceiveDraftMessage(BrowserTab tab, ChromiumWebBrowser browser, IDictionary<string, object> message)
    {
        var token = message.TryGetValue("token", out var t) ? t as string : null; var text = message.TryGetValue("text", out var v) ? v as string : null;
        if (text is not { Length: >= 30 and <= 20000 }) return;
        QueueUi(async () =>
        {
            if (tab.IsPrivate || !draftCaptures.TryGetValue(tab, out var capture) || capture.Token != token || !IsCurrent(capture.Page) || !IsCurrentBrowser(tab, browser)) return;
            var documentBrowser = (TabWebBrowser)browser;
            try
            {
                await Task.Run(() => services.FormDrafts.Save(new(Guid.NewGuid().ToString("N"), capture.Key, text, DateTimeOffset.UtcNow), capture.Generation,
                    () => Volatile.Read(ref capture.Retired) == 0 && services.Documents.IsCurrent(capture.Page, capture.Version) && documentBrowser.NativeNavigationVersion == capture.Version));
            }
            catch (Exception error) { if (!closed && IsCurrent(capture.Page)) settingsPageNotice = "Form draft save failed: " + error.Message; }
        });
    }
    private async void OpenFormDrafts()
    {
        if (IsPrivateWindow || activeTab?.IsPrivate == true) return;
        var view = new StudyToolWindow(this, "Form rescue", "Off until you enable a selected HTTPS textarea in its right-click menu. Drafts are encrypted for this Windows user, expire after seven days and are never uploaded."); view.Show();
        try
        {
            var generation = services.FormDrafts.Generation; var removal = services.FormDrafts.RemovalRevision; var drafts = await Task.Run(services.FormDrafts.List, view.Lifetime.Token);
            if (view.Retired || generation != services.FormDrafts.Generation) return;
            bool CurrentDrafts() => generation == services.FormDrafts.Generation && removal == services.FormDrafts.RemovalRevision;
            view.Guard(CurrentDrafts);
            foreach (var draft in drafts)
            {
                view.Body.Children.Add(view.Label(new Uri(draft.Key.PageAddress).IdnHost + " · " + draft.Key.FieldIdentifier + " · " + draft.SavedAt.ToLocalTime().ToString("g")));
                var preview = view.Input("Saved draft", draft.Text, 20000, true); preview.IsReadOnly = true;
                view.Body.Children.Add(view.Button("Copy draft", () => { if (!CurrentDrafts() || draft.SavedAt < DateTimeOffset.UtcNow.AddDays(-7)) throw new InvalidOperationException("Draft was removed or expired."); CopyBrowserToolText(draft.Text); return Task.CompletedTask; }));
                view.Body.Children.Add(view.Button("Restore into selected matching field…", async () =>
                {
                    var tab = activeTab; var page = tab is null ? null : CurrentPage(tab.Session.SessionId);
                    if (tab is null || page is null || tab.IsPrivate || page.Address != draft.Key.PageAddress || !CurrentDrafts() || draft.SavedAt < DateTimeOffset.UtcNow.AddDays(-7)) throw new InvalidOperationException("Select the same HTTPS page and its matching textarea first.");
                    var script = "(() => {const e=document.activeElement;return (" + EligibleDraftField + ") && e.value.length<=20000 && (e.id||e.name)===" + JsonSerializer.Serialize(draft.Key.FieldIdentifier) + " ? e.value : null;})();";
                    var current = await tab.Browser.CorionEvaluateAsync(script);
                    if (!IsCurrent(page) || current.Result is not string existing) throw new InvalidOperationException("The selected field no longer matches.");
                    var review = new StudyToolWindow(this, "Restore draft", "Review current text beside the saved draft. Restore changes the field only; it never submits the form.");
                    review.Guard(() => CurrentDrafts() && IsCurrent(page));
                    var before = review.Input("Current field text", existing, 20000, true); before.IsReadOnly = true;
                    var saved = review.Input("Saved draft", draft.Text, 20000, true); saved.IsReadOnly = true;
                    review.Body.Children.Add(review.Button("Replace field with saved draft", async () =>
                    {
                        if (!IsCurrent(page) || !CurrentDrafts() || draft.SavedAt < DateTimeOffset.UtcNow.AddDays(-7)) throw new InvalidOperationException("The page or drafts changed.");
                        var response = await tab.Browser.CorionEvaluateAsync("(() => {const e=document.activeElement; if(!(" + EligibleDraftField + ")||(e.id||e.name)!==" + JsonSerializer.Serialize(draft.Key.FieldIdentifier) + "||e.value!==" + JsonSerializer.Serialize(existing) + ")return false; e.value=" + JsonSerializer.Serialize(draft.Text) + ";e.dispatchEvent(new Event('input',{bubbles:true}));return true;})();");
                        review.Status.Text = IsCurrent(page) && response.Result is true ? "Restored. Review the field before submitting." : "Field changed. Nothing was restored.";
                    })); review.Show();
                }));
                view.Body.Children.Add(view.Button("Delete draft", async () => { StopDraftCaptures(draft.Key); await Task.Run(() => services.FormDrafts.Delete(draft.Id, generation), view.Lifetime.Token); view.Status.Text = "Capture stopped and draft deleted. Reopen the library to refresh."; }));
            }
            view.Body.Children.Add(view.Button("Stop captures and clear all drafts…", async () =>
            {
                if (CorionMessageBox.Show(view, "Delete all encrypted drafts in this profile and stop saving fields?", "Clear drafts", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
                StopDraftCaptures();
                await Task.Run(services.FormDrafts.Clear, view.Lifetime.Token); view.Body.Children.Clear(); view.Status.Text = "All draft capture stopped and drafts cleared.";
            })); view.Status.Text = drafts.Length == 0 ? "No saved drafts." : drafts.Length + " saved drafts.";
        }
        catch (Exception error) { if (!view.Retired) view.Status.Text = error.Message; }
    }
    private void StopDraftCaptures(DraftFieldKey? key = null)
    {
        foreach (var window in application.BrowserWindows)
        foreach (var pair in window.draftCaptures.ToArray())
        {
            if (key is not null && pair.Value.Key != key) continue;
            Interlocked.Exchange(ref pair.Value.Retired, 1); window.draftCaptures.Remove(pair.Key);
            if (!pair.Key.Browser.IsDisposed) pair.Key.Browser.ExecuteScriptAsync("window.__corionDraftStop?.();");
        }
    }
}
