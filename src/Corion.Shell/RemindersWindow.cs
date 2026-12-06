using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Corion.Shell;

internal sealed class RemindersWindow : EverydayToolWindow
{
    private readonly ReminderStore store;
    private readonly ListBox library;
    private readonly TextBox title;
    private readonly TextBox notes;
    private readonly TextBox time;
    private readonly TextBox filter;
    private readonly DatePicker date;
    private readonly CheckBox scheduled;
    private readonly CheckBox includeCompleted;
    private readonly TextBlock status;
    private readonly TextBlock editorHeading;
    private readonly TextBlock count;
    private readonly Button complete;
    private readonly Button snooze;
    private readonly Button delete;
    private ReminderItem? editing;
    private bool refreshing;
    private bool isClosed;

    internal RemindersWindow(Window? owner,ReminderStore store) : base(owner,"Reminders",900,760)
    {
        this.store=store; MinWidth=750; MinHeight=590;
        var header=new StackPanel(); header.Children.Add(Label("Reminders & to do",true));
        header.Children.Add(Label("Local to "+ProfilePaths.CurrentDisplayName+". Alerts run while Corion is open; missed reminders appear once when you return."));
        count=Label(""); header.Children.Add(count); DockPanel.SetDock(header,Dock.Top); Body.Children.Add(header);
        status=Named(Label("Create a to do, or add a date and time for an alert."),"ReminderStatus"); status.MinHeight=42; status.Margin=new Thickness(0,14,0,0);
        DockPanel.SetDock(status,Dock.Bottom); Body.Children.Add(status);
        var grid=new Grid(); grid.ColumnDefinitions.Add(new ColumnDefinition { Width=new GridLength(.46,GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width=new GridLength(20) }); grid.ColumnDefinitions.Add(new ColumnDefinition { Width=new GridLength(.54,GridUnitType.Star) }); Body.Children.Add(grid);
        var left=new DockPanel(); grid.Children.Add(left);
        var actions=new StackPanel();
        actions.Children.Add(Named(ActionButton("+ New reminder",New),"ReminderNew"));
        actions.Children.Add(Label("Search")); // the box below had no visible name; the editor's fields all have one
        filter=Named(Input("Search reminders",160),"ReminderFilter"); filter.ToolTip="Search titles and notes"; filter.Margin=new Thickness(0,0,0,8); actions.Children.Add(filter);
        includeCompleted=new CheckBox { Content="Show completed items", MinHeight=28, VerticalContentAlignment=VerticalAlignment.Center, Padding=new Thickness(6,0,0,0) }; actions.Children.Add(includeCompleted);
        DockPanel.SetDock(actions,Dock.Top); left.Children.Add(actions);
        library=Named(new ListBox(),"ReminderList"); library.SelectionChanged+=(_,_)=> { if(!refreshing && library.SelectedItem is ListBoxItem { Tag:ReminderItem item }) Edit(item); }; left.Children.Add(library);
        var right=new ScrollViewer { VerticalScrollBarVisibility=ScrollBarVisibility.Auto }; Grid.SetColumn(right,2); grid.Children.Add(right);
        var editor=new StackPanel(); right.Content=editor; editorHeading=Label("New reminder",true); editorHeading.FontSize=18; editor.Children.Add(editorHeading);
        editor.Children.Add(Label("Title")); title=Named(Input("Reminder title",160),"ReminderTitle"); editor.Children.Add(title);
        editor.Children.Add(Label("Notes",false)); notes=Named(Input("Reminder notes",4000),"ReminderNotes"); notes.AcceptsReturn=true; notes.TextWrapping=TextWrapping.Wrap;
        notes.MinHeight=90; notes.MaxHeight=130; notes.VerticalScrollBarVisibility=ScrollBarVisibility.Auto; editor.Children.Add(notes);
        scheduled=Named(new CheckBox { Content="Remind me at a date and time", MinHeight=28, VerticalContentAlignment=VerticalAlignment.Center, Padding=new Thickness(6,0,0,0) },"ReminderScheduled"); editor.Children.Add(scheduled);
        var duePanel=new Grid(); duePanel.ColumnDefinitions.Add(new ColumnDefinition()); duePanel.ColumnDefinitions.Add(new ColumnDefinition { Width=new GridLength(86) });
        date=Named(new DatePicker { SelectedDate=DateTime.Today, Margin=new Thickness(0,0,8,0), FontSize=14, VerticalContentAlignment=VerticalAlignment.Center, DisplayDateStart=new DateTime(2000,1,1), DisplayDateEnd=new DateTime(2199,12,31) },"ReminderDate");
        date.ToolTip="Local date"; duePanel.Children.Add(date);
        time=Named(Input("Due time in 24-hour HH:mm format",5),"ReminderTime"); time.Text="09:00"; time.ToolTip="Local time · 24-hour HH:mm"; Grid.SetColumn(time,1); duePanel.Children.Add(time); editor.Children.Add(duePanel);
        var zone=Label("Local time · "+TimeZoneInfo.Local.DisplayName); zone.Margin=new Thickness(0,6,0,12); editor.Children.Add(zone);
        scheduled.Checked+=(_,_)=>duePanel.IsEnabled=true; scheduled.Unchecked+=(_,_)=>duePanel.IsEnabled=false; duePanel.IsEnabled=false;
        var save=Named(ActionButton("Save reminder",Save),"ReminderSave"); save.Tag="primary"; editor.Children.Add(save);
        var tools=new WrapPanel { Margin=new Thickness(0,14,0,0) };
        complete=Named(ActionButton("Complete",()=>Execute(()=> { if(editing is { } item) { store.SetCompleted(item.Id,!item.Completed); Edit(store.List().Single(current=>current.Id==item.Id)); Refresh(); status.Text=item.Completed?"Reopened reminder.":"Reminder completed."; } })),"ReminderComplete"); tools.Children.Add(complete);
        snooze=Named(ActionButton("Snooze 10 min",()=>Execute(()=> { if(editing is { } item) { store.Snooze(item.Id,DateTimeOffset.UtcNow.AddMinutes(10)); Edit(store.List().Single(current=>current.Id==item.Id)); Refresh(); status.Text="Snoozed for 10 minutes."; } })),"ReminderSnooze"); tools.Children.Add(snooze);
        delete=Named(ActionButton("Delete",()=>Execute(()=> { if(editing is { } item) { store.Delete(item.Id); New(); status.Text="Reminder deleted."; } })),"ReminderDelete"); tools.Children.Add(delete); editor.Children.Add(tools);
        tools.Children.Add(ActionButton("Reload saved",()=>Execute(()=> { if(editing is { } item) Edit(store.List().Single(current=>current.Id==item.Id)); else New(); })));
        editor.Children.Add(Label("To do items without a due date stay in your list. Complete or delete them when finished."));
        filter.TextChanged+=(_,_)=>Refresh(); includeCompleted.Checked+=(_,_)=>Refresh(); includeCompleted.Unchecked+=(_,_)=>Refresh();
        PreviewKeyDown+=(_,e)=> { if(e.Key==Key.S && Keyboard.Modifiers==ModifierKeys.Control) { Save(); e.Handled=true; } else if(e.Key==Key.N && Keyboard.Modifiers==ModifierKeys.Control) { New(); e.Handled=true; } };
        store.Changed+=StoreChanged; Closed+=(_,_)=> { isClosed=true; store.Changed-=StoreChanged; };
        Loaded+=(_,_)=>
        {
            date.ApplyTemplate();
            if(date.Template.FindName("PART_TextBox",date) is System.Windows.Controls.Primitives.DatePickerTextBox dateText)
                dateText.Style=(Style)FindResource(typeof(System.Windows.Controls.Primitives.DatePickerTextBox));
            title.Focus();
        };
        Refresh(); New();
    }
    private void StoreChanged()
    {
        if(isClosed || Dispatcher.HasShutdownStarted) return;
        if(Dispatcher.CheckAccess()) Refresh(); else Dispatcher.BeginInvoke(new Action(()=> { if(!isClosed) Refresh(); }));
    }
    private void Refresh() => Execute(()=>
    {
        var all=store.List(); var selected=editing?.Id;
        var visible=all.Where(item=>(includeCompleted.IsChecked==true || !item.Completed) &&
            (filter.Text.Length==0 || item.Title.Contains(filter.Text,StringComparison.OrdinalIgnoreCase) || item.Notes.Contains(filter.Text,StringComparison.OrdinalIgnoreCase)))
            .OrderBy(item=>item.Completed).ThenBy(item=>item.EffectiveDueUtc ?? DateTimeOffset.MaxValue).ThenBy(item=>item.Title,StringComparer.CurrentCultureIgnoreCase).ToArray();
        refreshing=true;
        try
        {
            library.Items.Clear();
            foreach(var item in visible)
            {
                var panel=new StackPanel(); panel.Children.Add(new TextBlock { Text=(item.Completed?"✓  ":"")+item.Title,FontSize=14,TextWrapping=TextWrapping.Wrap,FontWeight=FontWeights.SemiBold });
                var summary=Label(item.Summary); summary.FontSize=11; summary.Margin=new Thickness(0,4,0,0); panel.Children.Add(summary);
                var row=new ListBoxItem { Content=panel,Tag=item }; library.Items.Add(row); if(item.Id==selected) library.SelectedItem=row;
            }
            count.Text=$"{all.Count(item=>!item.Completed)} active · {all.Count(item=>item.Completed)} completed · {all.Count}/{ReminderStore.MaximumItems} saved";
            if(visible.Length==0) library.Items.Add(new ListBoxItem { Content=Label(all.Count==0?"Your list is clear. Add your first reminder.":"No matching reminders."),IsEnabled=false });
        }
        finally { refreshing=false; }
        // Refresh lists without discarding an unsaved editor in another normal window.
        if(editing is { } previous && all.All(item=>item.Id!=previous.Id))
        {
            editing=null; editorHeading.Text="New reminder"; UpdateActions();
            status.Text="This reminder was deleted in another window. Your draft is kept; saving will create a new reminder.";
        }
    });
    private void Edit(ReminderItem item)
    {
        editing=item; editorHeading.Text="Edit reminder"; title.Text=item.Title; notes.Text=item.Notes;
        scheduled.IsChecked=item.DueUtc is not null; var due=(item.DueUtc??DateTimeOffset.Now).ToLocalTime(); date.SelectedDate=due.Date; time.Text=due.ToString("HH:mm",CultureInfo.InvariantCulture);
        UpdateActions(); status.Text=item.Summary;
    }
    private void UpdateActions()
    {
        complete.IsEnabled=delete.IsEnabled=editing is not null; complete.Content=editing?.Completed==true?"Reopen":"Complete";
        snooze.IsEnabled=editing is { Completed:false,DueUtc:not null };
    }
    private void New()
    {
        editing=null; library.SelectedItem=null; editorHeading.Text="New reminder"; title.Clear(); notes.Clear(); scheduled.IsChecked=false;
        date.SelectedDate=DateTime.Today; time.Text=DateTime.Now.AddHours(1).ToString("HH:mm",CultureInfo.InvariantCulture); UpdateActions(); title.Focus();
    }
    private void Save() => Execute(()=>
    {
        DateTimeOffset? due=null;
        if(scheduled.IsChecked==true)
        {
            if(date.SelectedDate is not { } day || !TimeSpan.TryParseExact(time.Text,"hh\\:mm",CultureInfo.InvariantCulture,out var clock)) throw new ArgumentException("Choose a date and enter a 24-hour time such as 09:30.");
            var local=DateTime.SpecifyKind(day.Date+clock,DateTimeKind.Unspecified);
            if(TimeZoneInfo.Local.IsInvalidTime(local)) throw new ArgumentException("This time is skipped by daylight saving. Choose another time.");
            var offset=TimeZoneInfo.Local.IsAmbiguousTime(local)?TimeZoneInfo.Local.GetAmbiguousTimeOffsets(local).Max():TimeZoneInfo.Local.GetUtcOffset(local);
            due=new DateTimeOffset(local,offset).ToUniversalTime();
        }
        var saved=store.Save(editing?.Id,title.Text,notes.Text,due,DateTimeOffset.UtcNow,editing?.ModifiedUtc); editing=saved;
        if(saved.Completed) includeCompleted.IsChecked=true; Refresh(); Edit(saved); status.Text="Saved locally. "+(due is null?"No scheduled alert.":"Alerts run while Corion is open; missed alerts appear on restart.");
    });
    private void Execute(Action action)
    {
        try { action(); status.Foreground=Muted; }
        catch(Exception error) when(error is System.IO.IOException or System.IO.InvalidDataException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        { status.Text=error.Message; status.Foreground=Brushes.Salmon; }
    }
}
