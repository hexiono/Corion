using System.Media;
using System.Windows;
using System.Windows.Threading;

namespace Corion.Shell;

public partial class App
{
    private ReminderStore? reminderStore;
    private ReminderScheduler? reminderScheduler;
    private DispatcherTimer? reminderTimer;
    private ReminderAlertWindow? reminderAlert;
    private readonly HashSet<string> alertedReminderIds=new(StringComparer.Ordinal);
    private bool reminderFaultLogged;
    internal ReminderStore Reminders => reminderStore ??= new ReminderStore();
    internal void InitializeReminders()
    {
        if(reminderScheduler is not null || exiting) return;
        reminderScheduler=new ReminderScheduler(Reminders); reminderScheduler.Due+=ShowReminderAlerts;
        reminderTimer=new DispatcherTimer(DispatcherPriority.Background,Dispatcher) { Interval=TimeSpan.FromSeconds(15) };
        reminderTimer.Tick+=ReminderTimerTick; reminderTimer.Start();
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(CheckReminderSchedule));
    }
    private void ReminderTimerTick(object? sender,EventArgs e) => CheckReminderSchedule();
    private void CheckReminderSchedule()
    {
        if(exiting || IsClearingBrowsingData || BrowserWindows.Count==0) return;
        try { reminderScheduler?.Tick(); reminderFaultLogged=false; }
        catch(Exception error) when(error is System.IO.IOException or System.IO.InvalidDataException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        { if(!reminderFaultLogged) { reminderFaultLogged=true; CrashLog.Write("Reminder scheduling unavailable; original library preserved",error); } }
    }
    private void ShowReminderAlerts(IReadOnlyList<ReminderItem> due)
    {
        if(exiting) return;
        foreach(var item in due) alertedReminderIds.Add(item.Id);
        if(reminderAlert is null)
        {
            reminderAlert=new ReminderAlertWindow(OpenReminderLibrary,()=>
            {
                var until=DateTimeOffset.UtcNow.AddMinutes(10);
                foreach(var item in Reminders.List().Where(item=>alertedReminderIds.Contains(item.Id) && !item.Completed && item.DueUtc is not null)) Reminders.Snooze(item.Id,until);
            });
            reminderAlert.Closed+=(_,_)=> { reminderAlert=null; alertedReminderIds.Clear(); };
            reminderAlert.UpdateCount(alertedReminderIds.Count); reminderAlert.Show();
        }
        else reminderAlert.UpdateCount(alertedReminderIds.Count);
        try { SystemSounds.Exclamation.Play(); } catch(Exception error) when(error is InvalidOperationException or System.ComponentModel.Win32Exception) { CrashLog.Write("Reminder alert sound unavailable",error); }
    }
    private void OpenReminderLibrary()
    {
        if(exiting || IsClearingBrowsingData) return;
        var target=BrowserWindows.LastOrDefault(window=>window.CanOpenProfileReminders && window.IsActive) ??
            BrowserWindows.LastOrDefault(window=>window.CanOpenProfileReminders) ?? CreateBrowserWindow();
        if(target.WindowState==WindowState.Minimized) target.WindowState=WindowState.Normal; target.Activate(); target.OpenReminders();
    }
    internal void DisposeReminders()
    {
        if(reminderTimer is not null) { reminderTimer.Stop(); reminderTimer.Tick-=ReminderTimerTick; reminderTimer=null; }
        if(reminderScheduler is not null) { reminderScheduler.Due-=ShowReminderAlerts; reminderScheduler.Dispose(); reminderScheduler=null; }
        reminderAlert?.Close(); reminderAlert=null; alertedReminderIds.Clear();
    }
    internal void ReminderBrowserClosing(MainWindow closing)
    {
        // The unowned visible alert must never keep the last browser process alive.
        if(!BrowserWindows.Any(window=>window!=closing)) DisposeReminders();
    }
}
