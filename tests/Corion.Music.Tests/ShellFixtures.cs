using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using CefSharp.Wpf.HwndHost;

namespace Corion.Shell;

// Only the surrounding shell is substituted. The delivered media/finder partials,
// artwork loader, provider scripts and native vinyl controls compile unchanged.
public partial class MainWindow : Window
{
    internal readonly ObservableCollection<BrowserTab> tabs = [];
    internal BrowserTab? activeTab;
    internal bool MotionEnabled => false;
    internal void RestoreStudyToolFocus(IInputElement? opener) { }
    internal bool closed { get; set; }
    internal bool closingNativeViews { get; set; }
    internal bool clearingBrowsingData { get; set; }
    internal bool IsPrivateWindow { get; set; }
    internal SettingsFixture settings { get; } = new();
    internal ProtectionFixture protection { get; } = new();
    internal BrowserPreferences DraftPreferences => settings.Current;
    internal BrowserPreferences AppearancePreferences => settings.Current;
    internal Button MusicFinderButton { get; } = new();
    internal Button MenuButton { get; } = new();
    internal string? LastOpenedAddress { get; private set; }
    internal bool LastOpenedPrivate { get; private set; }
    internal MediaWidgetLayout? LastEditedMusicLayout { get; private set; }
    partial void OnMusicWidgetLayoutChanged(MediaWidgetLayout layout) => LastEditedMusicLayout = layout;
    private static bool IsTabPresented(BrowserTab tab) => tab.Browser.IsVisible;
    private bool IsCurrentBrowser(BrowserTab tab, ChromiumWebBrowser browser) => tabs.Contains(tab);
    private void CloseAllPopups() { if (musicFinderPopup is not null) musicFinderPopup.IsOpen = false; }
    private void SelectTab(BrowserTab tab) { activeTab = tab; RefreshMusicPlaybackScope(); }
    private void ToggleToolbarPopup(Popup popup, UIElement anchor) => popup.IsOpen = !popup.IsOpen;
    private void ToolbarPopupKeyDown(object sender, KeyEventArgs args) { }
    private void ToolbarPopupOpened(object? sender, EventArgs args) { }
    private void ToolbarPopupClosed(object? sender, EventArgs args) { }
    private BrowserTab? AddTab(string address, bool isPrivate) { LastOpenedAddress = address; LastOpenedPrivate = isPrivate; return null; }
}
internal sealed class SettingsFixture { internal BrowserPreferences Current { get; set; } = new(); }
internal sealed class ProtectionFixture { internal string? PrepareIconRequest(string address, string page, string? session) => address; }
internal sealed record BrowserPreferences
{
    internal bool MusicWidgetEnabled { get; init; } = true;
    internal string MusicPlayerSource { get; init; } = "spotify";
    internal string MusicPlayerCustomUrl { get; init; } = "";
    internal string PerformanceMode { get; init; } = "balanced";
    internal CustomizationFixture? Customization { get; init; }
}
internal sealed record CustomizationFixture { internal bool MusicWidgetHidden { get; init; } internal MediaWidgetLayout? MusicWidgetLayout { get; init; } }
internal sealed record AppearanceOptions
{ internal string Playback { get; init; } = "automatic"; internal static AppearanceOptions From(BrowserPreferences preferences) => new(); }
internal sealed class SessionFixture { internal string SessionId { get; init; } = "normal"; }
internal sealed class BrowserTab
{
    internal ChromiumWebBrowser Browser { get; init; } = null!;
    internal SessionFixture Session { get; init; } = new();
    internal bool IsPrivate { get; init; }
    internal bool IsDormant { get; init; }
    internal bool IsBurning { get; init; }
    internal bool IsTransferring { get; init; }
    internal bool IsFloatingMedia { get; set; }
    internal bool IsAudioPlaying { get; init; }
    internal string Address { get; init; } = "https://player.example/";
}
internal sealed class TabWebBrowser : ChromiumWebBrowser
{
    internal long NativeNavigationVersion { get; private set; }
    internal TabWebBrowser() => FrameLoadStart += (_, args) => { if (args.Frame.IsMain) NativeNavigationVersion++; };
}
internal abstract class NativeBookmarkWindow(Window owner, string title) : Window
{
    protected TextBlock Label(string text, bool secondary = false)
    { var label = new TextBlock { Text = text, Margin = new Thickness(0, 0, 0, 6), TextWrapping = TextWrapping.Wrap }; label.SetResourceReference(TextBlock.ForegroundProperty, secondary ? "ChromeSecondaryText" : "ChromeText"); return label; }
    protected Button ActionButton(string text, RoutedEventHandler click)
    { var button = new Button { Content = text, Style = (Style)owner.Resources["BookmarkDialogButton"], Margin = new Thickness(0, 0, 6, 0) }; button.Click += click; return button; }
    protected virtual bool UsesInstallerFrame => true;
    protected override void OnInitialized(EventArgs args) { if (owner.IsLoaded) Owner = owner; Resources.MergedDictionaries.Add(owner.Resources); Title = title; FontSize = 13; PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { Close(); e.Handled = true; } }; base.OnInitialized(args); }
}
internal static class ModsMediaStore { internal static Uri? Resolve(string name) => null; }
internal static class CrashLog { internal static string? Write(string message, Exception? exception = null, string? details = null) => null; }
