using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using System.Windows.Controls;
using Corion.Shell;

internal static class DefaultSpeedIntegration
{
    private const BindingFlags All=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Static;
    internal static void BeforeFirstDocument(MainWindow window, object services)
    {
        Check(!(bool)Get(Get(services,"Logins"),"loaded"),"startup does not read or decrypt the unused login vault");
        Check(!(bool)Get(services,"OptionalMaintenanceStarted"),"optional research maintenance does not compete with first document startup");
        Check(!((DispatcherTimer)Get(window,"musicWidgetTimer")).IsEnabled,"idle startup has no periodic music-discovery timer");
    }
    internal static async Task AfterFirstDocument(MainWindow window,object services)
    {
        var clock=Stopwatch.StartNew();
        while (!(bool)Get(services,"OptionalMaintenanceStarted") || !(bool)Get(window,"watchScheduleKnown"))
        { if(clock.Elapsed>TimeSpan.FromSeconds(15)) throw new TimeoutException("Deferred startup maintenance");await Task.Delay(30); }
        Check(!(bool)Get(Get(services,"Logins"),"loaded"),"first page and deferred indexing leave saved passwords unopened");
        Check(!((DispatcherTimer)Get(window,"watchTimer")).IsEnabled,"empty Watch library has no periodic scheduler wakeups");
        var bookmarks=(List<BookmarkEntry>)Get(services,"Bookmarks");
        var originalBookmarks=bookmarks.ToArray();
        var settings=Get(window,"settings");
        var oldBarMode=(string)Get(Get(settings,"Current"),"BookmarksBarMode");
        try
        {
            bookmarks.AddRange(Enumerable.Range(0,1000).Select(i=>new BookmarkEntry("Speed fixture "+i,"https://example.com/bookmark/"+i)));
            Call(settings,"Update","bookmarksBarMode","always");
            Call(window,"RefreshBookmarksBar");
            var bar=(StackPanel)Get(window,"FavouritesItems");
            Check(bar.Children.Count<=25 && bar.Children.OfType<Button>().Any(button=>Equals(button.Content,"More bookmarks…")),
                "1000 saved bookmarks create at most24 strip entries plus access to the full manager");
        }
        finally
        {
            bookmarks.Clear();bookmarks.AddRange(originalBookmarks);
            Call(settings,"Update","bookmarksBarMode",oldBarMode);Call(window,"RefreshBookmarksBar");
        }
        var watches=Get(services,"Watches");
        var recordId=Guid.NewGuid().ToString("N");
        var record=JsonSerializer.Deserialize(JsonSerializer.Serialize(new { Id=recordId,
            Source=new { Id=Guid.NewGuid().ToString("N"),Address="https://example.com/default-speed",Title="Speed fixture",AccessedAt=DateTimeOffset.UtcNow },
            Anchor=new { Exact="fixture",Prefix="",Suffix="" },Target=new { Selector="#fixture",Tag="DIV",Before="",After="" },Baseline="fixture",IntervalMinutes=30,Paused=false }),
            typeof(MainWindow).Assembly.GetType("Corion.Shell.WatchRecord")!)!;
        Call(watches,"Save",record,Get(watches,"Generation"),true);
        await Wait(()=> (bool)Get(window,"hasScheduledWatches"),"Watch schedule activation");
        Check(true,"adding an eligible watch reactivates schedule discovery without a settings change");
        Call(watches,"SetPaused",recordId,true);
        await Wait(()=>!(bool)Get(window,"hasScheduledWatches"),"Watch schedule pause");
        Check(!((DispatcherTimer)Get(window,"watchTimer")).IsEnabled,"pausing every watch stops optional scheduling");
        Call(watches,"SetPaused",recordId,false);
        await Wait(()=> (bool)Get(window,"hasScheduledWatches"),"Watch reactivation");
        Call(watches,"Remove",recordId);
        await Wait(()=>!(bool)Get(window,"hasScheduledWatches"),"Last Watch removal");
        Check(!((DispatcherTimer)Get(window,"watchTimer")).IsEnabled,"removing the last eligible watch stops optional scheduling");
        Call(watches,"Clear");
    }
    private static async Task Wait(Func<bool> ready,string name)
    {var watch=Stopwatch.StartNew();while(!ready()){if(watch.Elapsed>TimeSpan.FromSeconds(5))throw new TimeoutException(name);await Task.Delay(30);}}
    private static object Get(object o,string n)
    {for(var t=o.GetType();t!=null;t=t.BaseType){var p=t.GetProperty(n,All);if(p!=null)return p.GetValue(o)!;var f=t.GetField(n,All);if(f!=null)return f.GetValue(o)!;}throw new Exception(n);}
    private static object? Call(object o,string n,params object?[] a)
    {var m=o.GetType().GetMethods(All).First(m=>m.Name==n&&m.GetParameters().Length>=a.Length&&m.GetParameters().Skip(a.Length).All(p=>p.HasDefaultValue));return m.Invoke(o,m.GetParameters().Select((p,i)=>i<a.Length?a[i]:p.DefaultValue).ToArray());}
    private static void Check(bool value,string text){if(!value)throw new Exception(text);Console.WriteLine("PASS: "+text);}
}
