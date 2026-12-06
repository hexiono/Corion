using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Corion.Shell;

public partial class MainWindow
{
    private Window? profileExperienceWindow;
    private bool setupChecked;
    internal void MaybeShowBrowserSetup()
    {
        if (setupChecked || IsPrivateWindow) return;
        setupChecked = true;
        if (BrowserSetupState.IsEligible && !File.Exists(ProfilePaths.FilePath(BrowserSetupState.MarkerName))) OpenBrowserSetup();
    }
    private bool CanOpenProfileExperience => !IsShellClosed && !clearingBrowsingData && !IsPrivateWindow && activeTab?.IsPrivate != true;
    internal void OpenBrowserSetup()
    {
        // The installer-style setup (WelcomeSetupWindow.cs) replaces the old four-step form.
        if (CanOpenProfileExperience) OpenProfileExperience(new WelcomeSetupWindow(this, settings, ImportBookmarks));
    }
    internal void OpenProfileBackup()
    {
        if (CanOpenProfileExperience) OpenProfileExperience(new ProfileBackupWindow(this));
    }
    private void OpenProfileExperience(Window window)
    {
        CloseAllPopups();
        profileExperienceWindow?.Close(); profileExperienceWindow = window;
        window.Closed += (_, _) => { if (ReferenceEquals(profileExperienceWindow, window)) profileExperienceWindow = null; };
        window.Show(); window.Activate();
    }
    internal bool CanUseProfileExperience => CanOpenProfileExperience;
    internal void DisposeProfileExperience() { profileExperienceWindow?.Close(); profileExperienceWindow = null; }
}

