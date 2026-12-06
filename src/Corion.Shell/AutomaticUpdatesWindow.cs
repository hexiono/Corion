using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;

namespace Corion.Shell;

internal sealed class AutomaticUpdatesWindow : EverydayToolWindow
{
    private readonly AutomaticUpdateBackend backend;
    private readonly AutomaticUpdateCoordinator coordinator;
    private readonly CancellationToken cancellation;
    private readonly TextBlock status;
    private readonly Button check;
    private readonly Button restart;
    private readonly ComboBox channel;
    private readonly CheckBox automatic;
    private bool refreshingPreferences;
    internal AutomaticUpdatesWindow(Window owner, AutomaticUpdateBackend backend, AutomaticUpdateCoordinator coordinator, CancellationToken cancellation)
        : base(owner,"Browser updates",640,560)
    {
        this.backend=backend; this.coordinator=coordinator; this.cancellation=cancellation;
        var fields=new StackPanel { Orientation=Orientation.Vertical };
        Body.Children.Add(new ScrollViewer { VerticalScrollBarVisibility=ScrollBarVisibility.Auto, HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled, Content=fields });
        fields.Children.Add(Label("Browser updates",true));
        fields.Children.Add(Label("Background downloads. You choose when to restart. Your profiles stay outside the installer payload."));
        channel=Named(new ComboBox { ItemsSource=new[]{"Stable","Preview"},SelectedIndex=backend.Preferences.Channel=="preview"?1:0,Margin=new Thickness(0,8,0,10),MinHeight=34 },"UpdateChannel");
        channel.Style=BrowserToolsTheme.ComboStyle;
        AutomationProperties.SetName(channel,"Update channel"); fields.Children.Add(Label("Update channel")); fields.Children.Add(channel);
        fields.Children.Add(Label("Preview can include unfinished features. Switching back to Stable waits for a newer stable version and never downgrades your profile."));
        automatic=Named(new CheckBox {Content="Check automatically and download in the background",IsChecked=backend.Preferences.Automatic,Margin=new Thickness(0,8,0,16)},"AutomaticUpdateChecks");
        fields.Children.Add(automatic);
        status=Named(Label(coordinator.Message),"AutomaticUpdateStatus");
        AutomationProperties.SetLiveSetting(status,AutomationLiveSetting.Polite); fields.Children.Add(status);
        check=Named(ActionButton("Check for updates",()=>RunCheck()),"CheckAutomaticUpdates");
        restart=Named(ActionButton("Restart to update…",()=>PrepareRestart()),"RestartAutomaticUpdate"); restart.Margin=check.Margin=new Thickness(0,0,8,8);
        var buttons=new WrapPanel { Margin=new Thickness(0,8,0,8), Children={check,restart} }; fields.Children.Add(buttons);
        fields.Children.Add(Label("Restart prepares the verified installer. After saving your work, close Corion normally; the helper updates and reopens this profile. Other open profiles must also be closed. No browser process is forced to quit."));
        try
        {
            var path=Path.Combine(AppEdition.UpdatesDirectory,"last-result.txt");
            if(File.Exists(path) && new FileInfo(path).Length<4096) fields.Children.Add(Label(File.ReadAllText(path)));
        }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException) { }
        channel.SelectionChanged+=(_,_)=>SavePreferences(true); automatic.Checked+=(_,_)=>SavePreferences(false); automatic.Unchecked+=(_,_)=>SavePreferences(false);
        coordinator.Changed+=Refresh; Closed+=(_,_)=>coordinator.Changed-=Refresh;
        Refresh();
    }
    private async void SavePreferences(bool checkForUpdates)
    {
        if(refreshingPreferences) return;
        try { await coordinator.ChangePreferencesAsync(()=>backend.SavePreferences(channel.SelectedIndex==1?"preview":"stable",automatic.IsChecked==true),checkForUpdates,automatic.IsChecked==true); }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException) { status.Text="Could not save update preferences. "+error.Message; }
    }
    private async void RunCheck() => await coordinator.CheckAsync(cancellation);
    private async void PrepareRestart()
    {
        if(CorionMessageBox.Show(this,"Save your work first. The update helper will wait for you to close Corion normally, then install and reopen this profile. Close other Corion profiles too. Prepare the update now?","Restart to update",MessageBoxButton.OKCancel,MessageBoxImage.Information)!=MessageBoxResult.OK) return;
        await coordinator.RestartAsync(cancellation);
    }
    private void Refresh()
    {
        if(!Dispatcher.CheckAccess()) { _=Dispatcher.BeginInvoke(new Action(Refresh)); return; }
        refreshingPreferences=true;
        try { channel.SelectedIndex=backend.Preferences.Channel=="preview"?1:0; automatic.IsChecked=backend.Preferences.Automatic; }
        finally { refreshingPreferences=false; }
        status.Text=coordinator.Message;
        var busy=coordinator.State is AutomaticUpdateState.Checking or AutomaticUpdateState.Downloading or AutomaticUpdateState.Restarting;
        check.IsEnabled=!busy; channel.IsEnabled=!busy; automatic.IsEnabled=coordinator.State!=AutomaticUpdateState.Restarting;
        restart.IsEnabled=coordinator.State==AutomaticUpdateState.Ready;
    }
}


