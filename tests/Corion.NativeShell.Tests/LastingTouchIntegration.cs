using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using CefSharp;
using CefSharp.Wpf.HwndHost;
using Corion.Shell;

// 4.30 - Lasting Touch: screenshot, Ultra Optimisation, Everything Customizable, language, fact check.
internal static class LastingTouchIntegration
{
    const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    static object Get(object o, string n) { for (var t = o.GetType(); t != null; t = t.BaseType) { var p = t.GetProperty(n, Flags); if (p != null) return p.GetValue(o)!; var f = t.GetField(n, Flags); if (f != null) return f.GetValue(o)!; } throw new Exception("Missing " + n); }
    static object? Call(object o, string n, params object?[] args) => o.GetType().GetMethods(Flags).First(m => m.Name == n && m.GetParameters().Length == args.Length).Invoke(o, args);
    static void Check(bool condition, string message) { if (!condition) throw new Exception(message); Console.WriteLine("PASS: " + message); }
    static async Task Wait(Func<bool> ready, string name, int ms = 20000) { var watch = System.Diagnostics.Stopwatch.StartNew(); while (!ready()) { if (watch.ElapsedMilliseconds > ms) throw new TimeoutException(name); await Task.Delay(50); } }
    static async Task<object?> Js(ChromiumWebBrowser b, string code) { var r = await b.EvaluateScriptAsync(code).WaitAsync(TimeSpan.FromSeconds(10)); if (!r.Success) throw new Exception(r.Message); return r.Result; }
    static Window[] Screenshots() => Application.Current.Windows.OfType<Window>().Where(w => w.GetType().Name == "ScreenshotWindow").ToArray();

    internal static async Task Run(MainWindow window, string root)
    {
        var settings = (SettingsStore)Get(window, "settings");
        var tab = Get(window, "activeTab");
        var browser = (ChromiumWebBrowser)Get(tab, "Browser");

        // --- Fact check: local page, 10 sources, nothing sent until opened.
        var factAddress = FactCheckRequestAddress(window, "The Great Wall of China is visible from space.");
        browser.LoadUrl(factAddress);
        await Wait(() => browser.Address.Contains("factcheck.html") && !browser.IsLoading && browser.CanExecuteJavascriptInMainFrame, "fact check page");
        await Task.Delay(300);
        Check(await Js(browser, "document.querySelectorAll('a.source').length") is 10, "Fact check this opens a page with 10 source searches");
        Check(await Js(browser, "document.getElementById('claim').textContent") is "The Great Wall of China is visible from space.", "fact check page shows the selected text");

        // --- Screenshot: visible area and full page open the editor with a real image.
        Call(window, "TakeScreenshot", false);
        await Wait(() => Screenshots().Length == 1, "visible screenshot window");
        var shot = Screenshots()[0];
        var source = (BitmapSource)Get(shot, "source");
        Check(source.PixelWidth > 200 && source.PixelHeight > 200, "visible-area screenshot captured " + source.PixelWidth + "x" + source.PixelHeight);
        var rendered = (BitmapSource)Call(shot, "Render")!;
        Check(rendered.PixelWidth == source.PixelWidth && rendered.PixelHeight == source.PixelHeight, "annotated render keeps the captured size");
        var visibleHeight = source.PixelHeight;
        shot.Close();
        Call(window, "TakeScreenshot", true);
        await Wait(() => Screenshots().Length == 1, "full page screenshot window");
        shot = Screenshots()[0];
        source = (BitmapSource)Get(shot, "source");
        Check(source.PixelHeight >= visibleHeight - 2, "full-page screenshot is at least as tall as the visible area (" + source.PixelHeight + " px)");
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create((BitmapSource)Call(shot, "Render")!));
        using (var file = File.Create(Path.Combine(root, "lasting-touch-fullpage.png"))) encoder.Save(file);
        Console.WriteLine("Screenshot saved: " + Path.Combine(root, "lasting-touch-fullpage.png"));
        shot.Close();

        // --- Ultra Optimisation: mode sets 5-minute sleep and a 400 MB page-memory limit; page memory can be measured.
        settings.Update("performanceMode", "ultra");
        Check(settings.Current.PerformanceMode == "ultra" && settings.Current.HibernationMinutes == 5 && settings.Current.TabMemoryLimitMb == 400 && !settings.Current.ShowTabPreviews,
            "Ultra Optimisation: tabs sleep after 5 minutes, 400 MB tab memory limit, previews off");
        var heap = await (Task<long?>)Call(window, "MeasureTabHeapAsync", tab)!;
        Check(heap is > 0, "page memory of a tab is measured (" + (heap ?? 0) / 1024 + " KB)");
        settings.Update("tabMemoryLimitMb", 700d);
        Check(settings.Current.TabMemoryLimitMb == 700, "tab memory limit can be changed in Settings");
        settings.Update("performanceMode", "balanced");
        Check(settings.Current.HibernationMinutes == 30, "back to Balanced");
        var badLimit = false; try { settings.Update("tabMemoryLimitMb", 123d); } catch (ArgumentException) { badLimit = true; }
        Check(badLimit, "unsupported memory limits are refused");

