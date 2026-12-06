using System.Collections;
using System.Diagnostics;
using System.Reflection;
using CefSharp;
using CefSharp.Wpf.HwndHost;
using Corion.Shell;

// Real loopback documents, production observers and the actual default-policy sweep.
internal static class SleepSafetyIntegration
{
    const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    static object Get(object target, string name)
    {
        for (var type = target.GetType(); type is not null; type = type.BaseType)
        {
            if (type.GetProperty(name, All) is { } property) return property.GetValue(target)!;
            if (type.GetField(name, All) is { } field) return field.GetValue(target)!;
        }
        throw new Exception(name);
    }
    static void Set(object target, string name, object value) => target.GetType().GetProperty(name, All)!.SetValue(target, value);
    static object? Call(object target, string name, params object?[] args)
    {
        var method = target.GetType().GetMethods(All).First(m => m.Name == name && m.GetParameters().Length >= args.Length && m.GetParameters().Skip(args.Length).All(p => p.HasDefaultValue));
        return method.Invoke(target, method.GetParameters().Select((p, i) => i < args.Length ? args[i] : p.DefaultValue).ToArray());
    }
    static void Check(bool condition, string message) { if (!condition) throw new Exception(message); Console.WriteLine("PASS: " + message); }
    static async Task Wait(Func<Task<bool>> ready, string name, int seconds = 20)
    {
        var watch = Stopwatch.StartNew();
        while (!await ready()) { if (watch.Elapsed > TimeSpan.FromSeconds(seconds)) throw new TimeoutException(name); await Task.Delay(60); }
    }
    static async Task<object?> Js(ChromiumWebBrowser browser, string script)
    {
        var response = await browser.EvaluateScriptAsync(script).WaitAsync(TimeSpan.FromSeconds(5));
        if (!response.Success) throw new Exception(response.Message);
        return response.Result;
    }
    static ChromiumWebBrowser Browser(object tab) => (ChromiumWebBrowser)Get(tab, "Browser");
    static async Task<bool> CanSleep(object tab)
    {
        var task = (Task)Call(Get(tab, "Activity"), "ProbeAsync")!; await task.WaitAsync(TimeSpan.FromSeconds(10));
        return (bool)Get(Get(task, "Result"), "CanSleep");
    }
    static async Task Ready(object tab)
    {
        try
        {
            await Wait(() => Task.FromResult(Browser(tab).IsBrowserInitialized && Browser(tab).CanExecuteJavascriptInMainFrame &&
                Get(tab, "Activity") is { } activity && (bool)Get(activity, "IsReady")), "sleep fixture browser and observer");
        }
        catch (TimeoutException)
        {
            var b = Browser(tab);
            throw new TimeoutException($"sleep fixture browser and observer: init={b.IsBrowserInitialized} js={b.CanExecuteJavascriptInMainFrame} " +
                $"activity={(Get(tab, "Activity") is { } a ? Get(a, "IsReady") : "none")} private={Get(tab, "IsPrivate")} address={b.Address}");
        }
    }
    static async Task ReloadObserved(object tab)
    {
        // Observer coverage is future-only; explicit reload supplies a document
        // whose author code starts after the main/isolated hooks were installed.
        await Ready(tab);
        await Js(Browser(tab), "window.__sleepPreviousDocument=true;true");
        Browser(tab).Reload();
        await Wait(async () => Browser(tab).CanExecuteJavascriptInMainFrame && !Browser(tab).IsLoading &&
            await Js(Browser(tab), "window.__sleepPreviousDocument!==true && document.readyState==='complete'") is true, "observed fixture reload");
        await Wait(() => CanSleep(tab), "clean observed document sleep probe");
    }

