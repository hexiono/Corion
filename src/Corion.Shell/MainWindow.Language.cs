using System.IO;
using System.Windows;
using CefSharp;
using CefSharp.Wpf.HwndHost;

namespace Corion.Shell;

// 4.30: Corion in your language.
public partial class MainWindow
{
    private static readonly string LocalPagesFolder = Path.Combine(AppContext.BaseDirectory, "Pages") + Path.DirectorySeparatorChar;

    private static bool IsCorionPage(string? address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.IsFile &&
        uri.LocalPath.StartsWith(LocalPagesFolder, StringComparison.OrdinalIgnoreCase);

    private void ApplyLanguagePreference()
    {
        UiText.InstallHooks();
        AccessibleNames.Install();
        if (!UiText.Set(settings.Current.UiLanguage)) return;
        // Language changed: every open Corion window and built-in page follows at once.
        foreach (Window window in Application.Current.Windows) UiText.TranslateTree(window);
        foreach (var tab in tabs) TranslateCorionPage(tab.Browser);
    }

    private static void TranslateCorionPage(ChromiumWebBrowser browser)
    {
        if (browser.IsDisposed || !browser.IsBrowserInitialized || !IsCorionPage(browser.Address) || !LanguageWasUsed) return;
        var frame = browser.GetBrowser()?.MainFrame;
        if (frame is { IsValid: true }) frame.ExecuteJavaScriptAsync(UiText.PageScript());
    }

    // English pages need no script unless another language was shown earlier in this run.
    private static bool LanguageWasUsed => languageUsed |= UiText.Language != "en";
    private static bool languageUsed;
}
