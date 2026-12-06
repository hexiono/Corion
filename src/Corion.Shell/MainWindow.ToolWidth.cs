using System.Windows;

namespace Corion.Shell;

public partial class MainWindow
{
    private bool ReserveSideToolSpace(bool inspector)
    {
        var width = BrowserWorkspace.ActualWidth;
        if (width <= 0) width = ActualWidth;
        var rail = verticalSidebarOpen ? VerticalSidebar.Width : 0;
        var otherOpen = inspector ? websitePanelSurface?.Visibility == Visibility.Visible : inspectorSurface?.Visibility == Visibility.Visible;
        var desired = inspector ? 360d : 320d;
        var other = otherOpen ? inspector ? 320d : 360d : 0d;
        if (width - rail - desired - other < 320)
        {
            var choice = CorionMessageBox.Show(this,
                "Opening this tool needs more room. Hide the vertical tab sidebar and collapse the other side tool, if open? Your main website will keep at least 320 DIP of width.",
                "Make room for tool", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
            if (choice != MessageBoxResult.Yes) return false;
            SetVerticalSidebarOpen(false);
            if (inspector) CollapseWebsitePanel(); else CloseInspector();
        }
        return true;
    }

    private void RefreshSideToolWidths()
    {
        if (closed || BrowserToolsGrid.ColumnDefinitions.Count < 3) return;
        var available = BrowserToolsGrid.ActualWidth;
        if (available <= 0) return;
        var inspectorOpen = inspectorSurface?.Visibility == Visibility.Visible;
        var panelOpen = websitePanelSurface?.Visibility == Visibility.Visible;
        // Window resizing is reversible layout work; fold the inspector first, keeping the website panel alive.
        if (inspectorOpen && panelOpen && available < 320 + 200 + 200) { CloseInspector(); inspectorOpen = false; }
        var budget = Math.Max(0, available - 320);
        var inspectorWidth = inspectorOpen ? Math.Min(360, panelOpen ? budget / 2 : budget) : 0;
        var panelWidth = panelOpen ? Math.Min(320, budget - inspectorWidth) : 0;
        BrowserToolsGrid.ColumnDefinitions[0].Width = new GridLength(inspectorWidth);
        BrowserToolsGrid.ColumnDefinitions[2].Width = new GridLength(panelWidth);
    }
}
