using System.Reflection;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Media;
namespace Corion.Shell;

public partial class MainWindow : Window
{
    private readonly FolderTestSettings settings=new();
    private FolderTestPreferences DraftPreferences=>settings.Current;
    private bool FolderInSidebar(HomeShortcutFolder folder)=>(DraftPreferences.Customization??new()).FolderInSidebar(folder.Id,folder.ShowInSidebar);
    private FolderTestEdit? modsEdit=>null;
    private bool modsEditBusy=>false;
    private void ReturnSidebarFolderToHomepage(string id,Point point){ }
    private ShortcutAppearance SidebarFolderAppearance(HomeShortcutFolder folder)=>folder.Appearance;
    private bool closed = false, clearingBrowsingData = false;
    // Production combines ShellMotion with the saved reduce-motion setting (MainWindow.Finishing.cs).
    internal bool MotionEnabled => ShellMotion.Enabled;
    private readonly FolderTestServices services = new();
    private FolderTestTab? activeTab;
    internal bool IsPrivateWindow { get; set; }
    internal readonly List<(string Address, bool Private)> Opened = [];
    private object? AddTab(string address, bool isPrivate) { Opened.Add((address, isPrivate)); return null; }
    internal void SetSelectedPrivate(bool value) => activeTab = new() { IsPrivate = value };
    internal HomeShortcutStore Store => services.HomeShortcuts;
    internal void RefreshFolders() => RefreshShortcutFolders();
    internal bool Structural(HomeShortcutDocument value) => ShortcutStructureChanged(value);
}
internal sealed record FolderTestPreferences {public ModsCustomizationOptions? Customization {get;init;}=new();}
internal sealed class FolderTestSettings {internal FolderTestPreferences Current {get;private set;}=new();internal long AppearanceRevision=>0;internal void ApplyMods(FolderTestPreferences next,long revision)=>Current=next;}
internal sealed class FolderTestEdit {internal bool IsSaving=>false;}
internal sealed class FolderTestTab { internal bool IsPrivate { get; init; } }
internal sealed class FolderTestServices { internal HomeShortcutStore HomeShortcuts { get; } = new(); internal FolderTestFavicons Favicons { get; } = new(); internal FolderTestMedia ShortcutMedia {get;}=new(); }
internal sealed class FolderTestMedia {internal ShortcutAsset? Resolve(string id)=>null;}
internal sealed class FolderTestFavicons { internal ImageSource GetCached(string address) => new DrawingImage(); }
internal static class SuggestionIcons { internal static ImageSource? BundledWebsiteIcon(string address) => null; }
internal static class ShellMotion { internal static bool Enabled => false; }

internal static class SidebarChecks
{
    internal static void Run()
    {
        Exception? failure = null;
        var thread = new Thread(() => { try { CheckSidebar(); } catch (Exception error) { failure = error; } });
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); thread.Join(); if (failure is not null) throw failure;
    }
    private static void CheckSidebar()
    {
        var directory = Path.Combine(Path.GetTempPath(), "Corion-folder-sidebar-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory); ProfilePaths.DirectoryName = directory;
        try
        {
            var window = NewWindow(out var host); var document = window.Store.Migrate(null);
            document = window.Store.Save(document with { Folders = [new() { Id = "saved-folder", Name = "Saved folder", ShowInSidebar = true }], Links = [new() { Id = "saved-link", Name = "Saved website", Url = "https://example.com/", FolderId = "saved-folder" }] }, document.Revision);
            window.RefreshFolders(); var section = (StackPanel)host.Children[0]; var header = (Button)section.Children[0]; var viewport = (Border)section.Children[1];
            var provider = (IExpandCollapseProvider)UIElementAutomationPeer.CreatePeerForElement(header)!.GetPattern(PatternInterface.ExpandCollapse)!;
            Check(provider.ExpandCollapseState == ExpandCollapseState.Collapsed && viewport.Visibility == Visibility.Collapsed, "folder begins expanded");
            provider.Expand(); Check(provider.ExpandCollapseState == ExpandCollapseState.Expanded && viewport.Visibility == Visibility.Visible && window.Opened.Count == 0, "expansion opened a website");
            var child = (Button)((StackPanel)viewport.Child).Children[0]; window.SetSelectedPrivate(true); child.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(window.Opened.Single() == ("https://example.com/", true), "child lost selected-tab privacy");
            provider.Collapse(); Check(window.Opened.Count == 1 && viewport.Visibility == Visibility.Collapsed, "collapse changed open tabs");
            provider.Expand(); var other = NewWindow(out var otherHost); other.RefreshFolders();
            var otherViewport = (Border)((StackPanel)otherHost.Children[0]).Children[1]; Check(otherViewport.Visibility == Visibility.Collapsed, "expansion leaked to another window");
            document = window.Store.Save(document with { Folders = [document.Folders[0] with { Name = "Renamed folder" }] }, document.Revision); window.RefreshFolders();
            Check(((Border)((StackPanel)host.Children[0]).Children[1]).Visibility == Visibility.Visible, "rename lost this window's expansion");
            Check(AutomationProperties.GetName((Button)((StackPanel)host.Children[0]).Children[0]) == "Renamed folder", "rename did not update sidebar");
            Check(!window.Structural(document with { Links = [document.Links[0] with { IconData = "cached" }] }), "icon completion triggered structural exit");
            Check(window.Structural(document with { Links = [document.Links[0] with { FolderId = null }] }), "membership was not structural");
            window.IsPrivateWindow = true; window.SetSelectedPrivate(false); ((Button)((StackPanel)((Border)((StackPanel)host.Children[0]).Children[1]).Child).Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Check(window.Opened[1].Private, "private window child lost privacy");
            window.Store.Save(document with { Folders = [document.Folders[0] with { ShowInSidebar = false }] }, document.Revision); window.RefreshFolders(); Check(host.Children.Count == 0, "unpin retained sidebar header");
            window.Close(); other.Close();
        }
        finally { Directory.Delete(directory, true); }
    }
    private static MainWindow NewWindow(out StackPanel host) { var window = new MainWindow(); NameScope.SetNameScope(window, new NameScope()); host = new StackPanel(); window.RegisterName("VerticalShortcutFolders", host); return window; }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
