using System.Windows;
using System.Windows.Media;
namespace Corion.Shell;
public partial class MainWindow
{
    private void ApplyCanvasChromePreferences(bool highContrast)
    {
        var chrome=AppearancePreferences.Customization?.Chrome??new();
        FontFamily=new FontFamily(chrome.Font switch {"mono"=>"Consolas","serif"=>"Georgia",_=>"Segoe UI Variable Text, Segoe UI"});
        Resources["ChromeButtonCornerRadius"]=new CornerRadius(chrome.ButtonRadius);
        Resources["ChromeAddressCornerRadius"]=new CornerRadius(chrome.AddressRadius);
        var (buttonWidth,buttonHeight)=chrome.Density switch {"compact"=>(26d,26d),"roomy"=>(34d,32d),_=>(30d,30d)} /* UI preview: tighter, Brave-like spacing */;
        Resources["ToolbarButtonWidth"]=buttonWidth; Resources["ToolbarButtonHeight"]=buttonHeight;
        Resources["ToolbarGlyphSize"]=chrome.IconSize;
        FontSize=chrome.TextSize;
        if(highContrast)return;
        foreach(var (key,color) in new[]{("ChromeBackground",chrome.Background),("ChromeInput",chrome.Input),("ChromeText",chrome.Text),
            ("ChromeHover",chrome.Hover),("ChromeRaised",chrome.Menu),("ChromeDivider",chrome.Divider),("ChromeSelectedTab",chrome.SelectedTab)})
            if(color.Length>0){var brush=new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));brush.Freeze();Resources[key]=brush;}
    }
}