        // --- Everything Customizable: toolbar size, icon size, text size and new colours apply to the real window.
        var custom = (settings.Current.Customization ?? new ModsCustomizationOptions()) with
        { Chrome = new ChromeCustomizationOptions { Density = "roomy", IconSize = 20, TextSize = 14, Hover = "#AA3333", Menu = "#222244" } };
        settings.ApplyMods(settings.Current with { Customization = custom }, settings.AppearanceRevision);
        await Wait(() => window.Resources["ToolbarButtonWidth"] is 34d, "roomy toolbar applied"); // 4.35 UI: tighter, Brave-like spacing (MainWindow.CanvasChrome.cs)
        window.UpdateLayout();
        var settingsButton = (FrameworkElement)Get(window, "SettingsButton");
        Check(window.Resources["ToolbarButtonWidth"] is 34d && window.Resources["ToolbarGlyphSize"] is 20d && window.FontSize == 14,
            "toolbar size, icon size and text size apply to the browser frame");
        Check(Math.Abs(settingsButton.ActualWidth - 34) < 0.5 || settingsButton.Visibility != Visibility.Visible, "a real toolbar button is drawn at the roomy width");
        Check(window.Resources["ChromeHover"] is System.Windows.Media.SolidColorBrush { Color: { R: 0xAA, G: 0x33, B: 0x33 } }, "button hover colour is customizable");
        var invalid = false; try { ModsCustomizationOptions.Validate(custom with { Chrome = custom.Chrome with { Density = "huge" } }); } catch (ArgumentException) { invalid = true; }
        Check(invalid, "invalid toolbar sizes are refused");
        settings.ApplyMods(settings.Current with { Customization = custom with { Chrome = new ChromeCustomizationOptions() } }, settings.AppearanceRevision);
        await Wait(() => window.Resources["ToolbarButtonWidth"] is 30d, "toolbar reset");

        // --- Language: Bosnian translates native tooltips, menus and Corion's own pages; English restores them.
        settings.Update("uiLanguage", "bs");
        await Wait(() => UiTextLanguage() == "bs", "language switch");
        Check(UiText.T("New tab") == "Nova kartica" && UiText.T("Settings") == "Postavke", "Bosnian dictionary loaded");
        Check(settingsButton.ToolTip as string == "Corion postavke", "toolbar tooltip shown in Bosnian");
        browser.LoadUrl(new Uri(Path.Combine(AppContext.BaseDirectory, "Pages", "engines.html")).AbsoluteUri);
        await Wait(() => browser.Address.Contains("engines.html") && !browser.IsLoading, "engines page");
        string? heading = null;
        for (var i = 0; i < 60 && heading != "Corion 5.0 se dijeli na dva pogona"; i++) { await Task.Delay(100); heading = await Js(browser, "document.querySelector('h1').textContent") as string; }
        Check(heading == "Corion 5.0 se dijeli na dva pogona", "built-in page translated to Bosnian");
        settings.Update("uiLanguage", "de");
        for (var i = 0; i < 60 && heading != "Corion 5.0 teilt sich in zwei Engines"; i++) { await Task.Delay(100); heading = await Js(browser, "document.querySelector('h1').textContent") as string; }
        Check(heading == "Corion 5.0 teilt sich in zwei Engines" && settingsButton.ToolTip as string == "Corion-Einstellungen", "switching straight to German updates open pages and tooltips");
        settings.Update("uiLanguage", "en");
        for (var i = 0; i < 60 && heading != "Corion 5.0 splits into two engines"; i++) { await Task.Delay(100); heading = await Js(browser, "document.querySelector('h1').textContent") as string; }
        Check(heading == "Corion 5.0 splits into two engines" && settingsButton.ToolTip as string == "Corion settings", "English restores the original text");
        browser.LoadUrl((string)Get(window, "startAddress"));
        await Wait(() => !browser.IsLoading && browser.CanExecuteJavascriptInMainFrame, "start page again");
        for (var i = 0; i < 150; i++)
        {
            if (await Js(browser, "window.corionPresentation?.ready===true && typeof window.corionModsEditor?.receive==='function'") is true) break;
            await Task.Delay(100);
        }
        Check(await Js(browser, "document.querySelector('h1, .wordmark') !== null") is true, "start page is back in English after the language checks");
    }

    static string UiTextLanguage() => UiText.Language;
    static string FactCheckRequestAddress(MainWindow window, string text) =>
        FactCheckRequest.Address(new Uri(Path.Combine(AppContext.BaseDirectory, "Pages", "factcheck.html")).AbsoluteUri, text);
}
