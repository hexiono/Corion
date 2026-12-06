namespace Corion.Shell;

public partial class MainWindow
{
    // Compatibility for existing Settings links; no separate customization window.
    private void ShowNativeCustomization() => OpenLiveModsEditor();
}
