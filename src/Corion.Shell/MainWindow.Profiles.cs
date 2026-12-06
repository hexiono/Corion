using System.Windows;

namespace Corion.Shell;

public partial class MainWindow
{
    internal void OpenProfilesManager()
    {
        if (IsShellClosed || clearingBrowsingData) return;
        OpenSettingsTab("profiles");
    }

    private void OpenProfilesManager(object sender, RoutedEventArgs e) => OpenProfilesManager();
}
