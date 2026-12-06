using System.Collections.Concurrent;
using System.Windows;
using CefSharp;
using CefSharp.Handler;

namespace Corion.Shell;

/// <summary>
/// A page with unsaved changes may ask before it is closed ("beforeunload"). Closing a tab used to throw that
/// question away, and answering "stay" while closing a window left Corion waiting for a close that never came.
/// </summary>
public partial class MainWindow
{
    // Tabs Corion is closing right now. The answer is false when the user chooses to stay on the page.
    private readonly ConcurrentDictionary<BrowserTab, LeaveQuestion> leaveQuestions = new();
    private readonly HashSet<BrowserTab> leaveChecks = [];

    private sealed class LeaveQuestion
    {
        internal TaskCompletionSource<bool> Stay { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal volatile bool Asked;
    }

    private static bool CanHoldClose(BrowserTab tab) =>
        !tab.IsDormant && !tab.BrowserClosing && !tab.BrowserClosed.Task.IsCompleted && !tab.Browser.IsDisposed &&
        tab.Browser is TabWebBrowser { NativeCreationRequested: true, SupportsExtensions: true, IsBrowserInitialized: true } &&
        Uri.TryCreate(tab.Address, UriKind.Absolute, out var address) && address.Scheme is "http" or "https" or "file";

    /// <summary>True when the page's main document listens for "beforeunload". A page that does not answer counts as no.</summary>
    private static async Task<bool> HasLeaveGuardAsync(BrowserTab tab)
    {
        if (!CanHoldClose(tab)) return false;
        try
        {
            var view = (TabWebBrowser)tab.Browser;
            view.SetFrozen(false); // A frozen background page cannot answer.
            return await ReadAsync(view).WaitAsync(TimeSpan.FromSeconds(1));
        }
        catch (Exception error)
        {
            System.Diagnostics.Trace.TraceWarning("Leave-page check skipped: {0}", error.Message);
            return false;
        }

        static async Task<bool> ReadAsync(TabWebBrowser view)
        {
            using var client = view.GetBrowser().GetDevToolsClient();
            var window = await client.Runtime.EvaluateAsync("window", objectGroup: "corion-leave");
            var listeners = await client.DOMDebugger.GetEventListenersAsync(window.Result.ObjectId);
            await client.Runtime.ReleaseObjectGroupAsync("corion-leave");
            return listeners.Listeners.Any(listener => listener.Type == "beforeunload");
        }
    }

    /// <summary>Asks Chromium to close the page. True once it has closed, false when the user chose to stay.</summary>
    private async Task<bool> ClosePageUnlessUserStaysAsync(BrowserTab tab)
    {
        if (!CanHoldClose(tab)) return true;
        var question = new LeaveQuestion();
        leaveQuestions[tab] = question;
        try
        {
            tab.Browser.GetBrowser().CloseBrowser(true);
            var finished = Task.WhenAny(tab.BrowserClosed.Task, question.Stay.Task);
            // A page that neither closes nor asks is closed the old way rather than being left stuck.
            if (await Task.WhenAny(finished, Task.Delay(TimeSpan.FromSeconds(10))) != finished && !question.Asked) return true;
            return await finished != question.Stay.Task;
        }
        finally { leaveQuestions.TryRemove(tab, out _); }
    }

    private void AskToLeave(BrowserTab tab, LeaveQuestion question, IJsDialogCallback callback)
    {
        using (callback)
        {
            var leave = false;
            try
            {
                if (!closed && tabs.Contains(tab))
                {
                    if (tab != activeTab) SelectTab(tab);
                    leave = CorionMessageBox.Show(this, "Changes you made on this page may not be saved. Leave it anyway?",
                        "Leave site?", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
                }
            }
            finally
            {
                callback.Continue(leave);
                if (!leave) question.Stay.TrySetResult(false);
            }
        }
    }

    private async Task CloseTabAfterLeaveCheckAsync(BrowserTab tab, bool stopAccepted)
    {
        if (!leaveChecks.Add(tab)) return;
        try
        {
            if (await HasLeaveGuardAsync(tab) && !await ClosePageUnlessUserStaysAsync(tab)) return;
            if (closed || clearingBrowsingData || !tabs.Contains(tab) || tab.IsBurning || tab.IsTransferring) return;
            FinishCloseTab(tab, stopAccepted);
        }
        finally { leaveChecks.Remove(tab); }
    }

    /// <summary>
    /// Before a window closes, every page that may object is asked first, one at a time, while the other tabs are
    /// still untouched. When the user stays, pages already closed by an earlier "leave" are opened again.
    /// </summary>
    private async Task<bool> UserLetsPagesCloseAsync(IReadOnlyList<BrowserTab> closingTabs)
    {
        var left = new List<BrowserTab>();
        foreach (var tab in closingTabs)
        {
            if (!await HasLeaveGuardAsync(tab)) continue;
            if (await ClosePageUnlessUserStaysAsync(tab)) { left.Add(tab); continue; }
            foreach (var gone in left.Where(gone => tabs.Contains(gone) && gone.BrowserClosed.Task.IsCompleted))
            {
                DisposeTabBrowser(gone, defer: false);
                await gone.AllBrowsersClosed;
                WakeTab(gone);
            }
            RefreshWorkspaceViews();
            return false;
        }
        return true;
    }

    private sealed class ShellJsDialogHandler(MainWindow window, BrowserTab tab) : JsDialogHandler
    {
        // Only while Corion is closing the page; reload and navigation keep Chromium's own question.
        protected override bool OnBeforeUnloadDialog(IWebBrowser chromiumWebBrowser, IBrowser browser,
            string messageText, bool isReload, IJsDialogCallback callback)
        {
            if (browser.IsPopup || !window.leaveQuestions.TryGetValue(tab, out var question)) return false;
            question.Asked = true;
            window.Dispatcher.BeginInvoke(() => window.AskToLeave(tab, question, callback));
            return true;
        }
    }
}
