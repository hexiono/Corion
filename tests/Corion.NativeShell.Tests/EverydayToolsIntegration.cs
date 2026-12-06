using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CefSharp;
using CefSharp.Wpf.HwndHost;
using Corion.Shell;

/// <summary>Runs against the real browser shell and its document bridge, in the fixture profile.</summary>
internal static class EverydayToolsIntegration
{
    private const BindingFlags All=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Static;
    internal static async Task Verify(MainWindow window)
    {
        var original=Get(window,"activeTab")!;
        var before=((IList)Get(window,"tabs")!).Cast<object>().ToHashSet();
        var app=(App)Application.Current;
        var calculatorButton=(Button)window.FindName("CalculatorButton");
        var reminderButton=(Button)window.FindName("RemindersButton");
        var utilities=(IDictionary)Get(window,"utilityButtons")!;
        Check(utilities.Contains("reminders") && utilities.Contains("calculator"),"both everyday tools register in native toolbar arrangement");
        Check(HasVector(calculatorButton) && HasVector(reminderButton),"bell and calculator use native vector fallback icons");
        Check(window.FindResource("RemindersGlyph") is Geometry && window.FindResource("CalculatorGlyph") is Geometry,"both toolbar glyph resources resolve");
        try
        {
            await VerifyChrome(window,original);
            calculatorButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var calculator=(Window)Get(window,"calculatorWindow")!;
            Check(calculator.IsVisible && ReferenceEquals(calculator.Owner,window),"calculator toolbar opens the owned native calculator");
            ((TextBox)calculator.FindName("CalculatorExpression")).Text="20% of 80";
            ((Button)calculator.FindName("CalculatorEquals")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(((TextBox)calculator.FindName("CalculatorResult")).Text=="16","live toolbar calculator parses percentages");
            Snapshot(calculator,"calculator-from-toolbar"); calculator.Close();
            reminderButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var reminders=(Window)Get(window,"remindersWindow")!;
            Check(reminders.IsVisible && ReferenceEquals(reminders.Owner,window),"bell toolbar opens the owned native reminder manager");
            ((Button)reminders.FindName("ReminderNew")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ((TextBox)reminders.FindName("ReminderTitle")).Text="Native toolbar fixture task";
            ((Button)reminders.FindName("ReminderSave")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var store=Get(app,"Reminders")!;
            Check(((IEnumerable)Call(store,"List")!).Cast<object>().Any(item=>string.Equals(Get(item,"Title") as string,"Native toolbar fixture task",StringComparison.Ordinal)),"bell manager saves to the application profile store");
            Snapshot(reminders,"reminders-from-toolbar");
            ((Button)reminders.FindName("ReminderDelete")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); reminders.Close();
            Check((bool)Get(window,"CanOpenProfileReminders")!,"normal browser context can manage profile reminders");
            var privateTab=Call(window,"AddTab",null,true,true)!;
            Check(!(bool)Get(window,"CanOpenProfileReminders")!,"private tab cannot expose normal reminder contents");
            Call(window,"SelectTab",original); Call(window,"CloseTab",privateTab);
            VerifyMigration(app);
            Call(window,"OpenSettingsTab"); var settingsTab=Get(window,"activeTab")!; var browser=(ChromiumWebBrowser)Get(settingsTab,"Browser")!;
            await Wait(async()=>browser.CanExecuteJavascriptInMainFrame && await Js(browser,"document.getElementById('open-calculator')?.disabled===false && document.getElementById('open-reminders')?.disabled===false") is true,"Settings everyday tools connect");
            Check(await Js(browser,"!!document.querySelector('#panel-general #open-calculator') && !!document.querySelector('#panel-general #open-reminders')") is true,"both native tools are reachable in Settings General");
            await Js(browser,"document.getElementById('open-calculator').click();true");
            await Wait(()=>Task.FromResult(Get(window,"calculatorWindow") is Window { IsVisible:true }),"Settings opens calculator");
            Check(true,"real Settings bridge opens calculator"); ((Window)Get(window,"calculatorWindow")!).Close();
            await Wait(async()=>await Js(browser,"document.getElementById('open-reminders').disabled===false") is true,"Settings reminder action ready");
            await Js(browser,"document.getElementById('open-reminders').click();true");
            await Wait(()=>Task.FromResult(Get(window,"remindersWindow") is Window { IsVisible:true }),"Settings opens reminders");
            Check(true,"real Settings bridge opens reminder management"); ((Window)Get(window,"remindersWindow")!).Close();
            await Wait(async()=>await Js(browser,"document.querySelector('[data-toolbar-id=calculator][data-toolbar-action=visibility]')?.disabled===false") is true,"Settings toolbar controls ready");
            Check(await Js(browser,"!!document.querySelector('[data-toolbar-id=reminders][data-toolbar-action=visibility]')") is true,"Settings toolbar arrangement includes reminder visibility");
            await Js(browser,"(()=>{const box=document.querySelector('[data-toolbar-id=calculator][data-toolbar-action=visibility]');box.checked=true;box.dispatchEvent(new Event('change',{bubbles:true}));return true})()");
            await Wait(()=>Task.FromResult(calculatorButton.Visibility==Visibility.Collapsed),"hide calculator toolbar");
            Check(true,"Settings saves and applies calculator toolbar visibility");
            await Wait(async()=>await Js(browser,"document.querySelector('[data-toolbar-id=calculator][data-toolbar-action=visibility]')?.disabled===false") is true,"Settings toolbar save settled");
            await Js(browser,"(()=>{const box=document.querySelector('[data-toolbar-id=calculator][data-toolbar-action=visibility]');box.checked=false;box.dispatchEvent(new Event('change',{bubbles:true}));return true})()");
            await Wait(()=>Task.FromResult(calculatorButton.Visibility==Visibility.Visible),"restore calculator toolbar");
            Check(true,"Settings restores calculator toolbar visibility");
            var wide=window.Width;
            try
            {
                // Reminders is hidden by default since the 4.35 UI (ToolbarHiddenItems): narrowing must not change it either way.
                var bellShown=reminderButton.IsVisible;
                window.Width=860; await Task.Delay(90); window.UpdateLayout();
                Check(calculatorButton.IsVisible && reminderButton.IsVisible==bellShown && ((TextBox)window.FindName("AddressBar")).ActualWidth>150,$"narrow toolbar keeps calculator, bell state and usable address entry (calc {calculatorButton.IsVisible}, bell {reminderButton.IsVisible}/{bellShown}, address {((TextBox)window.FindName("AddressBar")).ActualWidth:0} px)");
            }
            finally { window.Width=wide; }
        }
        finally
        {
            if(Get(window,"calculatorWindow") is Window calculator) calculator.Close();
            if(Get(window,"remindersWindow") is Window reminders) reminders.Close();
            Call(window,"SelectTab",original);
            foreach(var tab in ((IList)Get(window,"tabs")!).Cast<object>().Where(tab=>!before.Contains(tab)).ToArray()) Call(window,"CloseTab",tab);
        }
    }
    private static async Task VerifyChrome(MainWindow window,object originalTab)
    {
        var settings=Get(window,"settings")!; var baseline=(BrowserPreferences)Get(settings,"Current")!;
        var originalFont=window.FontFamily.Source; var originalBackground=((SolidColorBrush)window.FindResource("ChromeBackground")).Color;
        var originalInput=((SolidColorBrush)window.FindResource("ChromeInput")).Color; var originalText=((SolidColorBrush)window.FindResource("ChromeText")).Color;
        Check(window.FindResource("ChromeButtonCornerRadius") is CornerRadius,"native shell exposes dynamic button corner resources");
        var browser=(ChromiumWebBrowser)Get(originalTab,"Browser")!;
        Call(window,"OpenLiveModsEditor");
        await Wait(async()=>await Js(browser,"!!document.querySelector('[aria-label=\"Browser interface font\"]')") is true,"shell Mods controls load");
        async Task Preview()
        {
            await Js(browser,"(()=>{const set=(name,value,event)=>{const el=document.querySelector('[aria-label=\"'+name+'\"]');el.value=value;el.dispatchEvent(new Event(event,{bubbles:true}));};set('Browser interface font','mono','change');set('Toolbar background color','#202a34','input');set('Address field color','#101820','input');set('Browser text color','#e6f0ff','input');set('Toolbar button corners','10','input');set('Address field corners','12','input');return true})()");
            await Wait(()=>Task.FromResult(window.FontFamily.Source=="Consolas" && ((SolidColorBrush)window.FindResource("ChromeBackground")).Color==Color.FromRgb(32,42,52)),"shell draft reaches native UI");
        }
        await Preview();
        Check(((SolidColorBrush)window.FindResource("ChromeInput")).Color==Color.FromRgb(16,24,32) && ((SolidColorBrush)window.FindResource("ChromeText")).Color==Color.FromRgb(230,240,255),"native shell previews address and text colors");
        var calculator=(Button)window.FindName("CalculatorButton"); calculator.ApplyTemplate();
        Check(((Border)calculator.Template.FindName("Hover",calculator)).CornerRadius.TopLeft==10 && ((Border)window.FindName("AddressSurface")).CornerRadius.TopLeft==12,"button and address corner controls update rendered native surfaces");
        await Js(browser,"Array.from(document.querySelectorAll('.mods-actions button')).find(button=>button.textContent==='Cancel').click();true");
        await Wait(()=>Task.FromResult(Get(window,"modsEdit") is null),"cancel shell preview");
        Check(window.FontFamily.Source==originalFont && ((SolidColorBrush)window.FindResource("ChromeBackground")).Color==originalBackground && ((SolidColorBrush)window.FindResource("ChromeInput")).Color==originalInput && ((SolidColorBrush)window.FindResource("ChromeText")).Color==originalText,"Cancel restores all native shell font and color resources");
        Check(((BrowserPreferences)Get(settings,"Current")!).Customization?.Chrome==baseline.Customization?.Chrome,"Cancel preserves saved shell options");
        Call(window,"OpenLiveModsEditor");
        await Wait(async()=>await Js(browser,"!!document.querySelector('[aria-label=\"Browser interface font\"]')") is true,"reopen shell Mods controls");
        await Preview();
        await Js(browser,"Array.from(document.querySelectorAll('.mods-actions button')).find(button=>button.textContent==='Save').click();true");
        await Wait(()=>Task.FromResult(Get(window,"modsEdit") is null),"save shell customization");
        Check(((BrowserPreferences)Get(settings,"Current")!).Customization?.Chrome is { Font:"mono",Background:"#202A34",Input:"#101820",Text:"#E6F0FF",ButtonRadius:10,AddressRadius:12 },"Save persists native shell choices through the real Mods bridge");
        Call(settings,"Update","uiContrast","high"); await Task.Delay(80);
        Check(((SolidColorBrush)window.FindResource("ChromeText")).Color==Colors.White && ((SolidColorBrush)window.FindResource("ChromeBackground")).Color!=Color.FromRgb(32,42,52) && ((SolidColorBrush)window.FindResource("ChromeInput")).Color!=Color.FromRgb(16,24,32),"high contrast takes priority over custom shell colors");
        Call(settings,"Update","uiContrast",baseline.UiContrast); await Task.Delay(60);
        Call(window,"OpenLiveModsEditor");
        await Wait(async()=>await Js(browser,"!!document.querySelector('[aria-label=\"Browser interface font\"]')") is true,"shell reset controls load");
        await Js(browser,"Array.from(document.querySelectorAll('.mods-inspector button')).find(button=>button.textContent==='Reset browser interface').click();true");
        await Wait(()=>Task.FromResult(window.FontFamily.Source.StartsWith("Segoe UI",StringComparison.Ordinal) && ((CornerRadius)window.FindResource("ChromeButtonCornerRadius")).TopLeft==6),"reset shell preview");
        Check(((Border)window.FindName("AddressSurface")).CornerRadius.TopLeft==6,"shell reset previews default address corners");
        // Restore the fixture baseline without changing the user's persisted profile.
        var draft=(BrowserPreferences)Get(Get(window,"modsEdit")!,"Draft")!;
        draft=draft with { Customization=draft.Customization! with { Chrome=baseline.Customization?.Chrome??new() } };
        Call(window,"ApplyModsDraft",JsonSerializer.Serialize(draft,new JsonSerializerOptions { PropertyNamingPolicy=JsonNamingPolicy.CamelCase }));
        Check(await (Task<bool>)Call(window,"SaveModsEditorAsync")!,"fixture restores its original shell design");
    }
    private static void VerifyMigration(App app)
    {
        var type=typeof(App).Assembly.GetType("Corion.Shell.SettingsStore")!;
        var paths=typeof(App).Assembly.GetType("Corion.Shell.ProfilePaths")!;
        var directory=(string)paths.GetProperty("DataDirectory",All)!.GetValue(null)!;
        var file=Path.Combine(directory,"everyday-toolbar-migration.json");
        try
        {
            foreach(var order in new[] { new[] { "logins","dock","extensions","downloads","settings","menu" },new[] { "player","music","logins","dock","extensions","downloads","settings","menu" } })
            {
                File.WriteAllText(file,JsonSerializer.Serialize(new BrowserPreferences { ToolbarOrder=order,ToolbarHiddenItems=["logins"] },new JsonSerializerOptions { PropertyNamingPolicy=JsonNamingPolicy.CamelCase }));
                var store=Activator.CreateInstance(type,All,null,[file],null)!;
                Check(Get(store,"LoadError") is null,"legacy "+order.Length+"-tool settings load successfully");
                var current=(BrowserPreferences)Get(store,"Current")!;
                Check(current.ToolbarOrder.Length==10 && current.ToolbarOrder.Contains("reminders") && current.ToolbarOrder.Contains("calculator") && current.ToolbarOrder[^1]=="menu" && current.ToolbarHiddenItems.SequenceEqual(["logins"]),"legacy toolbar gains both tools and preserves hidden choices");
                Call(store,"Update","toolbarHiddenItems",new[] { "reminders","calculator" });
                var reloaded=Activator.CreateInstance(type,All,null,[file],null)!;
                Check(((BrowserPreferences)Get(reloaded,"Current")!).ToolbarHiddenItems.SequenceEqual(["reminders","calculator"]),"both new tools can be hidden durably");
            }
        }
        finally { File.Delete(file); }
    }
    private static bool HasVector(DependencyObject node)
    {
        if(node is System.Windows.Shapes.Path { Data:not null }) return true;
        // A toolbar button that is hidden by default has no template yet; its icon is still its content.
        if(node is ContentControl { Content: DependencyObject content } && HasVector(content)) return true;
        for(var i=0;i<VisualTreeHelper.GetChildrenCount(node);i++) if(HasVector(VisualTreeHelper.GetChild(node,i))) return true;
        return false;
    }
    private static object? Get(object owner,string name)
    {
        for(var type=owner.GetType();type is not null;type=type.BaseType)
        { if(type.GetProperty(name,All) is { } property) return property.GetValue(owner); if(type.GetField(name,All) is { } field) return field.GetValue(owner); }
        throw new InvalidOperationException("Missing fixture member "+name);
    }
    private static object? Call(object owner,string name,params object?[] values)
    {
        var method=owner.GetType().GetMethods(All).First(method=>method.Name==name && method.GetParameters().Length>=values.Length && method.GetParameters().Skip(values.Length).All(parameter=>parameter.HasDefaultValue) && method.GetParameters().Take(values.Length).Select((parameter,index)=>values[index] is null || parameter.ParameterType.IsInstanceOfType(values[index])).All(match=>match));
        return method.Invoke(owner,method.GetParameters().Select((parameter,index)=>index<values.Length?values[index]:parameter.DefaultValue).ToArray());
    }
    private static async Task<object?> Js(ChromiumWebBrowser browser,string code)
    {
        var result=await browser.EvaluateScriptAsync(code).WaitAsync(TimeSpan.FromSeconds(10)); if(!result.Success) throw new InvalidOperationException(result.Message); return result.Result;
    }
    private static async Task Wait(Func<Task<bool>> ready,string description)
    {
        var clock=Stopwatch.StartNew(); while(!await ready()) { if(clock.Elapsed>TimeSpan.FromSeconds(20)) throw new TimeoutException(description); await Task.Delay(40); }
    }
    private static void Check(bool condition,string description) { if(!condition) throw new InvalidOperationException(description); Console.WriteLine("PASS: "+description); }
    private static void Snapshot(Window window,string name)
    {
        window.UpdateLayout(); var bitmap=new RenderTargetBitmap((int)window.ActualWidth,(int)window.ActualHeight,96,96,PixelFormats.Pbgra32); bitmap.Render(window);
        var encoder=new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap)); Directory.CreateDirectory("obj/everyday-toolbar-checks"); using var output=File.Create("obj/everyday-toolbar-checks/"+name+".png"); encoder.Save(output);
    }
}