internal abstract class ProfileExperienceWindow : NativeBookmarkWindow
{
    private readonly System.Windows.Threading.DispatcherTimer privacyTimer;
    private readonly MainWindow shell;
    private bool retired;
    protected bool HasCurrentContext => !retired && shell.CanUseProfileExperience;
    protected readonly StackPanel Fields = new() { Margin = new Thickness(22) };
    protected readonly TextBlock Status;
    protected ProfileExperienceWindow(MainWindow owner, string title) : base(owner, title)
    {
        shell = owner;
        Width = 590; Height = 550; MinWidth = 420; MinHeight = 360;
        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = Fields };
        Status = Label(""); AutomationProperties.SetLiveSetting(Status, AutomationLiveSetting.Polite);
        NativeToolAccessibility.Attach(this, Fields);
        privacyTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        privacyTimer.Tick += (_, _) => { if (!owner.CanUseProfileExperience) Close(); };
        Closed += (_, _) => { retired = true; privacyTimer.Stop(); }; privacyTimer.Start();
    }
    protected void Run(Action action)
    {
        try { action(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        { Status.Text = "Could not complete this action. " + error.Message; }
    }
    protected Button MakeButton(string text, Action action)
    { var button = ActionButton(text, (_, _) => Run(action)); button.Margin = new Thickness(0, 6, 8, 6); button.MinHeight = 34; return button; }
    protected Button MakeAsyncButton(string text, Func<Task> action)
    {
        var button = new Button { Content = text, Style = (Style)FindResource("BookmarkDialogButton"), Margin = new Thickness(0, 6, 8, 6), MinHeight = 34 };
        button.Click += async (_, _) =>
        {
            if (!HasCurrentContext) return;
            try { await action(); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException or InvalidOperationException or NotSupportedException)
            { if (HasCurrentContext) Status.Text = "Could not complete this action. " + error.Message; }
        };
        return button;
    }
}

internal sealed class ProfileBackupWindow : ProfileExperienceWindow
{
    private readonly Dictionary<string, CheckBox> choices = new();
    private BrowserProfile? recoveredProfile;
    private readonly Button open;
    private readonly Button export;
    private readonly Button restore;
    private bool busy;
    internal ProfileBackupWindow(MainWindow owner) : base(owner, "Profile backup and recovery")
    {
        Fields.Children.Add(Label("Keep a local copy of your saved content"));
        Fields.Children.Add(Label("Choose what to export from this profile. Archives contain plain text: keep them in a private location. Settings, passwords, cookies, login tokens and browsing sessions are excluded.", true));
        foreach (var (key, label) in new[] { ("bookmarks", "Bookmarks and folders"), ("workspaces", "Saved workspaces"), ("reading", "Reading library"), ("notes", "Page notes and quotes") })
        {
            var choice = new CheckBox { Content = label, IsChecked = true, Margin = new Thickness(0, 5, 0, 5) };
            choice.SetResourceReference(ForegroundProperty, "ChromeText"); choices.Add(key, choice); Fields.Children.Add(choice);
        }
        export = MakeAsyncButton("Export selected content…", Export); Fields.Children.Add(export);
        Fields.Children.Add(Label("Restore an archive into a new, separate profile. Your current profile stays intact. Every category in the archive is validated before recovery.", true));
        restore = MakeAsyncButton("Restore into a new profile…", Restore); Fields.Children.Add(restore);
        open = MakeButton("Open recovered profile", () => { if (HasCurrentContext && !busy && recoveredProfile is { } profile) ProfileCatalog.Launch(profile); }); open.IsEnabled = false;
        Fields.Children.Add(open); Fields.Children.Add(Status);
    }
    private async Task Export()
    {
        var dialog = new SaveFileDialog { Title = "Export Corion content", Filter = "Corion backup (*.corionbackup)|*.corionbackup", FileName = "Corion-content-" + DateTime.Now.ToString("yyyyMMdd") + ".corionbackup", OverwritePrompt = true };
        if (dialog.ShowDialog(this) != true) return;
        await ExportSelectedAsync(dialog.FileName);
    }
    private async Task ExportSelectedAsync(string destination)
    {
        var source = ProfilePaths.DataDirectory;
        var selected = choices.Where(item => item.Value.IsChecked == true).Select(item => item.Key).ToArray();
        await ExecuteAsync(() =>
        {
            ProfileBackupArchive.Export(source, destination, selected);
            return "Selected content saved. Keep this archive private; it contains readable saved pages, links and notes.";
        }, message => Status.Text = message);
    }
    private async Task Restore()
    {
        var dialog = new OpenFileDialog { Title = "Restore Corion content", Filter = "Corion backup (*.corionbackup)|*.corionbackup", CheckFileExists = true, Multiselect = false };
        if (dialog.ShowDialog(this) != true) return;
        if (CorionMessageBox.Show(this, "Restore all saved content in this archive into a new profile? Your current profile will stay intact.", "Restore content", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        var archive = dialog.FileName;
        var parent = Path.Combine(ProfilePaths.CorionDirectory, "Recovery");
        recoveredProfile = null;
        await ExecuteAsync(() => RestoreNewProfile(archive, parent), profile =>
        {
            recoveredProfile = profile;
            Status.Text = "Restored as “" + profile.Name + "”. Choose Open recovered profile to use it. Your current profile was preserved.";
        });
    }
    private static BrowserProfile RestoreNewProfile(string archive, string parent)
    {
        var staged = ProfileBackupArchive.Restore(archive, parent);
        try
        {
            var name = "Recovered " + DateTime.Now.ToString("MMdd HHmm") + " " + Guid.NewGuid().ToString("N")[..5];
            var profile = ProfileCatalog.Create(name).Single(profile => profile.Name == name);
            var target = ProfilePaths.DirectoryFor(profile.Id); ProfilePaths.AssertNoLinks(target);
            if (Directory.Exists(target)) throw new IOException("The new profile directory already exists. Validated recovery content remains at " + staged);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!); Directory.Move(staged, target);
            BrowserSetupState.Complete(target, true);
            return profile;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        { throw new IOException("Validated content was preserved in the Recovery folder or the new profile folder. " + error.Message, error); }
    }
    private async Task ExecuteAsync<T>(Func<T> work, Action<T> completed)
    {
        if (busy || !HasCurrentContext) return;
        busy = true; RefreshActions(); Status.Text = "Working on your local backup…";
        try
        {
            // An explicitly authorized immutable operation may finish if its
            // window closes. Preserve validated recovery content rather than
            // cancelling between staging and new-profile registration.
            var result = await Task.Run(work);
            if (HasCurrentContext) completed(result);
        }
        finally { busy = false; if (HasCurrentContext) RefreshActions(); }
    }
    private void RefreshActions()
    {
        export.IsEnabled = !busy; restore.IsEnabled = !busy;
        open.IsEnabled = !busy && recoveredProfile is not null;
        foreach (var choice in choices.Values) choice.IsEnabled = !busy;
    }
}
