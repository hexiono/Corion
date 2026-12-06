using System.Windows;

namespace Corion.Shell;

public partial class MainWindow
{
    private RemindersWindow? remindersWindow;
    internal bool CanOpenProfileReminders => !closed && !clearingBrowsingData && !IsPrivateWindow && activeTab?.IsPrivate!=true;
    private void ShowReminders(object sender,RoutedEventArgs e) => OpenReminders();
    internal void OpenReminders()
    {
        if(closed || clearingBrowsingData) return; CloseAllPopups();
        if(!CanOpenProfileReminders)
        {
            CorionMessageBox.Show(this,"Reminders are saved in your normal profile. Open them from a normal tab or window to keep personal tasks out of private browsing.","Reminders in private browsing",MessageBoxButton.OK,MessageBoxImage.Information); return;
        }
        if(remindersWindow is null)
        {
            remindersWindow=new RemindersWindow(this,application.Reminders); remindersWindow.Closed+=(_,_)=>remindersWindow=null; remindersWindow.Show();
        }
        else { if(remindersWindow.WindowState==WindowState.Minimized) remindersWindow.WindowState=WindowState.Normal; remindersWindow.Activate(); }
    }
    private void DisposeEverydayTools()
    {
        remindersWindow?.Close(); remindersWindow=null; calculatorWindow?.Close(); calculatorWindow=null;
        application.ReminderBrowserClosing(this);
    }
}
