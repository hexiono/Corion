using System.Windows;
using System.Windows.Controls;

namespace Corion.Shell;

/// <summary>A persistent native alert with neutral text, including during private browsing.</summary>
internal sealed class ReminderAlertWindow : EverydayToolWindow
{
    private readonly TextBlock detail;
    private readonly TextBlock status;
    internal ReminderAlertWindow(Action review,Action snooze) : base(null,"Reminder due",480,300)
    {
        MinWidth=420; MinHeight=280; MaxWidth=620; MaxHeight=400; ResizeMode=ResizeMode.NoResize;
        Topmost=true; ShowActivated=false; ShowInTaskbar=true;
        var content=new StackPanel(); Body.Children.Add(content); content.Children.Add(Label("Reminders due",true));
        detail=Label(""); content.Children.Add(detail);
        content.Children.Add(Label("Review your saved tasks in a normal Corion window."));
        status=Label(""); var actions=new WrapPanel();
        actions.Children.Add(Named(ActionButton("Review reminders",()=> { review(); Close(); }),"ReminderAlertReview"));
        actions.Children.Add(Named(ActionButton("Snooze 10 min",()=> { try { snooze(); Close(); } catch(Exception error) when(error is System.IO.IOException or System.IO.InvalidDataException or UnauthorizedAccessException or InvalidOperationException) { status.Text=error.Message; } }),"ReminderAlertSnooze"));
        actions.Children.Add(ActionButton("Dismiss",Close)); content.Children.Add(actions);
        content.Children.Add(status);
    }
    internal void UpdateCount(int count) => detail.Text=count==1?"You have a reminder due.":$"You have {count} reminders due.";
}
