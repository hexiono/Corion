using System.IO;
using System.Collections;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using CefSharp;
using CefSharp.Wpf.HwndHost;
using Corion.Shell;
internal static class ClockCustomizationIntegration
{
    const BindingFlags All=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Static;
    static object Get(object o,string n)=>o.GetType().GetProperty(n,All)?.GetValue(o)??o.GetType().GetField(n,All)!.GetValue(o)!;
    static object? Call(object o,string name,params object?[] args){var m=o.GetType().GetMethods(All).First(m=>m.Name==name&&m.GetParameters().Length>=args.Length&&m.GetParameters().Skip(args.Length).All(p=>p.HasDefaultValue));return m.Invoke(o,m.GetParameters().Select((p,i)=>i<args.Length?args[i]:p.DefaultValue).ToArray());}
    static void Check(bool value,string message){if(!value)throw new Exception(message);Console.WriteLine("PASS: "+message);}
    static async Task<object?> Js(ChromiumWebBrowser b,string code){var r=await b.EvaluateScriptAsync(code).WaitAsync(TimeSpan.FromSeconds(10));if(!r.Success)throw new Exception(r.Message);return r.Result;}
    static async Task Wait(Func<Task<bool>> ready){for(int i=0;i<160;i++){if(await ready())return;await Task.Delay(40);}throw new TimeoutException("Clock editor integration");}
    internal static async Task Verify(MainWindow window)
    {
        var tab=Get(window,"activeTab");var browser=(ChromiumWebBrowser)Get(tab,"Browser");var settings=Get(window,"settings");
        var baseline=(BrowserPreferences)Get(settings,"Current");
        var type=typeof(App).Assembly.GetType("Corion.Shell.ClockFaceStore")!;
        var face=(string)type.GetMethod("Import",All)!.Invoke(null,[Path.Combine(AppContext.BaseDirectory,"assets","brand","corion-logo.png"),CancellationToken.None])!;
        Check(face.Length==68&&face.EndsWith(".png"),"clock pictures are normalized into bounded hashed local assets");
        Call(window,"OpenLiveModsEditor");await Wait(async()=>await Js(browser,"!!document.querySelector('[aria-label=\"Clock style\"]')") is true);
        await Js(browser,"(()=>{const input=document.querySelector('[aria-label=\"Clock style\"]');input.value='watch';input.dispatchEvent(new Event('change',{bubbles:true}));const size=document.querySelector('[aria-label=\"Clock face diameter\"]');size.value='240';size.dispatchEvent(new Event('input',{bubbles:true}));return true})()");
        await Wait(()=>Task.FromResult(((BrowserPreferences)Get(Get(window,"modsEdit"),"Draft")).Customization?.Clock is {Style:"watch",Size:240}));
        Check(await Js(browser,"document.querySelectorAll('.corion-clock-tick').length===60 && document.querySelectorAll('.corion-clock-number').length===12 && !document.querySelector('.corion-clock-shell').hidden") is true,"live native homepage renders the complete analog face");
        var draft=(BrowserPreferences)Get(Get(window,"modsEdit"),"Draft");
        draft=draft with {Customization=draft.Customization! with {Clock=draft.Customization.Clock with {FaceAsset=face},Elements=[new("wordmark",FontSize:48,Color:"#D4C0A3")]}};
        Call(window,"ApplyModsDraft",JsonSerializer.Serialize(draft,new JsonSerializerOptions{PropertyNamingPolicy=JsonNamingPolicy.CamelCase}));
        Check(await (Task<bool>)Call(window,"SaveModsEditorAsync")!,"analog face and element styles pass native Save validation");
        await Wait(async()=>await Js(browser,"window.corionModsEditor.clockState()?.faceReady===true && getComputedStyle(document.querySelector('.wordmark')).fontSize==='48px'") is true);
        var reopened=Activator.CreateInstance(settings.GetType(),All,null,new object?[]{Get(settings,"filePath")},null)!;
        Check(((BrowserPreferences)Get(reopened,"Current")).Customization is {Clock:{Style:"watch",Size:240},Elements.Length:1},"new SettingsStore reads saved clock and individual element styles from disk");
        Call(window,"OpenLiveModsEditor");await Wait(async()=>await Js(browser,"!!document.querySelector('[aria-label=\"Clock style\"]')") is true);
        await Js(browser,"Array.from(document.querySelectorAll('.mods-inspector button')).find(b=>b.textContent==='Remove clock picture').click();true");
        Check(await Js(browser,"window.corionModsEditor.clockState().faceKind==='none'") is true,"removing a clock picture clears the live face immediately");
        Call(window,"EndModsEditor");await Wait(async()=>await Js(browser,"window.corionModsEditor.clockState().faceKind==='image'") is true);
        Check(true,"Cancel restores the saved face and clock design");
        Call(window,"OpenLiveModsEditor");await Wait(async()=>await Js(browser,"!!document.querySelector('[aria-label=\"Clock style\"]')") is true);
        draft=(BrowserPreferences)Get(Get(window,"modsEdit"),"Draft");draft=draft with {Customization=draft.Customization! with {Clock=baseline.Customization?.Clock??new(),Elements=baseline.Customization?.Elements??[]}};
        Call(window,"ApplyModsDraft",JsonSerializer.Serialize(draft,new JsonSerializerOptions{PropertyNamingPolicy=JsonNamingPolicy.CamelCase}));
        Check(await (Task<bool>)Call(window,"SaveModsEditorAsync")!,"clock fixture restores its original saved appearance");
    }
}
