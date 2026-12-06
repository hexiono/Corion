using System.Windows;

namespace Corion.Shell;

public partial class MainWindow
{
    private PerformancePanelWindow? performancePanel;

    internal void OpenPerformancePanel()
    {
        if (IsShellClosed || clearingBrowsingData) return;
        CloseAllPopups();
        if (performancePanel is null)
        {
            var panel = new PerformancePanelWindow(this, () => { MeasureAwakeTabsSoon(); return ReadPerformanceTabs(); }, () => OpenSettingsTab("performance"));
            performancePanel = panel;
            panel.Closed += (_, _) => { if (ReferenceEquals(performancePanel, panel)) performancePanel = null; };
            panel.Show();
        }
        else if (!performancePanel.IsVisible) performancePanel.Show();
        if (performancePanel.WindowState == WindowState.Minimized) performancePanel.WindowState = WindowState.Normal;
        performancePanel.Activate();
    }

    private void OpenPerformancePanel(object sender, RoutedEventArgs e) => OpenPerformancePanel();

    private IReadOnlyList<PerformanceTabRow> ReadPerformanceTabs() => tabs.Select(tab => new PerformanceTabRow(tab.DisplayTitle,
        (tab.IsPrivate ? "Private · " : string.Empty) + (tab.IsBurning ? "Purging" : tab.IsTransferring ? "Moving" :
        tab.IsDormant ? "Sleeping" : tab.BrowserClosing ? "Closing" : tab.IsLoading ? "Loading" :
        !tab.InitializationComplete ? "Starting" : "Ready"), tab.IsDormant ? null : tab.JsHeapBytes)).ToArray();

    private void DisposePerformancePanel()
    {
        performancePanel?.Close();
        performancePanel = null;
    }
}
