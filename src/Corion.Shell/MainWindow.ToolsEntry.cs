using System.Windows;

namespace Corion.Shell;

public partial class MainWindow
{
    private void OpenModsFromToolbar(object sender, RoutedEventArgs e) { OpenModsManager(); e.Handled = true; }
}
