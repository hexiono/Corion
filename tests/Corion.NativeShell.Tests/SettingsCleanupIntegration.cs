using System.IO;
using System.Reflection;
using System.Text.Json;
using CefSharp;
using CefSharp.Wpf.HwndHost;
using Corion.Shell;

internal static class SettingsCleanupIntegration
{
    const BindingFlags All=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Static;
    static object Get(object o,string name) => o.GetType().GetProperty(name,All)?.GetValue(o) ?? o.GetType().GetField(name,All)!.GetValue(o)!;
    static object? Call(object o,string name,params object?[] args) => o.GetType().GetMethods(All).Single(m=>m.Name==name&&m.GetParameters().Length==args.Length).Invoke(o,args);
    static void Check(bool value,string message){if(!value)throw new Exception(message);Console.WriteLine("PASS: "+message);}
    static async Task<object?> Js(ChromiumWebBrowser browser,string code){var value=await browser.EvaluateScriptAsync(code);if(!value.Success)throw new Exception(value.Message);return value.Result;}
    static async Task Until(Func<Task<bool>> predicate){for(var i=0;i<120;i++){if(await predicate())return;await Task.Delay(50);}throw new TimeoutException("Settings cleanup bridge");}
    static readonly JsonSerializerOptions Json=new(){PropertyNamingPolicy=JsonNamingPolicy.CamelCase};

