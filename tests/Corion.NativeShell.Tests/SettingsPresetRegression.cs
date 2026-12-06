using System.IO;
using System.Reflection;
using CefSharp;
using CefSharp.Wpf.HwndHost;
using Corion.Shell;

internal static class SettingsPresetRegression
{
    const BindingFlags Flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
    static object Get(object o,string n)=>o.GetType().GetProperty(n,Flags)?.GetValue(o)??o.GetType().GetField(n,Flags)!.GetValue(o)!;
    static object? Call(object o,string n,params object?[] args)=>o.GetType().GetMethods(Flags).Single(m=>m.Name==n&&m.GetParameters().Length==args.Length).Invoke(o,args);
    static async Task<object?> Js(ChromiumWebBrowser b,string script){var r=await b.EvaluateScriptAsync(script);if(!r.Success)throw new Exception(r.Message);return r.Result;}
    static void Check(bool condition,string message){if(!condition)throw new Exception(message);Console.WriteLine("PASS: "+message);}
    static async Task Wait(Func<Task<bool>> predicate){for(int i=0;i<160;i++){if(await predicate())return;await Task.Delay(30);}throw new TimeoutException("Preset review regression");}

    internal static async Task Verify(MainWindow window,object services,string root)
    {
        var errors=new List<Exception>();var presets=Get(services,"AppearancePresets");
        var field=services.GetType().GetField("<AppearancePresets>k__BackingField",Flags)!;
        var path=Path.Combine(root,"appearance-presets.json");var bytes=File.ReadAllBytes(path);
        try
        {
            File.WriteAllText(path,"{invalid preserved fixture");
            field.SetValue(services,Activator.CreateInstance(presets.GetType(),true));
            var args=new object?[]{null};var values=(Array)window.GetType().GetMethod("ReadModsPresets",Flags)!.Invoke(window,args)!;
            Check(values.Length==1&&args[0] is string && File.ReadAllText(path)=="{invalid preserved fixture","corrupt preset library returns a safe fallback without rewriting bytes");
        }
        catch(Exception e){errors.Add(e);Console.WriteLine("FAIL review: corrupt preset fallback: "+e.GetBaseException().Message);}
        finally{field.SetValue(services,presets);File.WriteAllBytes(path,bytes);}

        async Task<ChromiumWebBrowser> Open()
        {
            Call(window,"OpenLiveModsEditor");var b=(ChromiumWebBrowser)Get(Get(window,"activeTab"),"Browser");
            await Wait(async()=>await Js(b,"!!document.querySelector('[aria-label=\"Preset name\"]')") is true);return b;
        }
        async Task Close(ChromiumWebBrowser b){Call(window,"EndModsEditor");await Wait(async()=>await Js(b,"!document.querySelector('.mods-inspector')") is true);}

        var browser=await Open();
        try
        {
            var count=((Array)Call(presets,"List")!).Length;
            await Js(browser,"(()=>{const c=document.querySelector('[aria-label=\"Focus accent\"]');c.value='#000000';c.dispatchEvent(new Event('input',{bubbles:true}));document.querySelector('[aria-label=\"Preset name\"]').value='Must not save stale';[...document.querySelectorAll('.mods-inspector button')].find(b=>b.textContent==='Save named appearance preset').click();return true})()");
            await Wait(async()=>((Array)Call(presets,"List")!).Length!=count || await Js(browser,"document.querySelector('.mods-status').textContent.includes('not accepted')") is true);
            Check(((Array)Call(presets,"List")!).Length==count,"rejected draft revision cannot save a stale named preset");
        }
        catch(Exception e){errors.Add(e);Console.WriteLine("FAIL review: stale preset: "+e.GetBaseException().Message);}
        finally{await Close(browser);}

        browser=await Open();
        var gate=Get(presets,"gate");using var entered=new ManualResetEventSlim();using var release=new ManualResetEventSlim();
        var holder=Task.Run(()=>{lock(gate){entered.Set();release.Wait();}});
        await Wait(()=>Task.FromResult(entered.IsSet));
        Task? operation=null;
        try
        {
            operation=(Task)Call(window,"ManageModsPresetAsync","preset.save","{\"name\":\"Canceled operation fixture\"}")!;
            Call(window,"EndModsEditor");Call(window,"OpenLiveModsEditor");
            window.GetType().GetField("modsEditBusy",Flags)!.SetValue(window,true);
            release.Set();await holder;
            try{await operation;}catch(OperationCanceledException){}
            Check((bool)Get(window,"modsEditBusy"),"retired preset completion cannot unlock a replacement editor operation");
        }
        catch(Exception e){errors.Add(e);Console.WriteLine("FAIL review: editor ownership: "+e.GetBaseException().Message);}
        finally
        {
            release.Set();await holder;
            if(operation is not null)try{await operation;}catch(OperationCanceledException){}
            window.GetType().GetField("modsEditBusy",Flags)!.SetValue(window,false);await Close(browser);
        }
        if(errors.Count>0)throw new AggregateException("Preset review regressions failed",errors);
    }
}
