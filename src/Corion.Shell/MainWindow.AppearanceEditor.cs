using System.Windows.Controls;

namespace Corion.Shell;

public partial class MainWindow
{
    private BrowserPreferences AppearancePreferences => DraftPreferences;
    private void AddAppearancePresetMenu(ContextMenu menu)
    {
        var item = new MenuItem { Header = "Corion Mods / saved presets", IsEnabled = !IsPrivateWindow && activeTab?.IsPrivate != true };
        item.Click += (_, _) => OpenLiveModsEditor();
        menu.Items.Add(item);
    }
    // Retain older command routes while all customization uses one transactional editor.
    private void OpenAppearanceEditor() => OpenLiveModsEditor();
}