    internal static async Task Verify(MainWindow window,object services,string root)
    {
        var store=Get(window,"settings");var storeType=store.GetType();
        foreach(var (enabled,hidden) in new[]{(true,true),(true,false),(false,true),(false,false)})
        {
            var path=Path.Combine(root,$"legacy-widget-{enabled}-{hidden}.json");
            File.WriteAllText(path,"{\"musicWidgetEnabled\":"+enabled.ToString().ToLowerInvariant()+",\"customization\":{\"musicWidgetHidden\":"+hidden.ToString().ToLowerInvariant()+"}}");
            var old=File.ReadAllText(path);
            var migrated=Activator.CreateInstance(storeType,All,null,[path],null)!;
            Check(((BrowserPreferences)Get(migrated,"Current")).MusicWidgetEnabled==(enabled&&!hidden),"legacy visibility preserves effective state");
            Check(File.ReadAllText(path)==old,"loading a legacy design does not rewrite the saved file");
            Call(migrated,"Update","musicWidgetEnabled",true);
            var reopened=Activator.CreateInstance(storeType,All,null,[path],null)!;
            Check(((BrowserPreferences)Get(reopened,"Current")).MusicWidgetEnabled && !File.ReadAllText(path).Contains("musicWidgetHidden"),"one saved widget switch survives restart without an inverse preference");
        }
        var baseline=(BrowserPreferences)Get(store,"Current");
        var presets=Get(services,"AppearancePresets");var presetType=typeof(App).Assembly.GetType("Corion.Shell.AppearancePreset")!;
        var id=Guid.NewGuid().ToString("N");
        var oldPreset=Activator.CreateInstance(presetType,[id,"Legacy 3.20 preset",baseline.Appearance! with {ClockFont="mono"}])!;
        Call(presets,"Save",oldPreset);
        Call(window,"OpenAppearanceEditor");
        var browser=(ChromiumWebBrowser)Get(Get(window,"activeTab"),"Browser");
        await Until(async()=>await Js(browser,"!!document.querySelector('[aria-label=\"Saved appearance preset\"]')") is true);
        Check(await Js(browser,"[...document.querySelector('[aria-label=\"Saved appearance preset\"]').options].some(o=>o.textContent==='Legacy 3.20 preset')") is true,"legacy preset library is available in live Mods");
        await Js(browser,"(()=>{document.querySelector('[aria-label=\"Preset name\"]').value='Native new preset';[...document.querySelectorAll('.mods-inspector button')].find(b=>b.textContent==='Save named appearance preset').click();return true})()");
        await Until(()=>Task.FromResult(((Array)Call(presets,"List")!).Cast<object>().Any(p=>(string)Get(p,"Name")=="Native new preset")));
        var created=((Array)Call(presets,"List")!).Cast<object>().Single(p=>(string)Get(p,"Name")=="Native new preset");
        var createdId=(string)Get(created,"Id");
        await Until(async()=>await Js(browser,"[...document.querySelector('[aria-label=\"Saved appearance preset\"]').options].some(o=>o.value==='"+createdId+"') && !document.querySelector('.mods-save').disabled") is true);
        Check(((Array)Call(presets,"List")!).Cast<object>().Any(p=>(string)Get(p,"Id")==id),"saving a named Mods preset preserves the existing library");
        await Js(browser,"(()=>{document.querySelector('[aria-label=\"Saved appearance preset\"]').value='"+createdId+"';[...document.querySelectorAll('.mods-inspector button')].find(b=>b.textContent==='Delete named preset').click();return true})()");
        await Until(async()=>await Js(browser,"![...document.querySelector('[aria-label=\"Saved appearance preset\"]').options].some(o=>o.value==='"+createdId+"') && !document.querySelector('.mods-save').disabled") is true);
        Check(((Array)Call(presets,"List")!).Cast<object>().Any(p=>(string)Get(p,"Id")==id),"deleting the selected new preset retains legacy presets");
        await Js(browser,"(()=>{const s=document.querySelector('[aria-label=\"Saved appearance preset\"]');s.value='"+id+"';[...document.querySelectorAll('.mods-inspector button')].find(b=>b.textContent==='Preview appearance preset').click();return true})()");
        await Until(()=>Task.FromResult(((BrowserPreferences)Get(Get(window,"modsEdit"),"Draft")).Appearance!.ClockFont=="mono"));
        Call(window,"EndModsEditor");
        await Until(async()=>await Js(browser,"!document.querySelector('.mods-inspector')") is true);
        Check(((BrowserPreferences)Get(store,"Current")).Appearance==baseline.Appearance,"Cancel restores saved appearance after a legacy preset preview");
        Call(window,"ShowNativeCustomization");
        await Until(async()=>await Js(browser,"[...document.querySelectorAll('.mods-inspector label')].some(l=>l.textContent==='Show music widget')") is true);
        Check(Get(window,"modsEdit") is not null,"old standalone customization route opens the same live Mods editor");
        await Js(browser,"(()=>{const l=[...document.querySelectorAll('.mods-inspector label')].find(l=>l.textContent==='Show music widget');l.querySelector('input').click();return true})()");
        await Until(()=>Task.FromResult(((BrowserPreferences)Get(Get(window,"modsEdit"),"Draft")).MusicWidgetEnabled!=baseline.MusicWidgetEnabled));
        Check((bool)Get(window,"MusicWidgetAllowed")==!baseline.MusicWidgetEnabled && ((BrowserPreferences)Get(store,"Current")).MusicWidgetEnabled==baseline.MusicWidgetEnabled,"widget preview and saved visibility are transactional");
        Call(window,"EndModsEditor");
        await Until(async()=>await Js(browser,"!document.querySelector('.mods-inspector')") is true);
        Check((bool)Get(window,"MusicWidgetAllowed")==baseline.MusicWidgetEnabled,"widget Cancel restores visibility");
        Call(window,"OpenLiveModsEditor");
        await Until(async()=>await Js(browser,"!!document.querySelector('[aria-label=\"Download RGB (#RRGGBB)\"]')") is true);
        var draft=(BrowserPreferences)Get(Get(window,"modsEdit"),"Draft");
        draft=draft with {MusicWidgetEnabled=!baseline.MusicWidgetEnabled,Appearance=draft.Appearance! with {DownloadAccent="#123456"}};
        Call(window,"ApplyModsDraft",JsonSerializer.Serialize(draft,Json),(long?)null);
        Check(await (Task<bool>)Call(window,"SaveModsEditorAsync")!,"canonical widget and download color save from Mods");
        var disk=Activator.CreateInstance(storeType,All,null,[Get(store,"filePath")],null)!;
        Check(((BrowserPreferences)Get(disk,"Current")) is {DownloadRingColor:"#123456"} saved && saved.MusicWidgetEnabled==!baseline.MusicWidgetEnabled,"Mods appearance and music switch persist on disk");
        Call(window,"OpenLiveModsEditor");
        await Until(()=>Task.FromResult(window.GetType().GetField("modsEdit",All)!.GetValue(window)!=null));
        Call(window,"ApplyModsDraft",JsonSerializer.Serialize(baseline with {Appearance=baseline.Appearance??draft.Appearance},Json),(long?)null);
        Check(await (Task<bool>)Call(window,"SaveModsEditorAsync")!,"cleanup fixture restores its original design");
        Call(presets,"Remove",id);
    }
}
