using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using CefSharp;
using CefSharp.Wpf.HwndHost;
using Corion.Shell;

// Exercise the production UI/CDP path against a disposable HTTP origin and the fixture profile.
internal static class SiteControlsIntegration
{
    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    internal static async Task Verify(MainWindow window)
    {
        using var server = new SiteControlsFixtureServer();
        var original = Get(window, "activeTab")!;
        object? normal = null, privateTab = null;
        try
        {
            normal = Call(window, "AddTab", server.Address, true, false)!;
            var normalBrowser = (ChromiumWebBrowser)Get(normal, "Browser")!;
            await Ready(normalBrowser);
            await Js(normalBrowser, "localStorage.setItem('corion-clear-fixture','saved');document.cookie='corion_clear_fixture=saved;path=/';true");
            Call(window, "OpenSiteControls");
            var normalTool = Tool(window, "Site controls");
            await ClickClear(window, normalTool, confirm: false);
            Check(await Js(normalBrowser, "localStorage.getItem('corion-clear-fixture')==='saved' && document.cookie.includes('corion_clear_fixture=saved')") is true, "cancel site deletion preserves actual cookies and local storage");
            normalTool.Close();

            privateTab = Call(window, "AddTab", server.Address, true, true)!;
            var privateBrowser = (ChromiumWebBrowser)Get(privateTab, "Browser")!;
            await Ready(privateBrowser);
            Check(await Js(privateBrowser, "localStorage.getItem('corion-clear-fixture')===null && !document.cookie.includes('corion_clear_fixture=')") is true, "private context begins isolated from normal site data");
            await Js(privateBrowser, "localStorage.setItem('corion-clear-fixture','private');document.cookie='corion_clear_fixture=private;path=/';true");
            Call(window, "OpenSiteControls");
            var privateTool = Tool(window, "Site controls");
            await ClickClear(window, privateTool, confirm: true);
            await Wait(() => Task.FromResult(((TextBlock)Get(privateTool, "Status")!).Text.StartsWith("Cleared cookies", StringComparison.Ordinal)), "private site data clear response");
            Check(await Js(privateBrowser, "localStorage.getItem('corion-clear-fixture')===null && !document.cookie.includes('corion_clear_fixture=')") is true, "confirmed private deletion clears real private origin data");
            Check(await Js(normalBrowser, "localStorage.getItem('corion-clear-fixture')==='saved' && document.cookie.includes('corion_clear_fixture=saved')") is true, "private deletion preserves normal request context cookies and storage");
            privateTool.Close();

            Call(window, "SelectTab", normal);
            Call(window, "OpenSiteControls");
            var retired = Tool(window, "Site controls");
            normalBrowser.Load(server.Address + "next-document");
            await Wait(() => Task.FromResult(!window.OwnedWindows.Cast<Window>().Contains(retired)), "site controls retire on same-origin navigation");
            Console.WriteLine("PASS: real native site controls cancellation, scoped private cookies/storage clearing, saved-context isolation and navigation retirement.");
        }
        finally
        {
            foreach (var view in window.OwnedWindows.Cast<Window>().Where(w => w.Title is "Site controls" or "Clear site data?").ToArray()) view.Close();
            Call(window, "SelectTab", original);
            if (privateTab is not null) Call(window, "CloseTab", privateTab);
            if (normal is not null) Call(window, "CloseTab", normal);
        }
    }

    private static async Task ClickClear(MainWindow window, Window tool, bool confirm)
    {
        var body = (StackPanel)Get(tool, "Body")!;
        var clear = body.Children.OfType<Button>().Single(b => (string)b.Content == "Clear cookies and site storage…");
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
        var clicked = false;
        timer.Tick += (_, _) =>
        {
            var dialog = window.OwnedWindows.Cast<Window>().FirstOrDefault(w => w.Title == "Clear site data?");
            if (dialog is null) return;
            timer.Stop();
            var button = ((StackPanel)Get(dialog, "Body")!).Children.OfType<Button>().Single(b => (string)b.Content == (confirm ? "Clear this site's data" : "Cancel"));
            clicked = true; button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        };
        timer.Start();
        try { clear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Wait(() => Task.FromResult(clicked), "site clear confirmation"); }
        finally { timer.Stop(); }
    }
    private static Window Tool(MainWindow owner, string title) => owner.OwnedWindows.Cast<Window>().Single(w => w.Title == title);
    private static async Task Ready(ChromiumWebBrowser browser) => await Wait(async () => browser.IsBrowserInitialized && browser.CanExecuteJavascriptInMainFrame && await Js(browser, "location.protocol==='http:' && document.readyState==='complete'") is true, "fixture HTTP document");
    private static async Task<object?> Js(ChromiumWebBrowser browser, string script) { var response = await browser.EvaluateScriptAsync(script).WaitAsync(TimeSpan.FromSeconds(10)); if (!response.Success) throw new Exception(response.Message); return response.Result; }
    private static async Task Wait(Func<Task<bool>> ready, string description) { var clock = Stopwatch.StartNew(); while (!await ready()) { if (clock.Elapsed > TimeSpan.FromSeconds(15)) throw new TimeoutException(description); await Task.Delay(40); } }
    private static void Check(bool value, string description) { if (!value) throw new Exception(description); Console.WriteLine("PASS: " + description); }
    private static object? Get(object instance, string name) { for (var type = instance.GetType(); type is not null; type = type.BaseType) { var property = type.GetProperty(name, All); if (property is not null) return property.GetValue(instance); var field = type.GetField(name, All); if (field is not null) return field.GetValue(instance); } throw new Exception("Missing " + name); }
    private static object? Call(object instance, string name, params object?[] values) { var method = instance.GetType().GetMethods(All).First(m => m.Name == name && m.GetParameters().Length >= values.Length && m.GetParameters().Skip(values.Length).All(p => p.HasDefaultValue) && m.GetParameters().Take(values.Length).Select((p, index) => values[index] is null || p.ParameterType.IsInstanceOfType(values[index])).All(x => x)); return method.Invoke(instance, method.GetParameters().Select((p, index) => index < values.Length ? values[index] : p.DefaultValue).ToArray()); }

}

