using System.Windows;
using CefSharp.Wpf.HwndHost;

namespace Corion.Shell;

public partial class MainWindow
{
    private bool historyPasscodeDialogOpen;

    private bool CanViewSettingsHistory(BrowserTab tab) => !tab.IsPrivate &&
        (!services.HistoryLock.IsEnabled || (services.HistoryLock.LoadError is null && tab == activeTab && tab.IsHistorySection &&
            tab.SettingsDocumentId is not null && tab.HistoryUnlockedDocumentId == tab.SettingsDocumentId &&
            tab.HistoryLockGeneration == services.HistoryLock.Generation));

    private void RelockSettingsHistory(BrowserTab tab, bool send = true)
    {
        tab.HistoryUnlockedDocumentId = null;
        tab.HistoryLockGeneration = -1;
        tab.HistoryAccessRevision++;
        if (send) SendSettingsSnapshot(tab, includeHistory: true);
    }

    private void HistoryLockChanged()
    {
        if (closed) return;
        foreach (var tab in tabs.ToArray()) { RelockSettingsHistory(tab); RelockResearch(tab); }
    }

    private async Task ManageHistoryLockAsync(BrowserTab tab, ChromiumWebBrowser browser, string action)
    {
        if (tab.IsPrivate) throw new InvalidOperationException("Open normal Settings to manage the Search History lock.");
        if (clearingBrowsingData || historyPasscodeDialogOpen) throw new InvalidOperationException("Another privacy action is running.");
        if (action == "lock") { RelockSettingsHistory(tab); return; }
        if (tab != activeTab || !tab.IsHistorySection) throw new InvalidOperationException("Open Search History before changing its lock.");
        var documentId = tab.SettingsDocumentId;
        var expectedGeneration = services.HistoryLock.Generation;
        var expectedEpoch = tab.HistorySectionEpoch;
        bool StillCurrent() => !clearingBrowsingData && IsCurrentBrowser(tab, browser) && tab == activeTab &&
            tab.IsHistorySection && tab.SettingsDocumentId == documentId && tab.HistorySectionEpoch == expectedEpoch &&
            services.HistoryLock.Generation == expectedGeneration;
        if (action == "reset")
        {
            if (CorionMessageBox.Show(this, "Forgotten passcode or unreadable lock? Resetting permanently deletes ALL saved searches, including address-bar recent searches, before removing the lock.\n\nYour bookmarks, Favourites, saved logins and open tabs are kept. This cannot be undone.",
                "Reset Search History lock", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            await services.HistoryLock.ApplyAsync(HistoryPasscodeAction.Reset, "", "", StillCurrent, searchHistory.Clear);
            return;
        }
        var mode = action switch
        {
            "enable" => HistoryPasscodeAction.Enable, "unlock" => HistoryPasscodeAction.Unlock,
            "change" => HistoryPasscodeAction.Change, "disable" => HistoryPasscodeAction.Disable,
            _ => throw new ArgumentException("Unknown history lock action.")
        };
        if (services.HistoryLock.LoadError is not null) throw new InvalidOperationException(services.HistoryLock.LoadError);
        historyPasscodeDialogOpen = true;
        try
        {
            long? verifiedGeneration = null;
            var dialog = new HistoryPasscodeWindow(mode, async (currentCode, newCode) =>
            {
                verifiedGeneration = await services.HistoryLock.ApplyAsync(mode, currentCode, newCode, StillCurrent);
            }) { Owner = this };
            if (dialog.ShowDialog() == true && mode == HistoryPasscodeAction.Unlock && StillCurrent() &&
                verifiedGeneration == services.HistoryLock.Generation)
            {
                tab.HistoryUnlockedDocumentId = documentId;
                tab.HistoryLockGeneration = verifiedGeneration.Value;
                tab.HistoryAccessRevision++;
            }
        }
        finally { historyPasscodeDialogOpen = false; }
    }

    private static long? ReadHistoryEpoch(object? value) => value switch
    {
        int number when number >= 0 => number,
        long number when number is >= 0 and <= 9_007_199_254_740_991 => number,
        double number when number >= 0 && number <= 9_007_199_254_740_991 && Math.Truncate(number) == number => (long)number,
        _ => null
    };
}
