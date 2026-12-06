using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Data;
using System.ComponentModel;
using Corion.Shell;

namespace Corion.Shell
{
    // Isolate the production panel from the browser/CEF application in this fixture.
    internal abstract class NativeBookmarkWindow : Window
    {
        protected NativeBookmarkWindow(Window owner, string title) { Owner = owner; Title = title; Resources.MergedDictionaries.Add(owner.Resources); }
        protected TextBlock Label(string text, bool secondary = false) => new() { Text = text };
        protected ListBox ThemedList(string name) => new();
    }
    internal static class NativeToolAccessibility { internal static void Attach(Window window, FrameworkElement element) { } }
}

internal static class NativeWindowFixture
{
    internal static void Run()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            var application = new Application();
            application.Startup += async (_, _) =>
            {
                Window? owner = null;
                PerformancePanelWindow? panel = null;
                try
                {
                    owner = new Window { Width = 1, Height = 1, Opacity = 0, ShowInTaskbar = false, Left = -10000, Top = -10000 };
                    foreach (var name in new[] { "ChromeInput", "ChromePanel", "ChromeText", "ChromeDivider", "ChromeSelectedTab" }) owner.Resources[name] = Brushes.Black;
                    owner.Show();
                    panel = new PerformancePanelWindow(owner, () => new[] { new PerformanceTabRow("Fixture tab", "Sleeping") }) { Opacity = 0, ShowInTaskbar = false };
                    panel.Show();
                    await Task.Delay(1300);
                    var table = Descendants(panel).OfType<DataGrid>().Single();
                    if (table.Items.Count == 0) throw new InvalidOperationException("Visible native panel did not sample the OS. panelVisible=" + panel.IsVisible + ", ownerVisible=" + owner.IsVisible + ", state=" + panel.WindowState + ", text=" + string.Join(" | ", Descendants(panel).OfType<TextBlock>().Select(text => text.Text)));
                    if (table.Columns[2].SortMemberPath != nameof(PerformanceProcessRow.CpuPercent) || table.Columns[3].SortMemberPath != nameof(PerformanceProcessRow.WorkingSetBytes)) throw new InvalidOperationException("Metric columns sort display strings instead of measured numbers.");
                    var view = CollectionViewSource.GetDefaultView(table.ItemsSource);
                    view.SortDescriptions.Add(new(nameof(PerformanceProcessRow.WorkingSetBytes), ListSortDirection.Descending));
                    panel.Hide(); var hiddenRow = table.Items[0]; await Task.Delay(1300);
                    if (!ReferenceEquals(hiddenRow, table.Items[0])) throw new InvalidOperationException("Hidden panel continued updating metrics.");
                    panel.Show(); await Task.Delay(1300);
                    if (ReferenceEquals(hiddenRow, table.Items[0])) throw new InvalidOperationException("Reshown panel did not resume metrics.");
                    if (view.SortDescriptions.Count != 1 || view.SortDescriptions[0].PropertyName != nameof(PerformanceProcessRow.WorkingSetBytes)) throw new InvalidOperationException("Refresh lost the user's numeric sort.");
                    panel.WindowState = WindowState.Minimized; var minimizedRow = table.Items[0]; await Task.Delay(1300);
                    if (!ReferenceEquals(minimizedRow, table.Items[0])) throw new InvalidOperationException("Minimized panel continued updating metrics.");
                    panel.WindowState = WindowState.Normal; await Task.Delay(1300);
                    if (ReferenceEquals(minimizedRow, table.Items[0])) throw new InvalidOperationException("Restored panel did not resume metrics.");
                    panel.Close(); await Task.Delay(200);
                    if (table.Items.Count != 0) throw new InvalidOperationException("Closed panel retained process rows.");
                }
                catch (Exception error) { failure = error; }
                finally { panel?.Close(); owner?.Close(); application.Shutdown(); }
            };
            application.Run();
        });
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); thread.Join();
        if (failure is not null) throw new InvalidOperationException("Native lifecycle fixture failed.", failure);
        Console.WriteLine("PASS: native panel samples visible, pauses hidden/minimized, resumes shown/restored, preserves numeric sorting, and clears on close.");
    }
    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index); yield return child;
            foreach (var nested in Descendants(child)) yield return nested;
        }
    }
}