    internal static async Task Run(MainWindow owner)
    {
        using var server = new SiteControlsFixtureServer();
        var original = Get(owner, "activeTab");
        var settings = Get(owner, "settings");
        var previousMinutes = (int)Get(Get(settings, "Current"), "HibernationMinutes");
        var added = new List<object>();
        try
        {
            Call(settings, "Update", "hibernationMinutes", 30);
            var active = Call(owner, "AddTab", server.Address + "active", true, false)!; added.Add(active);
            var guarded = Call(owner, "AddTab", server.Address + "guarded", false, false)!; added.Add(guarded);
            var privateTab = Call(owner, "AddTab", server.Address + "private", false, true)!; added.Add(privateTab);
            foreach (var tab in added) await Ready(tab);
            await ReloadObserved(active); await ReloadObserved(guarded);
            Check(await CanSleep(guarded), "clean fully observed loopback page can pass conservative sleep probing");
            foreach (var tab in added) Set(tab, "LastActivatedUtc", DateTime.UtcNow.AddHours(-1));
            Set(guarded, "IsPinned", true);
            await (Task)Call(owner, "HibernateInactiveTabsAsync")!;
            Check(added.All(tab => !(bool)Get(tab, "IsDormant")), "default thirty-minute sweep preserves active, pinned and private tabs");
            Set(guarded, "IsPinned", false); Set(guarded, "KeepAwake", true);
            await (Task)Call(owner, "HibernateInactiveTabsAsync")!;
            Check(!(bool)Get(guarded, "IsDormant"), "default sweep preserves explicit keep-awake");
            Set(guarded, "KeepAwake", false);
            await Js(Browser(guarded), "(()=>{const field=document.createElement('textarea');field.value='unfinished fixture work';document.body.append(field);field.dispatchEvent(new Event('input',{bubbles:true}));return true})()");
            Check(!await CanSleep(guarded), "unfinished textarea work rejects native sleep probe");
            await (Task)Call(owner, "HibernateInactiveTabsAsync")!;
            Check(!(bool)Get(guarded, "IsDormant"), "default inactivity sweep preserves unfinished form work");
            Set(guarded, "KeepAwake", true);
            await ReloadObserved(guarded);
            // Creating a context has no connected oscillator or destination and
            // therefore produces no audible sound or microphone access.
            await Js(Browser(guarded), "window.__sleepAudio=new AudioContext();true");
            await Wait(() => Task.FromResult((bool)Get(Get(guarded, "Activity"), "HasAudioOrMediaActivity")), "native WebAudio activity observation");
            Set(guarded, "KeepAwake", false);
            Check(!await CanSleep(guarded), "native WebAudio context rejects sleep without playing audible audio");
            await (Task)Call(owner, "HibernateInactiveTabsAsync")!;
            Check(!(bool)Get(guarded, "IsDormant"), "default inactivity sweep preserves native WebAudio activity");
            await Js(Browser(guarded), "window.__sleepAudio.close();true");
            await Js(Browser(active), "(()=>{const frame=document.createElement('iframe');frame.src='about:blank';document.body.append(frame);return true})()");
            await Wait(() => Task.FromResult(Browser(active).GetBrowser().GetFrameIdentifiers().Count() > 1), "unknown frame coverage");
            Check(!await CanSleep(active), "uncertified child-frame coverage fails closed");
            await Js(Browser(active), "document.querySelector('iframe').remove();true");
            Check(!await CanSleep(active), "removing a child frame does not erase unknown-media coverage protection");
            Check(!(bool)Get(privateTab, "IsDormant"), "private tab remains awake throughout default-policy checks");
        }
        finally
        {
            Call(settings, "Update", "hibernationMinutes", previousMinutes);
            Call(owner, "SelectTab", original);
            foreach (var tab in added)
            {
                // A failed assertion still waits native creation before cleanup.
                if (!Browser(tab).IsBrowserInitialized)
                    await Wait(() => Task.FromResult(Browser(tab).IsBrowserInitialized), "sleep fixture cleanup native readiness");
                var closed = (Task)Get(tab, "AllBrowsersClosed");
                Call(owner, "CloseTab", tab);
                await closed.WaitAsync(TimeSpan.FromSeconds(15));
            }
        }
    }
}
